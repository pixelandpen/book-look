namespace BookLook.Domain.ValueObjects;

/// <summary>
/// EF Core 11 complex type capturing household reading/usage feedback for a checked-out item.
/// Rating is strictly 1..5 when <see cref="WasReadOrUsed"/> is <c>true</c>, and <c>null</c> (N/A) otherwise.
/// </summary>
public sealed class ReadingFeedback
{
    /// <summary>
    /// <c>true</c> = read/used, <c>false</c> = not read/used, <c>null</c> = not yet recorded.
    /// </summary>
    public bool? WasReadOrUsed { get; set; }

    /// <summary>
    /// Rating from 1 to 5 when <see cref="WasReadOrUsed"/> is <c>true</c>; otherwise <c>null</c> (N/A).
    /// </summary>
    public int? Rating { get; set; }

    /// <summary>
    /// Optional short household note about the item.
    /// </summary>
    public string? Notes { get; set; }

    /// <summary>
    /// Timestamp when the feedback was last updated.
    /// </summary>
    public DateTimeOffset? UpdatedAt { get; set; }

    public string FormattedRating => WasReadOrUsed switch
    {
        true when Rating is >= 1 and <= 5 => $"{Rating}/5",
        true => "Unrated",
        false => "N/A",
        null => "Not recorded"
    };
}
