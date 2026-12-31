using System.Net;
using System.Net.Http.Json;
using EduVerse.Application.Finance;
using EduVerse.Contracts;
using EduVerse.Infrastructure.MySql;
using MySqlConnector;
using Xunit;

namespace EduVerse.Api.Tests;

/// <summary>Student discounts and monthly batch fees. Months in 2090 keep the hourly job, which uses today's date, out of the way.</summary>
public sealed partial class TrainingInstitutionTests
{
    private async Task Sql(string sql,params (string Name,object Value)[] args)
    {
        await using var db=new MySqlConnection(cs!);await db.OpenAsync();
        await using var cmd=new MySqlCommand(sql,db);
        foreach(var (name,value) in args)cmd.Parameters.AddWithValue(name,value);
        Assert.True(await cmd.ExecuteNonQueryAsync()>0);
    }
    private Task Joined(EnrollmentRecord e,DateTime date)=>Sql("UPDATE student_enrollments SET created_utc=@d WHERE id=@id",
        ("@d",date),("@id",e.Id.ToString("D")));
    private static async Task<Centre> In2090(Centre centre)=>centre with {Year=await centre.Post<AcademicYear>("academic/years",
        new AcademicYearCreate(centre.Campus,"2090-91","Session 2090-91",new DateOnly(2090,6,1),new DateOnly(2091,5,31)))};
    private static Task<FeeStructureRecord> Fee(Centre c,string code,decimal amount)=>c.Post<FeeStructureRecord>("finance/fees",
        new FeeStructureCreate(c.Campus,c.Year.Id,code,"Fee "+code,amount));
    private static Task<StudentDiscount> Discount(Centre c,StudentRecord s,decimal? percent)=>c.Post<StudentDiscount>("finance/discounts",
        new StudentDiscountSet(c.Campus,s.Id,percent,percent is null?null:"Sibling"));
    private static async Task<ChargeRecord[]> Charges(Centre c)=>
        (await c.Client.GetFromJsonAsync<ChargeRecord[]>($"/api/v1/finance/charges?campusId={c.Campus:D}"))!;
    private static async Task<InstallmentRecord[]> Installments(Centre c,Guid charge)=>
        (await c.Client.GetFromJsonAsync<InstallmentRecord[]>($"/api/v1/finance/charges/{charge:D}/installments?campusId={c.Campus:D}"))!;
    private static Task<MonthlyPlanCreated> Plan(Centre c,AcademicItem batch,FeeStructureRecord fee,string first,string last)=>
        c.Post<MonthlyPlanCreated>("finance/monthly-plans",new MonthlyPlanCreate(c.Campus,batch.Id,fee.Id,first,last,5));

