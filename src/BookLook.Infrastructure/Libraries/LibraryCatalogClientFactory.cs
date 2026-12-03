using BookLook.Application.Abstractions;
using BookLook.Application.Options;
using BookLook.Domain.Enums;
using Microsoft.Extensions.Options;

namespace BookLook.Infrastructure.Libraries;

public sealed class LibraryCatalogClientFactory(
    VegaCasCatalogClient liveKplClient,
    VegaCasCatalogClient liveWplClient,
    DemoLibraryCatalogClient demoKplClient,
    DemoLibraryCatalogClient demoWplClient,
    IOptions<BookLookOptions> options) : ILibraryCatalogClientFactory
{
    public ILibraryCatalogClient GetClient(LibrarySystem librarySystem)
    {
        if (options.Value.UseDemoProviders)
        {
            return librarySystem switch
            {
                LibrarySystem.Kpl => demoKplClient,
                LibrarySystem.Wpl => demoWplClient,
                _ => throw new ArgumentOutOfRangeException(nameof(librarySystem), librarySystem, "Unsupported library system.")
            };
        }

        return librarySystem switch
        {
            LibrarySystem.Kpl => liveKplClient,
            LibrarySystem.Wpl => liveWplClient,
            _ => throw new ArgumentOutOfRangeException(nameof(librarySystem), librarySystem, "Unsupported library system.")
        };
    }
}
