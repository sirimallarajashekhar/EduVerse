using EduVerse.Contracts;
using EduVerse.Domain;

namespace EduVerse.Api.Modules;

/// <summary>Explicit route allowlist for real MVC screens; API owns module applicability and subscription policy.</summary>
public static class TenantModuleCatalog
{
    private sealed record Definition(string Id,string Name,string Route,string Feature,string Description,bool CollegeOnly=false);
    private static readonly Definition[] Catalog =
    [
        new("institution","Institution Management","/admin/institution","core","Campuses, profile and settings"),
        new("users","User Management","/admin/users","core","Institution users and access"),
        new("academics","Academics","/admin/academics","academics","Years, classes and subjects"),
        new("students","Admissions & Students","/admin/students","core","Admissions and student records"),
        new("attendance","Attendance & Timetables","/admin/attendance","academics","Daily attendance and schedules"),
        new("finance","Fees & Finance","/admin/finance","finance","Fees, collections and receipts"),
        new("exams","Exams & Results","/admin/exams","academics","Assessments and results"),
        new("operations","Library, Transport & Hostel","/admin/operations","operations","Institution operations"),
        new("learning","Learning & Communication","/admin/learning","learning","Course materials and messaging"),
        new("college","Advanced College","/admin/college","college","Semesters, electives and CGPA",true),
        new("reporting","Reporting","/admin/reporting","reports","Institution reporting"),
        new("workflows","Cross-module Workflows","/admin/workflows","workflows","Cross-module processes"),
        new("ams","Asset Management","/ams","ams","Assets, inventory and maintenance"),
        new("hrms","Human Resources","/hrms","hrms","Employees, leave and payroll")
    ];
    // Coaching and training centres work with programs and batches rather than grades and sections.
    private static readonly IReadOnlyDictionary<string,string> TrainingDescriptions=new Dictionary<string,string>(StringComparer.Ordinal)
    {
        ["academics"]="Programs, courses, batches and subjects",
        ["attendance"]="Batch attendance and schedules",
        ["exams"]="Tests, negative marking, ranks and results"
    };
    /// <summary>Discover every defined module without claiming tenant access.</summary>
    public static IReadOnlyList<TenantModule> ForPlatformOverview() =>
        Catalog.Select(x=>new TenantModule(x.Id,x.Name,x.Route,x.Description,
            x.Feature,false,"Select an institution to inspect subscription and access"))
            .ToArray();

    public static IReadOnlyList<TenantModule> ForAdmin(string kind,IReadOnlyCollection<string> features)
    {
        ArgumentNullException.ThrowIfNull(features);
        if(!InstitutionKinds.IsValid(kind))
            throw new ArgumentException("Invalid institution type.",nameof(kind));
        return Catalog.Where(x=>!x.CollegeOnly || InstitutionKinds.HasCollege(kind))
            .Select(x=>
            {
                var enabled=features.Contains(x.Feature);
                var description=kind==InstitutionKinds.Training
                    ? TrainingDescriptions.GetValueOrDefault(x.Id,x.Description) : x.Description;
                return new TenantModule(x.Id,x.Name,x.Route,description,x.Feature,enabled,
                    enabled?null:"Not included in the active subscription");
            }).ToArray();
    }
}
