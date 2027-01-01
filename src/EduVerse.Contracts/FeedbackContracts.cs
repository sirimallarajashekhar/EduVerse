namespace EduVerse.Contracts;

/// <summary>Who sent it and from which institution always comes from the signed-in account, never from here.</summary>
public sealed record FeedbackRequest(string? Category, string? Message)
{
    public const int MaxMessageLength = 2000;
    public static readonly IReadOnlyList<string> Categories = ["Problem", "Suggestion", "Question", "Other"];
}
/// <summary>EMAIL, or FOLDER when a local test installation saved it as a file instead.</summary>
public sealed record FeedbackAccepted(string Delivery)
{
    public const string Email = "EMAIL";
    public const string Folder = "FOLDER";
}
