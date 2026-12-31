using System.Globalization;
using EduVerse.Application.Finance;
using EduVerse.Contracts;
using MySqlConnector;

namespace EduVerse.Infrastructure.MySql;

public sealed partial class MySqlFinanceStore
{
 private sealed record PlanRow(Guid Id,Guid Tenant,Guid Campus,Guid Fee,Guid Item,Guid Year,decimal Amount,
  DateOnly First,DateOnly Last,int DueDay);
 private static DateTime Day(DateOnly value)=>value.ToDateTime(TimeOnly.MinValue);
 private static string Month(DateOnly value)=>value.ToString("yyyy-MM",CultureInfo.InvariantCulture);
 private static async Task<bool> LockCampus(MySqlConnection db,MySqlTransaction tx,Guid tenant,Guid campus,CancellationToken ct)
 {
  await using var cmd=new MySqlCommand("SELECT id FROM campuses WHERE tenant_id=@tenant AND id=@campus AND is_active=1 FOR UPDATE",db,tx);
  Add(cmd,("@tenant",Id(tenant)),("@campus",Id(campus)));
  return await cmd.ExecuteScalarAsync(ct) is not null;
 }

 /// <summary>Creates a charge and takes the student's discount off every installment. No discount row means 0%.</summary>
 private static async Task<(Guid Id,decimal Discount)> InsertCharge(MySqlConnection db,MySqlTransaction tx,Guid tenant,Guid campus,
  Guid student,Guid enrollment,Guid fee,decimal gross,string month,IReadOnlyList<InstallmentInput> installments,CancellationToken ct)
 {
  decimal percent=0;string reason="",approver="";
  await using(var policy=new MySqlCommand("""
   SELECT discount_percent,reason,updated_by FROM finance_student_discounts
   WHERE tenant_id=@tenant AND campus_id=@campus AND student_id=@student
   """,db,tx))
  {
   Add(policy,("@tenant",Id(tenant)),("@campus",Id(campus)),("@student",Id(student)));
   await using var r=await policy.ExecuteReaderAsync(ct);
   if(await r.ReadAsync(ct)){percent=r.GetDecimal(0);reason=r.GetString(1);approver=r.GetString(2);}
  }
  var discount=Math.Round(gross*percent/100m,2,MidpointRounding.AwayFromZero);
  var net=gross-discount;
  var id=Guid.NewGuid();
  await using(var insert=new MySqlCommand("""
   INSERT INTO finance_student_charges
    (id,tenant_id,campus_id,student_id,enrollment_id,fee_structure_id,gross_amount,concession_amount,billing_month)
   VALUES(@id,@tenant,@campus,@student,@enrollment,@fee,@gross,@discount,@month)
   """,db,tx))
  {
   Add(insert,("@id",Id(id)),("@tenant",Id(tenant)),("@campus",Id(campus)),("@student",Id(student)),
    ("@enrollment",Id(enrollment)),("@fee",Id(fee)),("@gross",gross),("@discount",discount),("@month",month));
   await insert.ExecuteNonQueryAsync(ct);
  }
  if(discount>0)
  {
   await using var concession=new MySqlCommand("""
    INSERT INTO finance_concessions(id,tenant_id,campus_id,charge_id,category,reason,amount,approved_by)
    VALUES(@id,@tenant,@campus,@charge,'DISCOUNT',@reason,@amount,@actor)
    """,db,tx);
   Add(concession,("@id",Id(Guid.NewGuid())),("@tenant",Id(tenant)),("@campus",Id(campus)),("@charge",Id(id)),
    ("@reason","Student discount "+percent.ToString("0.##",CultureInfo.InvariantCulture)+"%"+(reason==""?"":": "+reason)),
    ("@amount",discount),("@actor",approver));
   await concession.ExecuteNonQueryAsync(ct);
  }
  // Rounding the running total keeps the discounted installments equal to the net charge, to the paisa.
  decimal runningGross=0,runningNet=0;
  foreach(var i in installments.OrderBy(x=>x.Number))
  {
   runningGross+=i.Amount;
   var target=Math.Round(runningGross*net/gross,2,MidpointRounding.AwayFromZero);
   var amount=target-runningNet;runningNet=target;
   if(amount<=0)continue; // Fully discounted.
   await using var cmd=new MySqlCommand("""
    INSERT INTO finance_installments(id,tenant_id,campus_id,charge_id,installment_number,due_on,amount)
    VALUES(@id,@tenant,@campus,@charge,@number,@due,@amount)
    """,db,tx);
   Add(cmd,("@id",Id(Guid.NewGuid())),("@tenant",Id(tenant)),("@campus",Id(campus)),
    ("@charge",Id(id)),("@number",i.Number),("@due",Day(i.DueOn)),("@amount",amount));
   await cmd.ExecuteNonQueryAsync(ct);
  }
  return (id,discount);
 }

