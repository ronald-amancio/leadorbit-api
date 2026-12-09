namespace LeadOrbit.Domain;

public enum LeadStatus { New, Contacted, Qualified, Converted, Lost }
public enum DealStatus { Open, Won, Lost }
public enum TaskPriority { Low, Normal, High, Urgent }

public abstract class OrganizationEntity
{
    public string Id { get; init; } = Guid.NewGuid().ToString();
    public required Guid OrganizationId { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Lead : OrganizationEntity
{
    public required string FirstName { get; set; }
    public required string LastName { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Company { get; set; }
    public LeadStatus Status { get; set; } = LeadStatus.New;
    public Guid OwnerId { get; set; }
}

public sealed class Contact : OrganizationEntity
{
    public required string FirstName { get; set; }
    public required string LastName { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public Guid? CompanyId { get; set; }
}

public sealed class Company : OrganizationEntity
{
    public required string Name { get; set; }
    public string? Website { get; set; }
    public string? Industry { get; set; }
}

public sealed class Deal : OrganizationEntity
{
    public required string Name { get; set; }
    public decimal Value { get; set; }
    public string Currency { get; set; } = "PHP";
    public required string Stage { get; set; }
    public DealStatus Status { get; set; } = DealStatus.Open;
    public DateOnly? ExpectedCloseDate { get; set; }
    public Guid OwnerId { get; set; }
}

public sealed class SalesTask : OrganizationEntity
{
    public required string Title { get; set; }
    public DateTimeOffset? DueAt { get; set; }
    public TaskPriority Priority { get; set; } = TaskPriority.Normal;
    public bool IsCompleted { get; set; }
    public Guid AssigneeId { get; set; }
}

public sealed class Activity : OrganizationEntity
{
    public required string Type { get; set; }
    public required string Subject { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid ActorId { get; set; }
}
