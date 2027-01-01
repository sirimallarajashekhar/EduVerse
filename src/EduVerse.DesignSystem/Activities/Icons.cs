using Microsoft.AspNetCore.Razor.TagHelpers;

namespace EduVerse.DesignSystem.Activities;

/// <summary>Decorative icon from <c>wwwroot/img/icons.svg</c>. Always sits next to visible text or an accessible name.</summary>
[HtmlTargetElement("ev-icon",TagStructure=TagStructure.NormalOrSelfClosing)]
public sealed class IconTagHelper:TagHelper
{
    public const string Sprite="/_content/EduVerse.DesignSystem/img/icons.svg?v=1";
    public string Name {get;set;}=string.Empty;
    public override void Process(TagHelperContext context,TagHelperOutput output)
    {
        output.TagName="svg";
        output.TagMode=TagMode.StartTagAndEndTag;
        var extra=output.Attributes["class"]?.Value?.ToString();
        output.Attributes.SetAttribute("class",extra is null?"ev-icon":"ev-icon "+extra);
        output.Attributes.SetAttribute("aria-hidden","true");
        output.Attributes.SetAttribute("focusable","false");
        output.Content.SetHtmlContent($"<use href=\"{Sprite}#{System.Text.Encodings.Web.HtmlEncoder.Default.Encode(Name)}\"></use>");
    }
}

/// <summary>Picks an icon for a menu or an activity. Presentation only.</summary>
public static class ActivityIcons
{
    private static readonly Dictionary<string,string> Menus=new(StringComparer.Ordinal)
    {
        ["/hrms"]="briefcase",["/ams"]="box",["/admin/learning"]="chat",["/portal/parent"]="users",
        ["/portal/student"]="cap",["/portal/learning-review"]="shield",["/portal/teacher"]="book",
        ["/admin/college"]="cap",["/admin/users"]="users",["/admin/academics"]="cap",["/admin/operations"]="bus",
        ["/admin/exams"]="trophy",["/admin/reporting"]="chart",["/admin/workflows"]="flow",
        ["/platform/console"]="grid",["/admin/rbac"]="shield",["/admin/institution"]="bank",
        ["/admin/finance"]="rupee",["/admin/attendance"]="calendar",["/admin/reports"]="chart",["/admin/students"]="users"
    };

    // First match wins, so the more specific words come first.
    private static readonly (string Word,string Icon)[] Words=
    [
        ("withdraw","user-minus"),("end employment","user-minus"),("offboarding","user-minus"),
        ("register student","user-plus"),("register employee","user-plus"),("assign faculty","user-plus"),("invite","user-plus"),
        ("enroll","user-plus"),("link","link"),("upload","upload"),("download","download"),("export","download"),
        ("print","printer"),("message","chat"),("conversation","chat"),("thread","chat"),("announcement","bell"),("inbox","bell"),
        ("calendar","calendar"),("academic year","calendar"),("term","calendar"),("period","calendar"),("timetable","calendar"),
        ("attendance","calendar"),("leave","calendar"),
        ("payment","rupee"),("refund","rupee"),("fee","rupee"),("bill","rupee"),("discount","rupee"),("concession","rupee"),
        ("salary","rupee"),("finance","rupee"),("reconciliation","check"),
        ("approve","check"),("publish","send"),("submit","send"),("ready","check"),("activate","check"),("complete","check"),
        ("clearance","check"),("cancel","cross"),("dispose","cross"),("retire","cross"),
        ("grade","star"),("marks","pen"),("result","trophy"),("exam","trophy"),("assessment","trophy"),("scheme","file"),
        ("program","cap"),("promote","cap"),("transfer","swap"),("return","swap"),("reserve","clock"),
        ("class","users"),("batch","users"),("student","users"),("guardian","users"),("admission","users"),("employee","user"),
        ("section","grid"),("module","grid"),
        ("course","book"),("subject","book"),("semester","book"),("lesson","book"),("title","book"),("copy","book"),
        ("assignment","pen"),("vehicle","bus"),("route","bus"),("stop","bus"),("bed","bed"),("room","bed"),("block","building"),
        ("campus","bank"),("department","building"),("building","building"),("institution","bank"),
        ("role","shield"),("permission","shield"),("access","shield"),("setting","gear"),("maintenance","gear"),("work order","gear"),
        ("stock","box"),("asset","box"),("purchase","box"),("vendor","briefcase"),("category","grid"),("designation","briefcase"),
        ("report","chart"),("overview","chart"),("preview","chart"),("refresh","swap"),("load","swap"),("application","file"),
        ("profile","pen"),("save","pen"),("edit","pen"),("update","pen")
    ];

    public static string ForMenu(string basePath)=>Menus.GetValueOrDefault(basePath,"grid");

    public static string ForActivity(string title)
    {
        foreach(var (word,icon) in Words)
            if(title.Contains(word,StringComparison.OrdinalIgnoreCase))return icon;
        return "plus";
    }

    /// <summary>"View …" activities only show records; everything else changes something.</summary>
    public static bool IsView(ActivityLink activity)=>activity.Title.StartsWith("View ",StringComparison.Ordinal);
}
