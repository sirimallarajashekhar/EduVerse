using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using EduVerse.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using MySqlConnector;
using Xunit;

namespace EduVerse.Api.Tests;

/// <summary>Coaching and training centres: several batches per student, level changes, negative marking and ranks.</summary>
public sealed partial class TrainingInstitutionTests:IAsyncLifetime
{
    private readonly string? cs=Environment.GetEnvironmentVariable("EDUVERSE_TEST_MYSQL");
    private const string Password="Training-Test-Password-2026!";
    private WebApplicationFactory<Program>? host;

    public Task InitializeAsync()
    {
        if(cs is not null)
            host=new WebApplicationFactory<Program>().WithWebHostBuilder(web=>
                web.ConfigureAppConfiguration((_,config)=>config.AddInMemoryCollection(
                    new Dictionary<string,string?>{{"ConnectionStrings:EduVerse",cs}})));
        return Task.CompletedTask;
    }
    public Task DisposeAsync(){host?.Dispose();return Task.CompletedTask;}

    private sealed record Centre(HttpClient Client,Guid Campus,AcademicYear Year,AcademicItem Program)
    {
        public async Task<T> Post<T>(string path,object body)
        {
            using var response=await Client.PostAsJsonAsync("/api/v1/"+path,body);
            Assert.True(response.IsSuccessStatusCode,path+": "+(int)response.StatusCode+" "+await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<T>())!;
        }
        public Task<AcademicItem> Batch(string code)=>Post<AcademicItem>("academic/catalog",
            new AcademicItemCreate(Campus,"BATCH",code,"Batch "+code,Program.Id,Year.Id,null,null,null));
        public Task<StudentRecord> Student(string name)=>Post<StudentRecord>("students",
            new StudentCreate(Campus,null,name,"Rao",new DateOnly(2012,4,1)));
        public Task<EnrollmentRecord> Enroll(StudentRecord student,AcademicItem batch)=>Post<EnrollmentRecord>(
            $"students/{student.Id:D}/enrollments?campusId={Campus:D}",new EnrollmentCreate(Year.Id,batch.Id));
        public Task<HttpResponseMessage> TryEnroll(StudentRecord student,AcademicItem batch)=>Client.PostAsJsonAsync(
            $"/api/v1/students/{student.Id:D}/enrollments?campusId={Campus:D}",new EnrollmentCreate(Year.Id,batch.Id));
        public async Task<HttpStatusCode> Lifecycle(StudentRecord student,LifecycleCommand command)
        {
            using var response=await Client.PostAsJsonAsync($"/api/v1/students/{student.Id:D}/lifecycle?campusId={Campus:D}",command);
            return response.StatusCode;
        }
        public async Task<EnrollmentRecord[]> Enrollments(StudentRecord student)=>(await Client.GetFromJsonAsync<EnrollmentRecord[]>(
            $"/api/v1/students/{student.Id:D}/enrollments?campusId={Campus:D}"))!;
    }

