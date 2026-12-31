namespace EduVerse.Domain;

/// <summary>Institution types. Training covers private tuition, coaching and skill centres.</summary>
public static class InstitutionKinds
{
    public const string School="School";
    public const string College="College";
    public const string Mixed="Mixed";
    public const string Training="Training";

    public static bool IsValid(string? kind) => kind is School or College or Mixed or Training;
    public static bool HasCollege(string? kind) => kind is College or Mixed;
}
