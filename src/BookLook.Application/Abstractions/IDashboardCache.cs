using BookLook.Application.Contracts;

namespace BookLook.Application.Abstractions;

public interface IDashboardCache
{
    Task<DashboardResponse?> GetDashboardAsync(Guid familyId, CancellationToken cancellationToken = default);

    Task SetDashboardAsync(Guid familyId, DashboardResponse dashboard, CancellationToken cancellationToken = default);

    Task InvalidateAsync(Guid familyId, CancellationToken cancellationToken = default);
}
