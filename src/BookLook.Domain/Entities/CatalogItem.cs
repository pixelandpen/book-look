using BookLook.Domain.Enums;

namespace BookLook.Domain.Entities;

/// <summary>
/// Persistent catalog entry captured from KPL or WPL. Every borrowed book or media item
/// is stored in PostgreSQL so household reading/viewing history survives item returns.
/// </summary>
public sealed class CatalogItem
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public LibrarySystem LibrarySystem { get; set; }

    /// <summary>Library-native bibliographic or record identifier.</summary>
    public required string ExternalCatalogId { get; set; }

    public required string Title { get; set; }

    public string? Author { get; set; }

    public MediaType MediaType { get; set; } = MediaType.Book;

    public string? Isbn { get; set; }

    public string? CallNumber { get; set; }

    public string? Publisher { get; set; }

    public int? PublicationYear { get; set; }

    public string? CoverImageUrl { get; set; }

    public string? CatalogUrl { get; set; }

    public DateTimeOffset FirstSeenAt { get; set; }

    public DateTimeOffset LastSeenAt { get; set; }

    public ICollection<CheckoutRecord> CheckoutRecords { get; } = [];
}