    [Fact]
    public async Task StudentWithoutDiscountPaysFullFeeAndDiscountIsSpreadOverInstallments()
    {
        if(host is null)return;
        var centre=await CreateAsync("Training");var batch=await centre.Batch("B1");
        var plain=await centre.Student("Asha");var sibling=await centre.Student("Bala");
        var cleared=await centre.Student("Chitra");var free=await centre.Student("Dev");
        await Discount(centre,sibling,10m);await Discount(centre,cleared,25m);await Discount(centre,free,100m);
        Assert.Equal(0m,(await Discount(centre,cleared,null)).Percent);
        foreach(var invalid in new[]{-1m,100.01m,10.005m})
        {
            using var refused=await centre.Client.PostAsJsonAsync("/api/v1/finance/discounts",
                new StudentDiscountSet(centre.Campus,plain.Id,invalid,null));
            Assert.Equal(HttpStatusCode.BadRequest,refused.StatusCode);
        }
        var fee=await Fee(centre,"COURSE",100.01m);
        async Task<ChargeRecord> Assign(StudentRecord student)=>await centre.Post<ChargeRecord>("finance/charges",new ChargeCreate(
            centre.Campus,(await centre.Enroll(student,batch)).Id,fee.Id,[new(1,new DateOnly(2090,1,1),33.33m),
            new(2,new DateOnly(2090,2,1),33.33m),new(3,new DateOnly(2090,3,1),33.35m)]));
        foreach(var student in new[]{plain,cleared})
        {
            var full=await Assign(student);
            Assert.Equal((0m,100.01m),(full.Concessions,full.Balance));
        }
        var reduced=await Assign(sibling);
        Assert.Equal((10.00m,90.01m),(reduced.Concessions,reduced.Balance));
        var parts=await Installments(centre,reduced.Id);
        Assert.Equal(3,parts.Length);Assert.Equal(90.01m,parts.Sum(x=>x.Amount));
        Assert.All(parts,x=>Assert.InRange(x.Amount,29.99m,30.02m));
        var nothing=await Assign(free);
        Assert.Equal(0m,nothing.Balance);Assert.Empty(await Installments(centre,nothing.Id));
        var listed=(await centre.Client.GetFromJsonAsync<StudentDiscount[]>($"/api/v1/finance/discounts?campusId={centre.Campus:D}"))!;
        Assert.Equal(new[]{sibling.Id,free.Id}.Order(),listed.Select(x=>x.StudentId).Order());
        var other=await CreateAsync("Training");
        using var foreign=await other.Client.PostAsJsonAsync("/api/v1/finance/discounts",new StudentDiscountSet(other.Campus,plain.Id,50m,null));
        Assert.Equal(HttpStatusCode.NotFound,foreign.StatusCode);
    }

    [Fact]
    public async Task BatchIsBilledOnceAMonthWithEachStudentsDiscount()
    {
        if(host is null)return;
        var centre=await In2090(await CreateAsync("Training"));var store=new MySqlFinanceStore(cs!);
        var batch=await centre.Batch("B1");var elsewhere=await centre.Batch("B2");
        var early=await centre.Student("Asha");var late=await centre.Student("Bala");var leaver=await centre.Student("Chitra");
        var earlyIn=await centre.Enroll(early,batch);var lateIn=await centre.Enroll(late,batch);var leaverIn=await centre.Enroll(leaver,batch);
        await centre.Enroll(await centre.Student("Dev"),elsewhere);
        await Joined(lateIn,new DateTime(2090,8,20));
        await Discount(centre,early,10m);
        var fee=await Fee(centre,"MONTHLY",1000m);
        foreach(var (first,last,due) in new[]{("2090-05","2090-09",5),("2090-06","2091-06",5),("2090-09","2090-06",5),("2090-6","2090-09",5),("2090-06","2090-09",29)})
        {
            using var refused=await centre.Client.PostAsJsonAsync("/api/v1/finance/monthly-plans",
                new MonthlyPlanCreate(centre.Campus,batch.Id,fee.Id,first,last,due));
            Assert.Equal(HttpStatusCode.BadRequest,refused.StatusCode);
        }
        var plan=await Plan(centre,batch,fee,"2090-06","2090-09");
        Assert.Equal(0,plan.BillsRaised);
        using(var duplicate=await centre.Client.PostAsJsonAsync("/api/v1/finance/monthly-plans",
            new MonthlyPlanCreate(centre.Campus,batch.Id,fee.Id,"2090-07","2090-09",5)))
            Assert.Equal(HttpStatusCode.Conflict,duplicate.StatusCode);

        // Two servers billing at once must not double-bill.
        var runs=await Task.WhenAll(Enumerable.Range(0,3).Select(_=>store.BillPlanAsync(plan.Id,new DateOnly(2090,6,1),default)));
        Assert.Equal(2,runs.Sum());
        Assert.Equal(HttpStatusCode.NoContent,await centre.Lifecycle(leaver,new("WITHDRAW",null,null,null,null,leaverIn.Id)));
        Assert.Equal(1+1+1,await store.BillPlanAsync(plan.Id,new DateOnly(2090,8,20),default)); // July and August for one, August for the late joiner.
        Assert.Equal(0,await store.BillPlanAsync(plan.Id,new DateOnly(2090,8,31),default));
        Assert.Equal(2,await store.BillPlanAsync(plan.Id,new DateOnly(2091,1,1),default)); // Nothing after the last month.

        var charges=await Charges(centre);
        var mine=charges.Where(x=>x.EnrollmentId==earlyIn.Id).OrderBy(x=>x.BillingMonth).ToArray();
        Assert.Equal(["2090-06","2090-07","2090-08","2090-09"],mine.Select(x=>x.BillingMonth!));
        Assert.All(mine,x=>Assert.Equal((1000m,100m,900m,"Asha Rao","Fee MONTHLY"),(x.Gross,x.Concessions,x.Balance,x.Student!,x.Fee!)));
        Assert.Equal(["2090-08","2090-09"],charges.Where(x=>x.EnrollmentId==lateIn.Id).Select(x=>x.BillingMonth!).Order());
        Assert.Equal("2090-06",Assert.Single(charges,x=>x.EnrollmentId==leaverIn.Id).BillingMonth);
        Assert.Equal(new DateOnly(2090,6,5),Assert.Single(await Installments(centre,mine[0].Id)).DueOn);
        Assert.Equal(new DateOnly(2090,8,20),Assert.Single(await Installments(centre,mine[2].Id)).DueOn); // Raised after the 5th.
    }

