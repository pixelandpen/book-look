namespace BookLook.Domain.Enums;

/// <summary>
/// Supported public library systems in Waterloo Region.
/// </summary>
public enum LibrarySystem
{
    /// <summary>Kitchener Public Library (kpl.org).</summary>
    Kpl = 1,

    /// <summary>Waterloo Public Library (wpl.ca).</summary>
    Wpl = 2
}

public static class LibrarySystemMetadata
{
    public static string DisplayName(this LibrarySystem system) => system switch
    {
        LibrarySystem.Kpl => "Kitchener Public Library",
        LibrarySystem.Wpl => "Waterloo Public Library",
        _ => throw new ArgumentOutOfRangeException(nameof(system), system, "Unsupported library system.")
    };

    public static string ShortCode(this LibrarySystem system) => system switch
    {
        LibrarySystem.Kpl => "KPL",
        LibrarySystem.Wpl => "WPL",
        _ => throw new ArgumentOutOfRangeException(nameof(system), system, "Unsupported library system.")
    };

    public static string WebsiteUrl(this LibrarySystem system) => system switch
    {
        LibrarySystem.Kpl => "https://kpl-kitch.ca.iiivega.com",
        LibrarySystem.Wpl => "https://wpl-kitch.ca.iiivega.com",
        _ => throw new ArgumentOutOfRangeException(nameof(system), system, "Unsupported library system.")
    };

    public static string PortalUrl(this LibrarySystem system) => $"{system.WebsiteUrl()}/portal";
}
