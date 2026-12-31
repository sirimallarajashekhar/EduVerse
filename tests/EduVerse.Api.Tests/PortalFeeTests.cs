using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using EduVerse.Api.Security;
using EduVerse.Contracts;
using EduVerse.Infrastructure.MySql;
using Microsoft.AspNetCore.Identity;
using MySqlConnector;
using Xunit;

namespace EduVerse.Api.Tests;

/// <summary>What linked parents and students see of their fees, and who is reminded.</summary>
public sealed partial class TrainingInstitutionTests
{
    /// <summary>Creates a signed-in member linked to a student as PARENT or SELF.</summary>
    private async Task<(HttpClient Client,string Subject)> Linked(Centre centre,StudentRecord student,string relation)
    {
        var user=Guid.NewGuid().ToString("D");var email=user+"@example.org";
        (string,object)[] args=[("@u",user),("@email",email),("@upper",email.ToUpperInvariant()),("@c",centre.Campus.ToString("D")),
            ("@s",student.Id.ToString("D")),("@r",relation),("@hash",new PasswordHasher<object>().HashPassword(new object(),Password))];
        await Sql("INSERT INTO identity_users(id,email,email_normalized,password_hash,display_name) VALUES(@u,@email,@upper,@hash,'Family')",args);
        await Sql("INSERT INTO tenant_memberships(tenant_id,subject_id,role_code) SELECT tenant_id,@u,'MEMBER' FROM campuses WHERE id=@c",args);
        await Sql("INSERT INTO student_portal_links(tenant_id,campus_id,student_id,subject_id,relationship_code,linked_by) SELECT tenant_id,@c,@s,@u,@r,@u FROM campuses WHERE id=@c",args);
        await using var db=new MySqlConnection(cs!);await db.OpenAsync();
        await using var slug=new MySqlCommand("SELECT t.slug FROM tenants t JOIN campuses c ON c.tenant_id=t.id WHERE c.id=@c",db);
        slug.Parameters.AddWithValue("@c",centre.Campus.ToString("D"));
        var client=host!.CreateClient();
        using var login=await client.PostAsJsonAsync("/api/v1/identity/login",new LoginRequest((string)(await slug.ExecuteScalarAsync())!,email,Password));
        Assert.Equal(HttpStatusCode.OK,login.StatusCode);
        client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",(await login.Content.ReadFromJsonAsync<LoginResponse>())!.AccessToken);
        return (client,user);
    }
    private static async Task<PaymentRecord> Collect(Centre c,Guid installment,decimal amount)
    {
        using var request=new HttpRequestMessage(HttpMethod.Post,"/api/v1/finance/payments")
            {Content=JsonContent.Create(new PaymentCreate(c.Campus,installment,amount,"CASH",null))};
        request.Headers.Add("Idempotency-Key",Guid.NewGuid().ToString("N"));
        using var response=await c.Client.SendAsync(request);
        Assert.True(response.IsSuccessStatusCode,await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<PaymentRecord>())!;
    }