    [Fact]
    public async Task StoppedPlanAndMidMonthLevelChangeDoNotBillAgain()
    {
        if(host is null)return;
        var centre=await In2090(await CreateAsync("Training"));var store=new MySqlFinanceStore(cs!);
        var level1=await centre.Batch("L1");var level2=await centre.Batch("L2");
        var student=await centre.Student("Asha");var first=await centre.Enroll(student,level1);
        var fee1=await Fee(centre,"L1",1000m);var fee2=await Fee(centre,"L2",1500m);
        var plan1=await Plan(centre,level1,fee1,"2090-06","2090-12");var plan2=await Plan(centre,level2,fee2,"2090-06","2090-12");
        Assert.Equal(1,await store.BillPlanAsync(plan1.Id,new DateOnly(2090,6,1),default));
        Assert.Equal(HttpStatusCode.NoContent,await centre.Lifecycle(student,new("PROMOTE",null,centre.Year.Id,level2.Id,null,first.Id)));
        var second=(await centre.Enrollments(student)).Single(x=>x.Status=="ACTIVE");
        await Joined(second,new DateTime(2090,6,15));
        await Sql("UPDATE student_lifecycle_events SET occurred_utc=@d WHERE student_id=@s",("@d",new DateTime(2090,6,15)),("@s",student.Id.ToString("D")));
        Assert.Equal(0,await store.BillPlanAsync(plan2.Id,new DateOnly(2090,6,16),default));
        Assert.Equal(0,await store.BillPlanAsync(plan1.Id,new DateOnly(2090,7,1),default));
        Assert.Equal(1,await store.BillPlanAsync(plan2.Id,new DateOnly(2090,7,1),default));

        var stop=$"/api/v1/finance/monthly-plans/{plan2.Id:D}/stop?campusId=";
        var other=await CreateAsync("Training");
        using(var foreign=await other.Client.PostAsync(stop+other.Campus.ToString("D"),null))Assert.Equal(HttpStatusCode.NotFound,foreign.StatusCode);
        using(var stopped=await centre.Client.PostAsync(stop+centre.Campus.ToString("D"),null))Assert.Equal(HttpStatusCode.NoContent,stopped.StatusCode);
        Assert.Equal(0,await store.BillPlanAsync(plan2.Id,new DateOnly(2090,8,1),default));
        var plans=(await centre.Client.GetFromJsonAsync<MonthlyPlan[]>($"/api/v1/finance/monthly-plans?campusId={centre.Campus:D}"))!;
        Assert.False(plans.Single(x=>x.Id==plan2.Id).IsActive);
        await Plan(centre,level2,fee2,"2090-08","2090-12"); // A stopped fee can be started again.
    }

