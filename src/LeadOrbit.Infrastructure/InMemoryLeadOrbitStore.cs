using System.Collections.Concurrent;
using System.Security.Cryptography;
using LeadOrbit.Application;
using LeadOrbit.Domain;

namespace LeadOrbit.Infrastructure;

public sealed class InMemoryLeadOrbitStore : ILeadOrbitStore
{
    private readonly ConcurrentDictionary<string, Lead> _leads = new();
    private readonly ConcurrentDictionary<string, Deal> _deals = new();
    private readonly ConcurrentDictionary<string, SalesTask> _tasks = new();
    private readonly ConcurrentDictionary<string, Activity> _activities = new();

    public Task<PagedResponse<Lead>> GetLeadsAsync(Guid org, string? search, LeadStatus? status, int page, int size, CancellationToken ct)
    { var q = _leads.Values.Where(x => x.OrganizationId == org); if (!string.IsNullOrWhiteSpace(search)) q = q.Where(x => $"{x.FirstName} {x.LastName} {x.Email} {x.Company}".Contains(search, StringComparison.OrdinalIgnoreCase)); if (status is not null) q = q.Where(x => x.Status == status); return Task.FromResult(Page(q.OrderByDescending(x => x.UpdatedAt), page, size)); }
    public Task<Lead?> GetLeadAsync(Guid org, string id, CancellationToken ct) => Task.FromResult(_leads.TryGetValue(id, out var value) && value.OrganizationId == org ? value : null);
    public Task<Lead> AddLeadAsync(Lead value, CancellationToken ct) { _leads[value.Id] = value; AddActivity(value.OrganizationId, value.OwnerId, "lead.created", $"Lead {value.FirstName} {value.LastName} created"); return Task.FromResult(value); }
    public Task<bool> UpdateLeadAsync(Lead value, CancellationToken ct) { _leads[value.Id] = value; AddActivity(value.OrganizationId, value.OwnerId, "lead.updated", $"Lead {value.FirstName} {value.LastName} updated"); return Task.FromResult(true); }
    public Task<PagedResponse<Deal>> GetDealsAsync(Guid org, int page, int size, CancellationToken ct) => Task.FromResult(Page(_deals.Values.Where(x => x.OrganizationId == org).OrderByDescending(x => x.UpdatedAt), page, size));
    public Task<Deal> AddDealAsync(Deal value, CancellationToken ct) { _deals[value.Id] = value; AddActivity(value.OrganizationId, value.OwnerId, "deal.created", $"Deal {value.Name} created"); return Task.FromResult(value); }
    public Task<PagedResponse<SalesTask>> GetTasksAsync(Guid org, bool? completed, int page, int size, CancellationToken ct) { var q = _tasks.Values.Where(x => x.OrganizationId == org); if (completed is not null) q = q.Where(x => x.IsCompleted == completed); return Task.FromResult(Page(q.OrderBy(x => x.DueAt), page, size)); }
    public Task<SalesTask> AddTaskAsync(SalesTask value, CancellationToken ct) { _tasks[value.Id] = value; AddActivity(value.OrganizationId, value.AssigneeId, "task.created", $"Task {value.Title} created"); return Task.FromResult(value); }
    public Task<DashboardResponse> GetDashboardAsync(Guid org, CancellationToken ct) => Task.FromResult(new DashboardResponse(_leads.Values.Count(x => x.OrganizationId == org), _deals.Values.Count(x => x.OrganizationId == org && x.Status == DealStatus.Open), _tasks.Values.Count(x => x.OrganizationId == org && !x.IsCompleted), _deals.Values.Where(x => x.OrganizationId == org && x.Status == DealStatus.Open).Sum(x => x.Value), _activities.Values.Where(x => x.OrganizationId == org).OrderByDescending(x => x.OccurredAt).Take(10).ToList()));
    private void AddActivity(Guid org, Guid actor, string type, string subject) { var a = new Activity { OrganizationId = org, ActorId = actor, Type = type, Subject = subject }; _activities[a.Id] = a; }
    private static PagedResponse<T> Page<T>(IEnumerable<T> source, int page, int size) { var list = source.ToList(); return new(list.Skip((page - 1) * size).Take(size).ToList(), page, size, list.Count); }
}

public sealed class DevelopmentSessionService : ISessionService
{
    private sealed record Session(string AccessHash, string RefreshHash, DateTimeOffset AccessExpires, DateTimeOffset RefreshExpires, UserContext User);
    private readonly ConcurrentDictionary<string, Session> _access = new();
    private readonly ConcurrentDictionary<string, Session> _refresh = new();
    private static readonly UserContext DemoUser = new(Guid.Parse("20000000-0000-0000-0000-000000000001"), Guid.Parse("10000000-0000-0000-0000-000000000001"), "Demo Sales Manager", "SalesManager");
    public AuthResponse Login(LoginRequest request) { if (!string.Equals(request.Email, "demo@leadorbit.local", StringComparison.OrdinalIgnoreCase) || request.Password != "LeadOrbit!123") throw new UnauthorizedAccessException(); return Issue(DemoUser); }
    public AuthResponse Refresh(string token) { if (!_refresh.TryRemove(Hash(token), out var session) || session.RefreshExpires <= DateTimeOffset.UtcNow) throw new UnauthorizedAccessException(); _access.TryRemove(session.AccessHash, out _); return Issue(session.User); }
    public UserContext? ValidateAccessToken(string token) => _access.TryGetValue(Hash(token), out var session) && session.AccessExpires > DateTimeOffset.UtcNow ? session.User : null;
    public void Logout(string token) { if (_refresh.TryRemove(Hash(token), out var session)) _access.TryRemove(session.AccessHash, out _); }
    public AuthResponse Issue(UserContext user) { var access = Token(); var refresh = Token(); var expires = DateTimeOffset.UtcNow.AddMinutes(15); var session = new Session(Hash(access), Hash(refresh), expires, DateTimeOffset.UtcNow.AddDays(14), user); _access[session.AccessHash] = session; _refresh[session.RefreshHash] = session; return new(access, refresh, expires, user); }
    private static string Token() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));
}