    [Fact]
    public async Task FamilySeesOnlyTheLinkedStudentsFeesAndReceipts()
    {
        if(host is null)return;
        var centre=await CreateAsync("Training");var batch=await centre.Batch("B1");
        var asha=await centre.Student("Asha");var bala=await centre.Student("Bala");
        await Discount(centre,asha,10m);
        var fee=await Fee(centre,"COURSE",1000m);
        InstallmentInput[] parts=[new(1,new DateOnly(2020,1,1),400m),new(2,new DateOnly(2090,1,1),600m)];
        var charge=await centre.Post<ChargeRecord>("finance/charges",new ChargeCreate(centre.Campus,(await centre.Enroll(asha,batch)).Id,fee.Id,parts));
        await centre.Post<ChargeRecord>("finance/charges",new ChargeCreate(centre.Campus,(await centre.Enroll(bala,batch)).Id,fee.Id,parts));
        var installments=(await Installments(centre,charge.Id)).OrderBy(x=>x.DueOn).ToArray(); // 360 and 540 after the discount.
        var payment=await Collect(centre,installments[0].Id,200m);

        var (parent,_)=await Linked(centre,asha,"PARENT");var (self,_)=await Linked(centre,asha,"SELF");
        string Path(string who,StudentRecord student,string section)=>$"/api/v1/portals/{who}/{student.Id:D}/{section}?campusId={centre.Campus:D}";
        foreach(var (client,who) in new[]{(parent,"parent/children"),(self,"student")})
        {
            var bill=Assert.Single((await client.GetFromJsonAsync<PortalFee[]>(Path(who,asha,"fees")))!);
            Assert.Equal((1000m,100m,200m,700m),(bill.Amount,bill.Discount,bill.Paid,bill.Balance));
            Assert.Equal((new DateOnly(2020,1,1),160m,160m),(bill.NextDueOn!.Value,bill.NextDueAmount,bill.Overdue));
            var receipt=Assert.Single((await client.GetFromJsonAsync<PortalReceipt[]>(Path(who,asha,"receipts")))!);
            Assert.Equal((payment.ReceiptNumber,200m,"Asha Rao"),(receipt.ReceiptNumber,receipt.Amount,receipt.Student));
            foreach(var section in new[]{"fees","receipts"})
            {
                using var otherChild=await client.GetAsync(Path(who,bala,section));
                Assert.Equal(HttpStatusCode.NotFound,otherChild.StatusCode);
                using var wrongRole=await client.GetAsync(Path(who=="student"?"parent/children":"student",asha,section));
                Assert.Equal(HttpStatusCode.NotFound,wrongRole.StatusCode);
            }
            using var admin=await client.GetAsync($"/api/v1/finance/charges?campusId={centre.Campus:D}");
            Assert.Equal(HttpStatusCode.Forbidden,admin.StatusCode);
        }
        await Collect(centre,installments[0].Id,160m);await Collect(centre,installments[1].Id,540m);
        var settled=Assert.Single((await parent.GetFromJsonAsync<PortalFee[]>(Path("parent/children",asha,"fees")))!);
        Assert.Equal((0m,0m,(DateOnly?)null),(settled.Balance,settled.Overdue,settled.NextDueOn));

        await Sql("UPDATE institution_subscriptions s JOIN campuses c ON c.tenant_id=s.tenant_id SET s.status='SUSPENDED' WHERE c.id=@c",("@c",centre.Campus.ToString("D")));
        using var suspended=await parent.GetAsync(Path("parent/children",asha,"fees"));
        Assert.Equal(HttpStatusCode.Forbidden,suspended.StatusCode);
    }

    [Fact]
    public async Task RemindersGoOnceBeforeAndOnceAfterTheDueDateUntilPaid()
    {
        if(host is null)return;
        var centre=await CreateAsync("Training");var batch=await centre.Batch("B1");var store=new MySqlFinanceStore(cs!);
        var asha=await centre.Student("Asha");var bala=await centre.Student("Bala");
        var (_,parent)=await Linked(centre,asha,"PARENT");var (_,student)=await Linked(centre,asha,"SELF");var (_,paidParent)=await Linked(centre,bala,"PARENT");
        var fee=await Fee(centre,"COURSE",1500m);var due=new DateOnly(2095,1,10);
        InstallmentInput[] parts=[new(1,due,1200m),new(2,new DateOnly(2095,6,1),300m)];
        await centre.Post<ChargeRecord>("finance/charges",new ChargeCreate(centre.Campus,(await centre.Enroll(asha,batch)).Id,fee.Id,parts));
        var settled=await centre.Post<ChargeRecord>("finance/charges",new ChargeCreate(centre.Campus,(await centre.Enroll(bala,batch)).Id,fee.Id,parts));
        await Collect(centre,(await Installments(centre,settled.Id)).Single(x=>x.DueOn==due).Id,1200m);

        async Task<string[]> Inbox(string subject)
        {
            await using var db=new MySqlConnection(cs!);await db.OpenAsync();
            await using var cmd=new MySqlCommand("SELECT CONCAT(title,' | ',body) FROM learning_notifications WHERE campus_id=@c AND recipient_subject=@u ORDER BY title",db);
            cmd.Parameters.AddWithValue("@c",centre.Campus.ToString("D"));cmd.Parameters.AddWithValue("@u",subject);
            var list=new List<string>();await using var r=await cmd.ExecuteReaderAsync();
            while(await r.ReadAsync())list.Add(r.GetString(0));
            return [..list];
        }
        await store.SendFeeRemindersAsync(due.AddDays(-4),default);Assert.Empty(await Inbox(parent));
        await store.SendFeeRemindersAsync(due.AddDays(8),default);Assert.Empty(await Inbox(parent)); // Too old to start reminding.
        const string upcoming="Fee due on 10 Jan 2095 | Asha Rao · Fee COURSE: ₹1,200.00 to pay.";
        foreach(var date in new[]{due.AddDays(-3),due.AddDays(-1),due})await store.SendFeeRemindersAsync(date,default);
        Assert.Equal([upcoming],await Inbox(parent));Assert.Equal([upcoming],await Inbox(student));
        await store.SendFeeRemindersAsync(due.AddDays(1),default);await store.SendFeeRemindersAsync(due.AddDays(2),default);
        Assert.Equal([upcoming,"Fee overdue since 10 Jan 2095 | Asha Rao · Fee COURSE: ₹1,200.00 to pay."],await Inbox(parent));
        Assert.Empty(await Inbox(paidParent));
    }
}
