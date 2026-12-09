using LeadOrbit.Domain;

namespace LeadOrbit.Application;

public sealed class CrmService(ILeadOrbitStore store)
{
    public Task<PagedResponse<Lead>> GetLeadsAsync(UserContext user, string? search, LeadStatus? status, int page, int pageSize, CancellationToken ct) => store.GetLeadsAsync(user.OrganizationId, search, status, NormalizePage(page), NormalizeSize(pageSize), ct);
    public Task<Lead?> GetLeadAsync(UserContext user, string id, CancellationToken ct) => store.GetLeadAsync(user.OrganizationId, id, ct);
    public Task<PagedResponse<Deal>> GetDealsAsync(UserContext user, int page, int pageSize, CancellationToken ct) => store.GetDealsAsync(user.OrganizationId, NormalizePage(page), NormalizeSize(pageSize), ct);
    public Task<PagedResponse<SalesTask>> GetTasksAsync(UserContext user, bool? completed, int page, int pageSize, CancellationToken ct) => store.GetTasksAsync(user.OrganizationId, completed, NormalizePage(page), NormalizeSize(pageSize), ct);
    public Task<DashboardResponse> GetDashboardAsync(UserContext user, CancellationToken ct) => store.GetDashboardAsync(user.OrganizationId, ct);

    public Task<Lead> CreateLeadAsync(UserContext user, CreateLeadRequest request, CancellationToken ct)
    {
        Validate(request.FirstName, nameof(request.FirstName)); Validate(request.LastName, nameof(request.LastName));
        return store.AddLeadAsync(new Lead { OrganizationId = user.OrganizationId, OwnerId = user.UserId, FirstName = request.FirstName.Trim(), LastName = request.LastName.Trim(), Email = Clean(request.Email), Phone = Clean(request.Phone), Company = Clean(request.Company) }, ct);
    }

    public async Task<bool> UpdateLeadAsync(UserContext user, string id, UpdateLeadRequest request, CancellationToken ct)
    {
        var lead = await store.GetLeadAsync(user.OrganizationId, id, ct); if (lead is null) return false;
        Validate(request.FirstName, nameof(request.FirstName)); Validate(request.LastName, nameof(request.LastName));
        lead.FirstName = request.FirstName.Trim(); lead.LastName = request.LastName.Trim(); lead.Email = Clean(request.Email); lead.Phone = Clean(request.Phone); lead.Company = Clean(request.Company); lead.Status = request.Status; lead.UpdatedAt = DateTimeOffset.UtcNow;
        return await store.UpdateLeadAsync(lead, ct);
    }

    public Task<Deal> CreateDealAsync(UserContext user, CreateDealRequest request, CancellationToken ct)
    {
        Validate(request.Name, nameof(request.Name)); if (request.Value < 0) throw new ArgumentException("Deal value cannot be negative.", nameof(request.Value));
        return store.AddDealAsync(new Deal { OrganizationId = user.OrganizationId, OwnerId = user.UserId, Name = request.Name.Trim(), Value = request.Value, Currency = request.Currency.Trim().ToUpperInvariant(), Stage = request.Stage.Trim(), ExpectedCloseDate = request.ExpectedCloseDate }, ct);
    }

    public Task<SalesTask> CreateTaskAsync(UserContext user, CreateTaskRequest request, CancellationToken ct)
    {
        Validate(request.Title, nameof(request.Title));
        return store.AddTaskAsync(new SalesTask { OrganizationId = user.OrganizationId, AssigneeId = user.UserId, Title = request.Title.Trim(), DueAt = request.DueAt, Priority = request.Priority }, ct);
    }

    private static int NormalizePage(int value) => Math.Max(1, value);
    private static int NormalizeSize(int value) => Math.Clamp(value, 1, 100);
    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static void Validate(string value, string name) { if (string.IsNullOrWhiteSpace(value) || value.Length > 150) throw new ArgumentException("A value between 1 and 150 characters is required.", name); }
}
