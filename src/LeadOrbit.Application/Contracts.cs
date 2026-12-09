using LeadOrbit.Domain;
using System.Text.Json;

namespace LeadOrbit.Application;

public sealed record UserContext(Guid UserId, Guid OrganizationId, string Name, string Role);
public sealed record LoginRequest(string Email, string Password);
public sealed record AuthResponse(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt, UserContext User);
public sealed record RefreshRequest(string RefreshToken);
public sealed record RegisterRequest(string FullName, string Email, string Password);
public sealed record VerifyRegistrationRequest(string RegistrationId, string Code);
public sealed record RegistrationPendingResponse(string RegistrationId, DateTimeOffset ExpiresAt, string MaskedEmail);
public sealed record RegistrationVerifiedResponse(Guid UserId, string FullName, string Email, string QrPayload, bool PasskeyReady);
public sealed record CreateLeadRequest(string FirstName, string LastName, string? Email, string? Phone, string? Company);
public sealed record UpdateLeadRequest(string FirstName, string LastName, string? Email, string? Phone, string? Company, LeadStatus Status);
public sealed record CreateDealRequest(string Name, decimal Value, string Currency, string Stage, DateOnly? ExpectedCloseDate);
public sealed record CreateTaskRequest(string Title, DateTimeOffset? DueAt, TaskPriority Priority);
public sealed record DashboardResponse(int TotalLeads, int ActiveDeals, int PendingTasks, decimal OpenPipelineValue, IReadOnlyList<Activity> RecentActivities);
public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)
{
    public bool HasNextPage => Page * PageSize < TotalCount;
}

public sealed record SyncMutation(string EntityType, string EntityId, string Operation, DateTimeOffset UpdatedAt, JsonElement Payload);
public sealed record SyncPushRequest(IReadOnlyList<SyncMutation> Changes);
public sealed record SyncAccepted(string EntityType, string EntityId, long Version);
public sealed record SyncPushResponse(IReadOnlyList<SyncAccepted> Accepted, long Cursor);
public sealed record SyncChange(long Sequence, string EntityType, string EntityId, string Operation, long Version, DateTimeOffset ChangedAt, JsonElement? Payload);
public sealed record SyncPullResponse(long Cursor, IReadOnlyList<SyncChange> Changes);
public sealed record SyncedQuotation(string Id, string? LeadId, string Title, decimal MonthlyKwh, string Market, string SystemType, decimal SolarArrayKw, int PanelCount, decimal InverterKw, decimal BatteryKwh, decimal EstimatedLow, decimal EstimatedHigh, string Currency, decimal MonthlySavings, bool Diy, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
public sealed record SendQuotationEmailRequest(string RecipientEmail, string Title, decimal MonthlyKwh, string Market, string SystemType, decimal SolarArrayKw, int PanelCount, decimal InverterKw, decimal BatteryKwh, decimal EstimatedLow, decimal EstimatedHigh, string Currency, decimal MonthlySavings, bool Diy);
public sealed record AuditEventRequest(string Action, string? EntityType, string? EntityId, string? Details);

public interface ILeadOrbitStore
{
    Task<PagedResponse<Lead>> GetLeadsAsync(Guid organizationId, string? search, LeadStatus? status, int page, int pageSize, CancellationToken ct);
    Task<Lead?> GetLeadAsync(Guid organizationId, string id, CancellationToken ct);
    Task<Lead> AddLeadAsync(Lead lead, CancellationToken ct);
    Task<bool> UpdateLeadAsync(Lead lead, CancellationToken ct);
    Task<PagedResponse<Deal>> GetDealsAsync(Guid organizationId, int page, int pageSize, CancellationToken ct);
    Task<Deal> AddDealAsync(Deal deal, CancellationToken ct);
    Task<PagedResponse<SalesTask>> GetTasksAsync(Guid organizationId, bool? completed, int page, int pageSize, CancellationToken ct);
    Task<SalesTask> AddTaskAsync(SalesTask task, CancellationToken ct);
    Task<DashboardResponse> GetDashboardAsync(Guid organizationId, CancellationToken ct);
}

public interface IMobileSyncStore
{
    bool IsAvailable { get; }
    Task InitializeAsync(CancellationToken ct);
    Task<SyncPushResponse> PushAsync(UserContext user, SyncPushRequest request, CancellationToken ct);
    Task<SyncPullResponse> PullAsync(UserContext user, long after, int limit, CancellationToken ct);
    Task<IReadOnlyList<SyncedQuotation>> GetQuotationsAsync(UserContext user, CancellationToken ct);
}

public interface IAuditTrail
{
    Task RecordAsync(UserContext? user, string action, string? entityType, string? entityId, string? details, CancellationToken ct);
}

public interface ISessionService
{
    AuthResponse Login(LoginRequest request);
    AuthResponse Refresh(string refreshToken);
    UserContext? ValidateAccessToken(string accessToken);
    AuthResponse Issue(UserContext user);
    void Logout(string refreshToken);
}