    [Fact]
    public async Task CreatingAPlanBillsTheCurrentMonthAndSuspendedInstitutionsAreSkipped()
    {
        if(host is null)return;
        var centre=await CreateAsync("Training");var today=FinanceService.Today();
        centre=centre with {Year=await centre.Post<AcademicYear>("academic/years",new AcademicYearCreate(centre.Campus,"NOW","Current",today.AddMonths(-2),today.AddMonths(2)))};
        var batch=await centre.Batch("B1");await centre.Enroll(await centre.Student("Asha"),batch);
        var plan=await Plan(centre,batch,await Fee(centre,"NOW",500m),today.ToString("yyyy-MM"),today.ToString("yyyy-MM"));
        var bill=Assert.Single(await Charges(centre));Assert.Equal(today.ToString("yyyy-MM"),bill.BillingMonth);
        using(var request=new HttpRequestMessage(HttpMethod.Post,"/api/v1/finance/payments"){Content=JsonContent.Create(
            new PaymentCreate(centre.Campus,(await Installments(centre,bill.Id))[0].Id,500m,"CASH",null))})
        {
            request.Headers.Add("Idempotency-Key",Guid.NewGuid().ToString("N"));
            using var paid=await centre.Client.SendAsync(request);
            var receipt=await centre.Client.GetFromJsonAsync<ReceiptRecord>($"/api/v1/finance/payments/{(await paid.Content.ReadFromJsonAsync<PaymentRecord>())!.Id:D}/receipt?campusId={centre.Campus:D}");
            Assert.Equal("Fee NOW · "+bill.BillingMonth,receipt!.Fee);
        }
        var store=new MySqlFinanceStore(cs!);
        Assert.Contains(plan.Id,await store.BillablePlansAsync(today,default));
        await Sql("UPDATE institution_subscriptions s JOIN campuses c ON c.tenant_id=s.tenant_id SET s.status='SUSPENDED' WHERE c.id=@c",("@c",centre.Campus.ToString("D")));
        Assert.DoesNotContain(plan.Id,await store.BillablePlansAsync(today,default));
    }

    [Fact]
    public async Task PaidInstallmentsAreNotOverdue()
    {
        if(host is null)return;
        var centre=await CreateAsync("Training");
        var enrollment=await centre.Enroll(await centre.Student("Asha"),await centre.Batch("B1"));
        var charge=await centre.Post<ChargeRecord>("finance/charges",new ChargeCreate(centre.Campus,enrollment.Id,(await Fee(centre,"F",1000m)).Id,
            [new(1,new DateOnly(2020,1,1),400m),new(2,new DateOnly(2090,1,1),600m)]));
        async Task<decimal> Overdue()=>(await centre.Client.GetFromJsonAsync<FinanceDashboard>($"/api/v1/finance/dashboard?campusId={centre.Campus:D}"))!.Overdue;
        Assert.Equal(400m,await Overdue());
        async Task<Guid> Pay(decimal amount)
        {
            using var request=new HttpRequestMessage(HttpMethod.Post,"/api/v1/finance/payments"){Content=JsonContent.Create(
                new PaymentCreate(centre.Campus,(await Installments(centre,charge.Id))[0].Id,amount,"CASH",null))};
            request.Headers.Add("Idempotency-Key",Guid.NewGuid().ToString("N"));
            using var response=await centre.Client.SendAsync(request);Assert.Equal(HttpStatusCode.OK,response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<PaymentRecord>())!.Id;
        }
        await Pay(150m);Assert.Equal(250m,await Overdue());
        var last=await Pay(250m);Assert.Equal(0m,await Overdue());
        using var refund=new HttpRequestMessage(HttpMethod.Post,"/api/v1/finance/refunds")
            {Content=JsonContent.Create(new RefundCreate(centre.Campus,last,50m,"Correction","R1"))};
        refund.Headers.Add("Idempotency-Key",Guid.NewGuid().ToString("N"));
        using(var refunded=await centre.Client.SendAsync(refund))Assert.Equal(HttpStatusCode.OK,refunded.StatusCode);
        Assert.Equal(50m,await Overdue());
    }
}