 public async Task<StudentDiscount?> SetDiscountAsync(Guid tenant,Guid actor,Guid campus,Guid student,decimal percent,string reason,CancellationToken ct)
 {
  await using var db=Connect();await db.OpenAsync(ct);
  string name,number;
  await using(var find=new MySqlCommand("""
   SELECT CONCAT(given_name,' ',family_name),admission_number FROM students
   WHERE id=@student AND tenant_id=@tenant AND campus_id=@campus AND status='ACTIVE'
   """,db))
  {
   Add(find,("@student",Id(student)),("@tenant",Id(tenant)),("@campus",Id(campus)));
   await using var r=await find.ExecuteReaderAsync(ct);
   if(!await r.ReadAsync(ct))return null;
   name=r.GetString(0);number=r.GetString(1);
  }
  await using var cmd=new MySqlCommand("""
   INSERT INTO finance_student_discounts(tenant_id,campus_id,student_id,discount_percent,reason,updated_by)
   VALUES(@tenant,@campus,@student,@percent,@reason,@actor)
   ON DUPLICATE KEY UPDATE discount_percent=VALUES(discount_percent),reason=VALUES(reason),updated_by=VALUES(updated_by)
   """,db);
  Add(cmd,("@tenant",Id(tenant)),("@campus",Id(campus)),("@student",Id(student)),
   ("@percent",percent),("@reason",reason),("@actor",Id(actor)));
  await cmd.ExecuteNonQueryAsync(ct);
  return new StudentDiscount(student,name,number,percent,reason);
 }
 public async Task<IReadOnlyList<StudentDiscount>> DiscountsAsync(Guid tenant,Guid campus,CancellationToken ct)
 {
  var list=new List<StudentDiscount>();
  await using var db=Connect();await db.OpenAsync(ct);
  await using var cmd=new MySqlCommand("""
   SELECT d.student_id,CONCAT(s.given_name,' ',s.family_name),s.admission_number,d.discount_percent,d.reason
   FROM finance_student_discounts d
   JOIN students s ON s.id=d.student_id AND s.tenant_id=d.tenant_id AND s.campus_id=d.campus_id AND s.status='ACTIVE'
   WHERE d.tenant_id=@tenant AND d.campus_id=@campus AND d.discount_percent>0
   ORDER BY s.given_name,s.family_name LIMIT 2000
   """,db);
  Add(cmd,("@tenant",Id(tenant)),("@campus",Id(campus)));
  await using var r=await cmd.ExecuteReaderAsync(ct);
  while(await r.ReadAsync(ct))
   list.Add(new StudentDiscount(r.GetGuid(0),r.GetString(1),r.GetString(2),r.GetDecimal(3),r.GetString(4)));
  return list;
 }

