namespace EduVerse.Application.Identity;

/// <summary>A session ends after a quiet period, and always ends a fixed time after sign-in.</summary>
public static class SessionLifetime
{
    public static readonly TimeSpan Idle = TimeSpan.FromMinutes(20);
    public static readonly TimeSpan Maximum = TimeSpan.FromHours(12);

    /// <returns>The new expiry, or null when the session has reached its maximum age.</returns>
    public static DateTimeOffset? Extend(DateTimeOffset signedIn, DateTimeOffset now)
    {
        var limit = signedIn + Maximum;
        if (signedIn > now || limit <= now) return null;
        var next = now + Idle;
        return next < limit ? next : limit;
    }
}
