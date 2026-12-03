using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace BookLook.Infrastructure.Persistence;

/// <summary>
/// Design-time factory for <c>dotnet ef migrations</c> targeting PostgreSQL.
/// </summary>
public sealed class BookLookDbContextFactory : IDesignTimeDbContextFactory<BookLookDbContext>
{
    public BookLookDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
            ?? "Host=localhost;Port=5432;Database=booklook;Username=booklook;Password=booklook";

        var optionsBuilder = new DbContextOptionsBuilder<BookLookDbContext>();
        optionsBuilder.UseNpgsql(connectionString);
        return new BookLookDbContext(optionsBuilder.Options);
    }
}