    private async Task<Centre> CreateAsync(string kind)
    {
        Guid tenant=Guid.NewGuid(),admin=Guid.NewGuid(),campus=Guid.NewGuid();
        var slug="training-"+tenant.ToString("N");var email=admin.ToString("N")+"@example.org";
        await using(var db=new MySqlConnection(cs!))
        {
            await db.OpenAsync();
            async Task Execute(string sql)
            {
                await using var cmd=new MySqlCommand(sql,db);
                foreach(var (key,value) in new (string,object)[]{("@t",tenant.ToString("D")),("@u",admin.ToString("D")),
                    ("@c",campus.ToString("D")),("@slug",slug),("@kind",kind),("@email",email),
                    ("@upper",email.ToUpperInvariant()),("@hash",new PasswordHasher<object>().HashPassword(new object(),Password))})
                    cmd.Parameters.AddWithValue(key,value);
                await cmd.ExecuteNonQueryAsync();
            }
            await Execute("INSERT INTO tenants(id,slug,display_name,kind) VALUES(@t,@slug,'Training Test',@kind)");
            await Execute("INSERT INTO identity_users(id,email,email_normalized,password_hash,display_name) VALUES(@u,@email,@upper,@hash,'Training Admin')");
            await Execute("INSERT INTO tenant_memberships(tenant_id,subject_id,role_code) VALUES(@t,@u,'ADMIN')");
            await Execute("INSERT INTO campuses(id,tenant_id,code,display_name) VALUES(@c,@t,'MAIN','Main Centre')");
            await Execute("INSERT INTO institution_subscriptions(tenant_id,plan_code) VALUES(@t,'PILOT')");
        }
        var client=host!.CreateClient(new WebApplicationFactoryClientOptions{AllowAutoRedirect=false});
        using var login=await client.PostAsJsonAsync("/api/v1/identity/login",new LoginRequest(slug,email,Password));
        Assert.Equal(HttpStatusCode.OK,login.StatusCode);
        client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",
            (await login.Content.ReadFromJsonAsync<LoginResponse>())!.AccessToken);
        var centre=new Centre(client,campus,null!,null!);
        var year=await centre.Post<AcademicYear>("academic/years",
            new AcademicYearCreate(campus,"2026-27","Session 2026-27",new DateOnly(2026,6,1),new DateOnly(2027,5,31)));
        var program=await centre.Post<AcademicItem>("academic/catalog",
            new AcademicItemCreate(campus,"PROGRAM","MAIN","Main Program",null,null,null,null,null));
        return centre with {Year=year,Program=program};
    }

    [Fact]
    public async Task RegistrationAcceptsTrainingCentres()
    {
        if(host is null)return;
        using var client=host.CreateClient();
        using var response=await client.PostAsJsonAsync("/api/v1/institution-registration/requests",
            new RegistrationRequest("abacus-"+Guid.NewGuid().ToString("N"),"Bright Abacus Centre","Training",Guid.NewGuid().ToString("N")+"@example.org"));
        Assert.True(response.IsSuccessStatusCode,await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task TrainingCentreSeesItsModulesButNotAdvancedCollege()
    {
        if(host is null)return;
        var centre=await CreateAsync("Training");
        var modules=(await centre.Client.GetFromJsonAsync<TenantModuleDashboard>("/api/v1/tenant/modules"))!;
        Assert.Equal("Training",modules.InstitutionKind);
        Assert.DoesNotContain(modules.Modules,x=>x.Id=="college");
        using var college=await centre.Client.GetAsync($"/api/v1/college/programs?campusId={centre.Campus:D}");
        Assert.Equal(HttpStatusCode.Forbidden,college.StatusCode);
    }

    [Fact]
    public async Task StudentJoinsSeveralBatchesAndIsMarkedInEachOnTheSameDay()
    {
        if(host is null)return;
        var centre=await CreateAsync("Training");
        var abacus=await centre.Batch("ABACUS-L1");var maths=await centre.Batch("VEDIC-L1");
        var student=await centre.Student("Asha");
        var first=await centre.Enroll(student,abacus);var second=await centre.Enroll(student,maths);
        using var repeat=await centre.TryEnroll(student,abacus);
        Assert.Equal(HttpStatusCode.Conflict,repeat.StatusCode);
        var day=new DateOnly(2026,11,16);
        var present=await centre.Post<AttendanceRecord>("attendance/students",
            new StudentAttendanceMark(centre.Campus,first.Id,day,null,"PRESENT",null));
        var absent=await centre.Post<AttendanceRecord>("attendance/students",
            new StudentAttendanceMark(centre.Campus,second.Id,day,null,"ABSENT",null));
        Assert.NotEqual(present.Id,absent.Id);
        var corrected=await centre.Post<AttendanceRecord>("attendance/students",
            new StudentAttendanceMark(centre.Campus,second.Id,day,null,"LATE",null));
        Assert.Equal(absent.Id,corrected.Id);
    }

    [Fact]
    public async Task MovingLevelOrLeavingOneBatchKeepsTheOthers()
    {
        if(host is null)return;
        var centre=await CreateAsync("Training");
        var level1=await centre.Batch("LEVEL-1");var level2=await centre.Batch("LEVEL-2");var maths=await centre.Batch("VEDIC-L1");
        var student=await centre.Student("Asha");
        var abacus=await centre.Enroll(student,level1);var vedic=await centre.Enroll(student,maths);
        LifecycleCommand Promote(Guid? from)=>new("PROMOTE",null,centre.Year.Id,level2.Id,"Passed level 1",from);
        Assert.Equal(HttpStatusCode.BadRequest,await centre.Lifecycle(student,Promote(null)));
        Assert.Equal(HttpStatusCode.NotFound,await centre.Lifecycle(student,Promote(Guid.NewGuid())));
        Assert.Equal(HttpStatusCode.NoContent,await centre.Lifecycle(student,Promote(abacus.Id)));
        var after=await centre.Enrollments(student);
        Assert.Equal("PROMOTED",after.Single(x=>x.Id==abacus.Id).Status);
        Assert.Equal("ACTIVE",after.Single(x=>x.Id==vedic.Id).Status);
        Assert.Equal("ACTIVE",after.Single(x=>x.AcademicItemId==level2.Id).Status);

        Assert.Equal(HttpStatusCode.NoContent,await centre.Lifecycle(student,new("WITHDRAW",null,null,null,"Left maths",vedic.Id)));
        var record=await centre.Client.GetFromJsonAsync<StudentRecord>($"/api/v1/students/{student.Id:D}?campusId={centre.Campus:D}");
        Assert.Equal("ACTIVE",record!.Status);
        await centre.Enroll(student,maths); // A student who left a batch can rejoin it.
        Assert.Equal(2,(await centre.Enrollments(student)).Count(x=>x.Status=="ACTIVE"));
        Assert.Equal(HttpStatusCode.NoContent,await centre.Lifecycle(student,new("WITHDRAW",null,null,null,"Left centre")));
        Assert.DoesNotContain(await centre.Enrollments(student),x=>x.Status=="ACTIVE");
    }

    [Theory]
    [InlineData("School")]
    [InlineData("College")]
    [InlineData("Mixed")]
    public async Task OtherInstitutionsKeepOneEnrollmentPerYear(string kind)
    {
        if(host is null)return;
        var school=await CreateAsync(kind);
        var first=await school.Batch("B1");var second=await school.Batch("B2");
        var student=await school.Student("Ravi");
        var enrollment=await school.Enroll(student,first);
        using var blocked=await school.TryEnroll(student,second);
        Assert.Equal(HttpStatusCode.Conflict,blocked.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,await school.Lifecycle(student,new("PROMOTE",null,school.Year.Id,second.Id,null)));
        Assert.Equal(HttpStatusCode.BadRequest,await school.Lifecycle(student,new("WITHDRAW",null,null,null,null,enrollment.Id)));
        Assert.Equal("ACTIVE",Assert.Single(await school.Enrollments(student)).Status);
    }

    [Fact]
    public async Task NegativeMarksAreLimitedPerAssessmentAndPublishedResultsAreRanked()
    {
        if(host is null)return;
        var centre=await CreateAsync("Training");
        var morning=await centre.Batch("JEE-AM");var evening=await centre.Batch("JEE-PM");
        var physics=await centre.Post<AcademicItem>("academic/catalog",
            new AcademicItemCreate(centre.Campus,"SUBJECT","PHY","Physics",null,null,null,null,null));
        var scheme=await centre.Post<GradingSchemeRecord>("exams/schemes",new GradingSchemeCreate(centre.Campus,"JEE","JEE",
            [new("F",0m,34.99m,0m),new("P",35m,100m,10m)]));
        var exam=await centre.Post<ExamRecord>("exams",
            new ExamCreate(centre.Campus,centre.Year.Id,scheme.Id,"MOCK-1","JEE Mock 1","OTHER"));
        AssessmentCreate Paper(AcademicItem batch,decimal min)=>new(centre.Campus,exam.Id,batch.Id,physics.Id,
            new DateOnly(2026,11,16),null,180,300m,90m,1m,min);
        foreach(var invalid in new[]{1m,-300.01m})
        {
            using var rejected=await centre.Client.PostAsJsonAsync("/api/v1/exams/assessments",Paper(morning,invalid));
            Assert.Equal(HttpStatusCode.BadRequest,rejected.StatusCode);
        }
        var am=await centre.Post<AssessmentRecord>("exams/assessments",Paper(morning,-75m));
        var pm=await centre.Post<AssessmentRecord>("exams/assessments",Paper(evening,0m));
        Assert.Equal(-75m,am.MinMarks);

        async Task<EnrollmentRecord> Sit(string name,AcademicItem batch,AssessmentRecord paper,decimal marks)
        {
            var enrollment=await centre.Enroll(await centre.Student(name),batch);
            await centre.Post<MarkRecord>("exams/marks",new MarkCreate(centre.Campus,paper.Id,enrollment.Id,marks,false));
            return enrollment;
        }
        var top=await Sit("Asha",morning,am,240m);
        var low=await Sit("Bala",morning,am,-12m);
        var tied=await Sit("Chitra",evening,pm,240m);
        var third=await Sit("Dev",evening,pm,150m);
        foreach(var (paper,enrollment,marks) in new[]{(am,low,-76m),(pm,third,-1m)})
        {
            using var below=await centre.Client.PostAsJsonAsync("/api/v1/exams/marks",
                new MarkCreate(centre.Campus,paper.Id,enrollment.Id,marks,false));
            Assert.Equal(HttpStatusCode.BadRequest,below.StatusCode);
        }
        var ranksPath=$"/api/v1/exams/{exam.Id:D}/ranks?campusId={centre.Campus:D}";
        Assert.Empty((await centre.Client.GetFromJsonAsync<ExamRank[]>(ranksPath))!);
        foreach(var action in new[]{"approve","publish"})
        {
            using var changed=await centre.Client.PostAsync($"/api/v1/exams/{exam.Id:D}/{action}?campusId={centre.Campus:D}",null);
            Assert.True(changed.IsSuccessStatusCode,await changed.Content.ReadAsStringAsync());
        }
        var ranks=(await centre.Client.GetFromJsonAsync<ExamRank[]>(ranksPath))!.ToDictionary(x=>x.EnrollmentId);
        Assert.Equal((1,1),(ranks[top.Id].Rank,ranks[top.Id].GroupRank));
        Assert.Equal((1,1),(ranks[tied.Id].Rank,ranks[tied.Id].GroupRank));
        Assert.Equal((3,2),(ranks[third.Id].Rank,ranks[third.Id].GroupRank));
        Assert.Equal((4,2),(ranks[low.Id].Rank,ranks[low.Id].GroupRank));
        var result=await centre.Client.GetFromJsonAsync<ResultRecord>(
            $"/api/v1/exams/{exam.Id:D}/results/{low.Id:D}?campusId={centre.Campus:D}");
        Assert.Equal(-12m,result!.Total);Assert.Equal(-4m,result.Percentage);
        Assert.Equal("F",Assert.Single(result.Subjects).Grade);Assert.False(result.Passed);

        var other=await CreateAsync("Training");
        Assert.Empty((await other.Client.GetFromJsonAsync<ExamRank[]>(ranksPath))!);
    }
}
