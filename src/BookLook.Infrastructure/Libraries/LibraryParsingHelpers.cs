using System.Globalization;
using System.Text.Json;
using BookLook.Domain.Enums;

namespace BookLook.Infrastructure.Libraries;

public static class LibraryParsingHelpers
{
    private static readonly string[] DateFormats =
    [
        "yyyy-MM-dd",
        "MM/dd/yyyy",
        "M/d/yyyy",
        "MMM d, yyyy",
        "MMMM d, yyyy",
        "dd/MM/yyyy",
        "d MMM yyyy",
        "yyyy-MM-ddTHH:mm:ssZ",
        "yyyy-MM-ddTHH:mm:sszzz"
    ];

    public static DateOnly? TryParseLibraryDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var cleaned = raw.Trim();
        if (cleaned.StartsWith("Due ", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[4..].Trim();
        }

        if (DateOnly.TryParseExact(cleaned, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
        {
            return exact;
        }

        if (DateTimeOffset.TryParse(cleaned, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
        {
            return DateOnly.FromDateTime(dto.UtcDateTime);
        }

        if (DateOnly.TryParse(cleaned, CultureInfo.InvariantCulture, DateTimeStyles.None, out var general))
        {
            return general;
        }

        return null;
    }

    public static MediaType InferMediaType(string? rawFormat)
    {
        if (string.IsNullOrWhiteSpace(rawFormat))
        {
            return MediaType.Book;
        }

        var value = rawFormat.Trim().ToLowerInvariant();
        if (value.Contains("audiobook", StringComparison.Ordinal) || value.Contains("audio", StringComparison.Ordinal))
        {
            return MediaType.Audiobook;
        }

        if (value.Contains("blu-ray", StringComparison.Ordinal) || value.Contains("bluray", StringComparison.Ordinal))
        {
            return MediaType.BluRay;
        }

        if (value.Contains("dvd", StringComparison.Ordinal) || value.Contains("video disc", StringComparison.Ordinal))
        {
            return MediaType.Dvd;
        }

        if (value.Contains("magazine", StringComparison.Ordinal) || value.Contains("periodical", StringComparison.Ordinal))
        {
            return MediaType.Magazine;
        }

        if (value.Contains("video game", StringComparison.Ordinal) || value.Contains("switch", StringComparison.Ordinal) ||
            value.Contains("playstation", StringComparison.Ordinal) || value.Contains("xbox", StringComparison.Ordinal))
        {
            return MediaType.VideoGame;
        }

        if (value.Contains("board game", StringComparison.Ordinal) || value.Contains("kit", StringComparison.Ordinal))
        {
            return MediaType.BoardGame;
        }

        if (value.Contains("ebook", StringComparison.Ordinal) || value.Contains("e-book", StringComparison.Ordinal) ||
            value.Contains("digital", StringComparison.Ordinal))
        {
            return MediaType.Digital;
        }

        if (value.Contains("book", StringComparison.Ordinal) || value.Contains("print", StringComparison.Ordinal) ||
            value.Contains("graphic novel", StringComparison.Ordinal))
        {
            return MediaType.Book;
        }

        return MediaType.Other;
    }

    public static bool IndicatesHoldByOthers(string? statusText)
    {
        if (string.IsNullOrWhiteSpace(statusText))
        {
            return false;
        }

        return statusText.Contains("on hold", StringComparison.OrdinalIgnoreCase) ||
               statusText.Contains("holds on item", StringComparison.OrdinalIgnoreCase) ||
               statusText.Contains("requested by another", StringComparison.OrdinalIgnoreCase) ||
               statusText.Contains("waiting list", StringComparison.OrdinalIgnoreCase) ||
               statusText.Contains("cannot renew - hold", StringComparison.OrdinalIgnoreCase);
    }

    public static string? GetStringProperty(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
            {
                var value = prop.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value.Trim();
                }
            }
        }

        return null;
    }

    public static int? GetIntProperty(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out var prop))
            {
                continue;
            }

            if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var n))
            {
                return n;
            }

            if (prop.ValueKind == JsonValueKind.String && int.TryParse(prop.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    public static bool? GetBoolProperty(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out var prop))
            {
                continue;
            }

            if (prop.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                return prop.GetBoolean();
            }
        }

        return null;
    }
}
