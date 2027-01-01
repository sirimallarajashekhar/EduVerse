namespace EduVerse.Contracts;

/// <summary>Who sent it and from which institution always comes from the signed-in account, never from here.</summary>
public sealed record FeedbackRequest(string? Category, string? Message)
{
    public const int MaxMessageLength = 2000;
    public static readonly IReadOnlyList<string> Categories = ["Problem", "Suggestion", "Question", "Other"];
}
/// <summary>How the saved message was passed on. STORED means it was kept but not emailed.</summary>
public sealed record FeedbackAccepted(string Delivery)
{
    public const string Email = "EMAIL";
    public const string Folder = "FOLDER";
    public const string Stored = "STORED";
}

/// <summary>The feedback mail account, for a platform operator. The password itself is never returned.</summary>
public sealed record FeedbackMailView(bool KeyReady, bool Unreadable, bool HasPassword,
    string? To, string? Sender, string? Host, int? Port, DateTime? UpdatedUtc);
/// <summary>A blank password keeps the saved one, as long as the account and server stay the same.</summary>
public sealed record FeedbackMailSave(string? To, string? Sender, string? Host, int Port, string? Password);
/// <summary>Everything but the time and delivery is null when the message cannot be decrypted.</summary>
public sealed record FeedbackMessageView(Guid Id, DateTime CreatedUtc, string Delivery,
    string? Institution, string? Name, string? Email, string? Category, string? Message);