 public async Task<Guid?> CreateMonthlyPlanAsync(Guid tenant,Guid actor,Guid campus,Guid item,Guid fee,
  DateOnly first,DateOnly last,int dueDay,CancellationToken ct)
 {
  await using var db=Connect();await db.OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
  if(!await LockCampus(db,tx,tenant,campus,ct))return null;
  DateOnly starts,ends;
  await using(var check=new MySqlCommand("""
   SELECT y.starts_on,y.ends_on FROM finance_fee_structures f
   JOIN academic_years y ON y.id=f.academic_year_id AND y.tenant_id=f.tenant_id AND y.campus_id=f.campus_id AND y.is_active=1
   JOIN academic_catalog i ON i.id=@item AND i.tenant_id=f.tenant_id AND i.campus_id=f.campus_id AND i.is_active=1
    AND i.kind IN ('GRADE','CLASS','SECTION','COURSE','BATCH')
    AND (i.academic_year_id IS NULL OR i.academic_year_id=y.id)
   WHERE f.id=@fee AND f.tenant_id=@tenant AND f.campus_id=@campus AND f.is_active=1
   """,db,tx))
  {
   Add(check,("@item",Id(item)),("@fee",Id(fee)),("@tenant",Id(tenant)),("@campus",Id(campus)));
   await using var r=await check.ExecuteReaderAsync(ct);
   if(!await r.ReadAsync(ct))return null;
   starts=DateOnly.FromDateTime(r.GetDateTime(0));ends=DateOnly.FromDateTime(r.GetDateTime(1));
  }
  if(first<new DateOnly(starts.Year,starts.Month,1)||last>ends)
   throw new ArgumentException("Billing months must be within the fee's academic year.");
  await using(var duplicate=new MySqlCommand("""
   SELECT EXISTS(SELECT 1 FROM finance_monthly_plans WHERE tenant_id=@tenant AND campus_id=@campus
    AND fee_structure_id=@fee AND academic_item_id=@item AND is_active=1)
   """,db,tx))
  {
   Add(duplicate,("@tenant",Id(tenant)),("@campus",Id(campus)),("@fee",Id(fee)),("@item",Id(item)));
   if(Convert.ToInt32(await duplicate.ExecuteScalarAsync(ct))==1)
    throw new FinanceConflictException("This fee is already billed monthly to this class or batch. Stop it first to change it.");
  }
  var id=Guid.NewGuid();
  await using(var insert=new MySqlCommand("""
   INSERT INTO finance_monthly_plans(id,tenant_id,campus_id,fee_structure_id,academic_item_id,first_month,last_month,due_day,created_by)
   VALUES(@id,@tenant,@campus,@fee,@item,@first,@last,@due,@actor)
   """,db,tx))
  {
   Add(insert,("@id",Id(id)),("@tenant",Id(tenant)),("@campus",Id(campus)),("@fee",Id(fee)),("@item",Id(item)),
    ("@first",Day(first)),("@last",Day(last)),("@due",dueDay),("@actor",Id(actor)));
   await insert.ExecuteNonQueryAsync(ct);
  }
  await tx.CommitAsync(ct);
  return id;
 }
 public async Task<IReadOnlyList<MonthlyPlan>> MonthlyPlansAsync(Guid tenant,Guid campus,CancellationToken ct)
 {
  var list=new List<MonthlyPlan>();
  await using var db=Connect();await db.OpenAsync(ct);
  await using var cmd=new MySqlCommand("""
   SELECT p.id,p.academic_item_id,i.display_name,p.fee_structure_id,f.title,f.amount,p.first_month,p.last_month,p.due_day,p.is_active
   FROM finance_monthly_plans p
   JOIN academic_catalog i ON i.id=p.academic_item_id AND i.tenant_id=p.tenant_id AND i.campus_id=p.campus_id
   JOIN finance_fee_structures f ON f.id=p.fee_structure_id AND f.tenant_id=p.tenant_id AND f.campus_id=p.campus_id
   WHERE p.tenant_id=@tenant AND p.campus_id=@campus
   ORDER BY p.is_active DESC,p.created_utc DESC LIMIT 500
   """,db);
  Add(cmd,("@tenant",Id(tenant)),("@campus",Id(campus)));
  await using var r=await cmd.ExecuteReaderAsync(ct);
  while(await r.ReadAsync(ct))list.Add(new MonthlyPlan(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetGuid(3),r.GetString(4),
   r.GetDecimal(5),Month(DateOnly.FromDateTime(r.GetDateTime(6))),Month(DateOnly.FromDateTime(r.GetDateTime(7))),
   Convert.ToInt32(r.GetValue(8)),r.GetBoolean(9)));
  return list;
 }
 public async Task<bool> StopMonthlyPlanAsync(Guid tenant,Guid campus,Guid plan,CancellationToken ct)
 {
  await using var db=Connect();await db.OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
  if(!await LockCampus(db,tx,tenant,campus,ct))return false;
  await using var cmd=new MySqlCommand("""
   UPDATE finance_monthly_plans SET is_active=0 WHERE id=@id AND tenant_id=@tenant AND campus_id=@campus AND is_active=1
   """,db,tx);
  Add(cmd,("@id",Id(plan)),("@tenant",Id(tenant)),("@campus",Id(campus)));
  if(await cmd.ExecuteNonQueryAsync(ct)!=1)return false;
  await tx.CommitAsync(ct);return true;
 }

