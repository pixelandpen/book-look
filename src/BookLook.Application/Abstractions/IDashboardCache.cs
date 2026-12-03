using BookLook.Application.Contracts;

namespace BookLook.Application.Abstractions;

public interface IDashboardCache
{
    Task<DashboardResponse?> GetDashboardAsync(CancellationToken cancellationToken = default);

    Task SetDashboardAsync(DashboardResponse dashboard, CancellationToken cancellationToken = default);

    Task InvalidateAsync(CancellationToken cancellationToken = default);
}
