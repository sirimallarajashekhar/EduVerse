using MySqlConnector;

namespace EduVerse.Infrastructure.MySql;

public sealed partial class MySqlFinanceStore
{
 /// <summary>
 /// Puts a reminder in the inbox of each parent and student linked to an unpaid installment: once from 3 days before
 /// the due date, and once when it is overdue. Installments overdue by more than 7 days are left out, so turning
 /// reminders on does not send old history. Returns how many reminders were added.
 /// </summary>
 public async Task<int> SendFeeRemindersAsync(DateOnly today,CancellationToken ct)
 {
  await using var db=Connect();await db.OpenAsync(ct);
  // One server at a time: the check for an earlier reminder is not safe against a second run in parallel.
  await using(var take=new MySqlCommand("SELECT GET_LOCK('eduverse-fee-reminders',0)",db))
   if(Convert.ToInt32(await take.ExecuteScalarAsync(ct))!=1)return 0;
  try
  {
   await using var cmd=new MySqlCommand("""
    INSERT INTO learning_notifications(id,tenant_id,campus_id,recipient_subject,source_id,title,body,delivered_utc)
    SELECT UUID(),due.tenant_id,due.campus_id,link.subject_id,due.installment_id,due.title,
     LEFT(CONCAT(due.student,' · ',due.fee,': ₹',FORMAT(due.unpaid,2),' to pay.'),1000),UTC_TIMESTAMP(6)
    FROM (
     SELECT i.id AS installment_id,i.tenant_id,i.campus_id,c.student_id,
      CONCAT(IF(i.due_on<@today,'Fee overdue since ','Fee due on '),DATE_FORMAT(i.due_on,'%d %b %Y')) AS title,
      CONCAT(s.given_name,' ',s.family_name) AS student,
      CONCAT(f.title,IF(c.billing_month='','',' · '),c.billing_month) AS fee,
      LEAST(
       i.amount
        -COALESCE((SELECT SUM(p.amount) FROM finance_payments p WHERE p.installment_id=i.id),0)
        +COALESCE((SELECT SUM(r.amount) FROM finance_refunds r JOIN finance_payments p ON p.id=r.payment_id WHERE p.installment_id=i.id),0),
       c.gross_amount-c.concession_amount
        -COALESCE((SELECT SUM(p.amount) FROM finance_payments p WHERE p.charge_id=c.id),0)
        +COALESCE((SELECT SUM(r.amount) FROM finance_refunds r JOIN finance_payments p ON p.id=r.payment_id WHERE p.charge_id=c.id),0)
      ) AS unpaid
     FROM finance_installments i
     JOIN finance_student_charges c ON c.id=i.charge_id AND c.tenant_id=i.tenant_id AND c.campus_id=i.campus_id
     JOIN finance_fee_structures f ON f.id=c.fee_structure_id AND f.tenant_id=c.tenant_id AND f.campus_id=c.campus_id
     JOIN students s ON s.id=c.student_id AND s.tenant_id=c.tenant_id AND s.campus_id=c.campus_id AND s.status='ACTIVE'
     JOIN campuses campus ON campus.id=i.campus_id AND campus.tenant_id=i.tenant_id AND campus.is_active=1
     JOIN tenants t ON t.id=i.tenant_id AND t.is_active=1
     JOIN institution_subscriptions sub ON sub.tenant_id=t.id AND sub.status='ACTIVE'
      AND (sub.expires_utc IS NULL OR sub.expires_utc>UTC_TIMESTAMP(6))
     JOIN subscription_plans plan ON plan.plan_code=sub.plan_code AND plan.is_active=1
     JOIN subscription_plan_features feature ON feature.plan_code=sub.plan_code AND feature.feature_code='finance'
     WHERE i.due_on BETWEEN @from AND @until
    ) due
    JOIN student_portal_links link ON link.tenant_id=due.tenant_id AND link.campus_id=due.campus_id AND link.student_id=due.student_id
    JOIN tenant_memberships m ON m.tenant_id=link.tenant_id AND m.subject_id=link.subject_id AND m.is_active=1
    JOIN identity_users u ON u.id=link.subject_id AND u.is_active=1
    WHERE due.unpaid>0
     AND NOT EXISTS(SELECT 1 FROM learning_notifications sent WHERE sent.tenant_id=due.tenant_id AND sent.campus_id=due.campus_id
      AND sent.recipient_subject=link.subject_id AND sent.source_id=due.installment_id AND sent.title=due.title)
    """,db);
   Add(cmd,("@today",Day(today)),("@from",Day(today.AddDays(-7))),("@until",Day(today.AddDays(3))));
   return await cmd.ExecuteNonQueryAsync(ct);
  }
  finally
  {
   await using var free=new MySqlCommand("SELECT RELEASE_LOCK('eduverse-fee-reminders')",db);
   await free.ExecuteScalarAsync(CancellationToken.None);
  }
 }
}
