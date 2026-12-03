namespace BookLook.Domain.Enums;

/// <summary>
/// Broad format classification for borrowed library materials.
/// </summary>
public enum MediaType
{
    Book = 1,
    Audiobook = 2,
    Dvd = 3,
    BluRay = 4,
    Magazine = 5,
    VideoGame = 6,
    BoardGame = 7,
    Digital = 8,
    Other = 99
}
