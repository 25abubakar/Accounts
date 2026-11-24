using Accounts.DTOs;
using Accounts.Services.Interfaces;

namespace Accounts.Services.Services;

/// <summary>
/// Application-wide realtime delivery is intentionally disabled. Chat uses its
/// dedicated ChatHub and is the only SignalR feature enabled by the application.
/// </summary>
public sealed class NoOpRealtimePublisher : IRealtimePublisher
{
    public Task PublishEventToTenantAsync(int tenantId, RealtimeEventDto message) => Task.CompletedTask;
    public Task PublishEventToIdentityUserAsync(string identityUserId, RealtimeEventDto message) => Task.CompletedTask;
    public Task PublishEventToPersonAsync(Guid personId, RealtimeEventDto message) => Task.CompletedTask;
    public Task PublishEventToStaffAsync(Guid staffId, RealtimeEventDto message) => Task.CompletedTask;
    public Task PublishNotificationToIdentityUserAsync(string identityUserId, RealtimeNotificationDto notification) => Task.CompletedTask;
    public Task PublishNotificationToPersonAsync(Guid personId, RealtimeNotificationDto notification) => Task.CompletedTask;
}
