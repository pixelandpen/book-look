using BookLook.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace BookLook.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddBookLookApplication(this IServiceCollection services)
    {
        services.AddScoped<AuthService>();
        services.AddScoped<FamilyAccountService>();
        services.AddScoped<MemberService>();
        services.AddScoped<LibrarySyncService>();
        services.AddScoped<CheckoutService>();
        return services;
    }
}