 /// <summary>Plans that may bill now. Suspended institutions and expired subscriptions are left out.</summary>
 public async Task<IReadOnlyList<Guid>> BillablePlansAsync(DateOnly today,CancellationToken ct)
 {
  var list=new List<Guid>();
  await using var db=Connect();await db.OpenAsync(ct);
  await using var cmd=new MySqlCommand("""
   SELECT p.id FROM finance_monthly_plans p
   JOIN tenants t ON t.id=p.tenant_id AND t.is_active=1
   JOIN institution_subscriptions s ON s.tenant_id=t.id AND s.status='ACTIVE'
    AND (s.expires_utc IS NULL OR s.expires_utc>UTC_TIMESTAMP(6))
   JOIN subscription_plans sp ON sp.plan_code=s.plan_code AND sp.is_active=1
   JOIN subscription_plan_features sf ON sf.plan_code=s.plan_code AND sf.feature_code='finance'
   WHERE p.is_active=1 AND p.first_month<=@today
   """,db);
  Add(cmd,("@today",Day(today)));
  await using var r=await cmd.ExecuteReaderAsync(ct);
  while(await r.ReadAsync(ct))list.Add(r.GetGuid(0));
  return list;
 }

 /// <summary>
 /// Bills every month due so far that a student has not been billed for. Safe to repeat and to run on several servers:
 /// the campus lock serializes runs and uq_charge_period refuses a second bill.
 /// </summary>
 public async Task<int> BillPlanAsync(Guid planId,DateOnly today,CancellationToken ct)
 {
  await using var db=Connect();await db.OpenAsync(ct);
  Guid tenant,campus;
  await using(var scope=new MySqlCommand("SELECT tenant_id,campus_id FROM finance_monthly_plans WHERE id=@id",db))
  {
   Add(scope,("@id",Id(planId)));
   await using var r=await scope.ExecuteReaderAsync(ct);
   if(!await r.ReadAsync(ct))return 0;
   tenant=r.GetGuid(0);campus=r.GetGuid(1);
  }
  await using var tx=await db.BeginTransactionAsync(ct);
  if(!await LockCampus(db,tx,tenant,campus,ct))return 0;
  PlanRow plan;
  await using(var read=new MySqlCommand("""
   SELECT p.fee_structure_id,p.academic_item_id,f.academic_year_id,f.amount,p.first_month,p.last_month,p.due_day
   FROM finance_monthly_plans p
   JOIN finance_fee_structures f ON f.id=p.fee_structure_id AND f.tenant_id=p.tenant_id AND f.campus_id=p.campus_id AND f.is_active=1
   JOIN academic_years y ON y.id=f.academic_year_id AND y.tenant_id=f.tenant_id AND y.campus_id=f.campus_id AND y.is_active=1
   WHERE p.id=@id AND p.is_active=1
   """,db,tx))
  {
   Add(read,("@id",Id(planId)));
   await using var r=await read.ExecuteReaderAsync(ct);
   if(!await r.ReadAsync(ct))return 0;
   plan=new PlanRow(planId,tenant,campus,r.GetGuid(0),r.GetGuid(1),r.GetGuid(2),r.GetDecimal(3),
    DateOnly.FromDateTime(r.GetDateTime(4)),DateOnly.FromDateTime(r.GetDateTime(5)),Convert.ToInt32(r.GetValue(6)));
  }
  var billed=0;
  for(var month=plan.First;month<=plan.Last&&month<=today;month=month.AddMonths(1))
  {
   var due=new DateOnly(month.Year,month.Month,plan.DueDay);
   if(due<today)due=today; // A bill raised late is not overdue the moment it appears.
   foreach(var (enrollment,student) in await Unbilled(db,tx,plan,month,ct))
   {
    await InsertCharge(db,tx,tenant,campus,student,enrollment,plan.Fee,plan.Amount,Month(month),
     [new InstallmentInput(1,due,plan.Amount)],ct);
    billed++;
   }
  }
  await tx.CommitAsync(ct);
  return billed;
 }
 private static async Task<List<(Guid Enrollment,Guid Student)>> Unbilled(MySqlConnection db,MySqlTransaction tx,PlanRow plan,DateOnly month,CancellationToken ct)
 {
  var list=new List<(Guid,Guid)>();
  // Billing starts in the month a student joins. A student moved from another batch this month keeps
  // the bill already raised there, so they are not charged twice.
  await using var cmd=new MySqlCommand("""
   SELECT e.id,e.student_id FROM student_enrollments e
   JOIN students s ON s.id=e.student_id AND s.tenant_id=e.tenant_id AND s.campus_id=e.campus_id AND s.status='ACTIVE'
   WHERE e.tenant_id=@tenant AND e.campus_id=@campus AND e.academic_item_id=@item AND e.academic_year_id=@year
    AND e.status='ACTIVE' AND e.created_utc<@next
    AND NOT EXISTS(SELECT 1 FROM finance_student_charges c WHERE c.tenant_id=e.tenant_id AND c.campus_id=e.campus_id
      AND c.enrollment_id=e.id AND c.fee_structure_id=@fee AND c.billing_month=@month)
    AND NOT EXISTS(SELECT 1 FROM student_lifecycle_events moved
      JOIN student_enrollments old ON old.tenant_id=moved.tenant_id AND old.campus_id=moved.campus_id
       AND old.student_id=moved.student_id AND old.academic_item_id=moved.old_item_id AND old.status='PROMOTED'
      JOIN finance_student_charges paid ON paid.tenant_id=old.tenant_id AND paid.campus_id=old.campus_id
       AND paid.enrollment_id=old.id AND paid.billing_month=@month
      WHERE moved.tenant_id=e.tenant_id AND moved.campus_id=e.campus_id AND moved.student_id=e.student_id
       AND moved.event_code='PROMOTED' AND moved.new_item_id=e.academic_item_id
       AND moved.occurred_utc>=@first AND moved.occurred_utc<@next)
   ORDER BY e.id
   """,db,tx);
  Add(cmd,("@tenant",Id(plan.Tenant)),("@campus",Id(plan.Campus)),("@item",Id(plan.Item)),("@year",Id(plan.Year)),
   ("@fee",Id(plan.Fee)),("@month",Month(month)),("@first",Day(month)),("@next",Day(month.AddMonths(1))));
  await using var r=await cmd.ExecuteReaderAsync(ct);
  while(await r.ReadAsync(ct))list.Add((r.GetGuid(0),r.GetGuid(1)));
  return list;
 }
}
