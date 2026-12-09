using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LeadOrbit.Application;
using LeadOrbit.Domain;
using MySqlConnector;

namespace LeadOrbit.Infrastructure;

public sealed class MySqlConnectionFactory(string connectionString, bool initializeDevelopmentTenant)
{
    public bool InitializeDevelopmentTenant { get; } = initializeDevelopmentTenant;
    public MySqlConnection Create() => new(connectionString);
}

public sealed class UnavailableMobileSyncStore : IMobileSyncStore
{
    public bool IsAvailable => false;
    public Task InitializeAsync(CancellationToken ct) => Task.CompletedTask;
    public Task<SyncPushResponse> PushAsync(UserContext user, SyncPushRequest request, CancellationToken ct) => throw new InvalidOperationException("MySQL synchronization is not configured.");
    public Task<SyncPullResponse> PullAsync(UserContext user, long after, int limit, CancellationToken ct) => throw new InvalidOperationException("MySQL synchronization is not configured.");
    public Task<IReadOnlyList<SyncedQuotation>> GetQuotationsAsync(UserContext user, CancellationToken ct) => throw new InvalidOperationException("MySQL synchronization is not configured.");
}

public sealed class UnavailableAuditTrail : IAuditTrail
{
    public Task RecordAsync(UserContext? user, string action, string? entityType, string? entityId, string? details, CancellationToken ct) => Task.CompletedTask;
}

public sealed class MySqlAuditTrail(MySqlConnectionFactory connections) : IAuditTrail
{
    public async Task RecordAsync(UserContext? user, string action, string? entityType, string? entityId, string? details, CancellationToken ct)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(ct);
        await using var command = new MySqlCommand("INSERT INTO audit_events (organization_id,user_id,action,entity_type,entity_id,details,occurred_at) VALUES (@org,@user,@action,@type,@entity,@details,UTC_TIMESTAMP(6))", connection);
        command.Parameters.AddWithValue("@org", (object?)user?.OrganizationId.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("@user", (object?)user?.UserId.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("@action", action);
        command.Parameters.AddWithValue("@type", (object?)entityType ?? DBNull.Value);
        command.Parameters.AddWithValue("@entity", (object?)entityId ?? DBNull.Value);
        command.Parameters.AddWithValue("@details", (object?)details ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(ct);
    }
}

public sealed class MySqlLeadOrbitStore(MySqlConnectionFactory connections) : ILeadOrbitStore
{
    private readonly InMemoryLeadOrbitStore _temporaryModules = new();

    public async Task<PagedResponse<Lead>> GetLeadsAsync(Guid organizationId, string? search, LeadStatus? status, int page, int pageSize, CancellationToken ct)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(ct);
        var filters = "organization_id = @org AND deleted_at IS NULL";
        if (!string.IsNullOrWhiteSpace(search)) filters += " AND (first_name LIKE @search OR last_name LIKE @search OR email LIKE @search OR company LIKE @search)";
        if (status is not null) filters += " AND status = @status";

        await using var count = new MySqlCommand($"SELECT COUNT(*) FROM leads WHERE {filters}", connection);
        AddLeadFilters(count, organizationId, search, status);
        var total = Convert.ToInt32(await count.ExecuteScalarAsync(ct));

        await using var command = new MySqlCommand($"""
            SELECT id, organization_id, first_name, last_name, email, phone, company, status, created_at, updated_at
            FROM leads WHERE {filters}
            ORDER BY updated_at DESC LIMIT @take OFFSET @skip
            """, connection);
        AddLeadFilters(command, organizationId, search, status);
        command.Parameters.AddWithValue("@take", pageSize);
        command.Parameters.AddWithValue("@skip", (page - 1) * pageSize);
        var values = new List<Lead>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) values.Add(ReadLead(reader));
        return new(values, page, pageSize, total);
    }

    public async Task<Lead?> GetLeadAsync(Guid organizationId, string id, CancellationToken ct)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(ct);
        await using var command = new MySqlCommand("SELECT id, organization_id, first_name, last_name, email, phone, company, status, created_at, updated_at FROM leads WHERE organization_id=@org AND id=@id AND deleted_at IS NULL", connection);
        command.Parameters.AddWithValue("@org", organizationId.ToString());
        command.Parameters.AddWithValue("@id", id);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadLead(reader) : null;
    }

    public async Task<Lead> AddLeadAsync(Lead lead, CancellationToken ct)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await UpsertLeadAsync(connection, transaction, lead, lead.Id, 1, ct);
        await AddChangeAsync(connection, transaction, lead.OrganizationId, "lead", lead.Id, lead.Id, 1, ct);
        await transaction.CommitAsync(ct);
        return lead;
    }

    public async Task<bool> UpdateLeadAsync(Lead lead, CancellationToken ct)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var version = await CurrentVersionAsync(connection, transaction, "leads", lead.OrganizationId, lead.Id, ct) + 1;
        await UpsertLeadAsync(connection, transaction, lead, lead.Id, version, ct);
        await AddChangeAsync(connection, transaction, lead.OrganizationId, "lead", lead.Id, lead.Id, version, ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    public Task<PagedResponse<Deal>> GetDealsAsync(Guid organizationId, int page, int pageSize, CancellationToken ct) => _temporaryModules.GetDealsAsync(organizationId, page, pageSize, ct);
    public Task<Deal> AddDealAsync(Deal deal, CancellationToken ct) => _temporaryModules.AddDealAsync(deal, ct);
    public Task<PagedResponse<SalesTask>> GetTasksAsync(Guid organizationId, bool? completed, int page, int pageSize, CancellationToken ct) => _temporaryModules.GetTasksAsync(organizationId, completed, page, pageSize, ct);
    public Task<SalesTask> AddTaskAsync(SalesTask task, CancellationToken ct) => _temporaryModules.AddTaskAsync(task, ct);

    public async Task<DashboardResponse> GetDashboardAsync(Guid organizationId, CancellationToken ct)
    {
        var leads = await GetLeadsAsync(organizationId, null, null, 1, 1, ct);
        var temporary = await _temporaryModules.GetDashboardAsync(organizationId, ct);
        return temporary with { TotalLeads = leads.TotalCount };
    }

    internal static async Task UpsertLeadAsync(MySqlConnection connection, MySqlTransaction transaction, Lead lead, string clientId, long version, CancellationToken ct)
    {
        await using var command = new MySqlCommand("""
            INSERT INTO leads (id, client_record_id, organization_id, customer_user_id, first_name, last_name, email, phone, company, status, source, version, created_at, updated_at)
            VALUES (@id,@client,@org,NULL,@first,@last,@email,@phone,@company,@status,@source,@version,@created,@updated)
            ON DUPLICATE KEY UPDATE client_record_id=VALUES(client_record_id), first_name=VALUES(first_name), last_name=VALUES(last_name), email=VALUES(email), phone=VALUES(phone), company=VALUES(company), status=VALUES(status), source=VALUES(source), version=GREATEST(version,VALUES(version)), updated_at=VALUES(updated_at), deleted_at=NULL
            """, connection, transaction);
        command.Parameters.AddWithValue("@id", lead.Id);
        command.Parameters.AddWithValue("@client", clientId);
        command.Parameters.AddWithValue("@org", lead.OrganizationId.ToString());
        command.Parameters.AddWithValue("@first", lead.FirstName);
        command.Parameters.AddWithValue("@last", lead.LastName);
        command.Parameters.AddWithValue("@email", (object?)lead.Email ?? DBNull.Value);
        command.Parameters.AddWithValue("@phone", (object?)lead.Phone ?? DBNull.Value);
        command.Parameters.AddWithValue("@company", (object?)lead.Company ?? DBNull.Value);
        command.Parameters.AddWithValue("@status", (int)lead.Status);
        command.Parameters.AddWithValue("@source", "Mobile");
        command.Parameters.AddWithValue("@version", version);
        command.Parameters.AddWithValue("@created", lead.CreatedAt.UtcDateTime);
        command.Parameters.AddWithValue("@updated", lead.UpdatedAt.UtcDateTime);
        await command.ExecuteNonQueryAsync(ct);
    }

    internal static async Task<long> CurrentVersionAsync(MySqlConnection connection, MySqlTransaction transaction, string table, Guid organizationId, string id, CancellationToken ct)
    {
        await using var command = new MySqlCommand($"SELECT version FROM {table} WHERE organization_id=@org AND id=@id FOR UPDATE", connection, transaction);
        command.Parameters.AddWithValue("@org", organizationId.ToString());
        command.Parameters.AddWithValue("@id", id);
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct) ?? 0L);
    }

    internal static async Task AddChangeAsync(MySqlConnection connection, MySqlTransaction transaction, Guid organizationId, string entityType, string serverId, string clientId, long version, CancellationToken ct)
    {
        await using var command = new MySqlCommand("INSERT INTO sync_change_log (organization_id,entity_type,entity_id,operation,entity_version,changed_at) VALUES (@org,@type,@id,'upsert',@version,UTC_TIMESTAMP(6))", connection, transaction);
        command.Parameters.AddWithValue("@org", organizationId.ToString());
        command.Parameters.AddWithValue("@type", entityType);
        command.Parameters.AddWithValue("@id", serverId);
        command.Parameters.AddWithValue("@version", version);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static void AddLeadFilters(MySqlCommand command, Guid organizationId, string? search, LeadStatus? status)
    {
        command.Parameters.AddWithValue("@org", organizationId.ToString());
        if (!string.IsNullOrWhiteSpace(search)) command.Parameters.AddWithValue("@search", $"%{search.Trim()}%");
        if (status is not null) command.Parameters.AddWithValue("@status", (int)status.Value);
    }

    private static Lead ReadLead(MySqlDataReader reader) => new()
    {
        Id = reader.GetString("id"),
        OrganizationId = Guid.Parse(reader.GetString("organization_id")),
        OwnerId = Guid.Empty,
        FirstName = reader.GetString("first_name"),
        LastName = reader.GetString("last_name"),
        Email = reader.IsDBNull(reader.GetOrdinal("email")) ? null : reader.GetString("email"),
        Phone = reader.IsDBNull(reader.GetOrdinal("phone")) ? null : reader.GetString("phone"),
        Company = reader.IsDBNull(reader.GetOrdinal("company")) ? null : reader.GetString("company"),
        Status = (LeadStatus)reader.GetInt32("status"),
        CreatedAt = new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime("created_at"), DateTimeKind.Utc)),
        UpdatedAt = new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime("updated_at"), DateTimeKind.Utc))
    };
}

public sealed class MySqlMobileSyncStore(MySqlConnectionFactory connections) : IMobileSyncStore
{
    private static readonly Guid DemoOrganizationId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid DemoUserId = Guid.Parse("20000000-0000-0000-0000-000000000001");
    public bool IsAvailable => true;

    public async Task InitializeAsync(CancellationToken ct)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(ct);
        await using (var audit = new MySqlCommand("""
            CREATE TABLE IF NOT EXISTS audit_events (
              id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT PRIMARY KEY,
              organization_id CHAR(36) NULL,
              user_id CHAR(36) NULL,
              action VARCHAR(120) NOT NULL,
              entity_type VARCHAR(80) NULL,
              entity_id VARCHAR(64) NULL,
              details JSON NULL,
              occurred_at DATETIME(6) NOT NULL,
              INDEX ix_audit_org_time (organization_id, occurred_at),
              INDEX ix_audit_user_time (user_id, occurred_at)
            ) ENGINE=InnoDB
            """, connection)) await audit.ExecuteNonQueryAsync(ct);
        await EnsureColumnAsync(connection, "leads", "client_record_id", "VARCHAR(64) NULL", ct);
        await EnsureColumnAsync(connection, "solar_quotations", "client_record_id", "VARCHAR(64) NULL", ct);
        await EnsureColumnAsync(connection, "customer_profiles", "client_record_id", "VARCHAR(64) NULL", ct);
        await EnsureColumnAsync(connection, "customer_profiles", "version", "BIGINT UNSIGNED NOT NULL DEFAULT 1", ct);
        await EnsureColumnAsync(connection, "customer_profiles", "deleted_at", "DATETIME(6) NULL", ct);
        await EnsureIndexAsync(connection, "leads", "uq_leads_org_client", "UNIQUE (organization_id, client_record_id)", ct);
        await EnsureIndexAsync(connection, "solar_quotations", "uq_quotes_org_client", "UNIQUE (organization_id, client_record_id)", ct);
        await EnsureIndexAsync(connection, "customer_profiles", "uq_profiles_org_client", "UNIQUE (organization_id, client_record_id)", ct);
        await using (var nullableLead = new MySqlCommand("ALTER TABLE solar_quotations MODIFY lead_id CHAR(36) NULL", connection)) await nullableLead.ExecuteNonQueryAsync(ct);

        if (!connections.InitializeDevelopmentTenant) return;
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var org = new MySqlCommand("INSERT IGNORE INTO organizations (id,name) VALUES (@id,'Lead Orbit Development')", connection, transaction))
        { org.Parameters.AddWithValue("@id", DemoOrganizationId.ToString()); await org.ExecuteNonQueryAsync(ct); }
        await using (var user = new MySqlCommand("""
            INSERT IGNORE INTO users (id,organization_id,email,normalized_email,full_name,password_hash,password_salt,role,email_verified_at,security_stamp,created_at,updated_at)
            VALUES (@id,@org,'demo@leadorbit.local','DEMO@LEADORBIT.LOCAL','Demo Sales Manager',X'00',X'00','SalesManager',UTC_TIMESTAMP(6),@stamp,UTC_TIMESTAMP(6),UTC_TIMESTAMP(6))
            """, connection, transaction))
        { user.Parameters.AddWithValue("@id", DemoUserId.ToString()); user.Parameters.AddWithValue("@org", DemoOrganizationId.ToString()); user.Parameters.AddWithValue("@stamp", new string('0', 64)); await user.ExecuteNonQueryAsync(ct); }
        await transaction.CommitAsync(ct);
    }

    public async Task<SyncPushResponse> PushAsync(UserContext user, SyncPushRequest request, CancellationToken ct)
    {
        if (request.Changes.Count > 100) throw new ArgumentException("A maximum of 100 synchronization changes is allowed.");
        await using var connection = connections.Create();
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await EnsureIdentityAsync(connection, transaction, user, ct);
        var accepted = new List<SyncAccepted>();
        foreach (var change in request.Changes.OrderBy(x => x.EntityType == "lead" ? 0 : 1))
        {
            var operation = change.Operation.ToLowerInvariant();
            if (operation is not ("upsert" or "delete"))
                throw new ArgumentException($"Unsupported synchronization operation '{change.Operation}'.");
            var entityType = change.EntityType.ToLowerInvariant();
            var version = operation == "delete"
                ? await DeleteAsync(connection, transaction, user, entityType, change.EntityId, ct)
                : entityType switch
            {
                "lead" => await UpsertMobileLeadAsync(connection, transaction, user, change, ct),
                "quotation" => await UpsertQuotationAsync(connection, transaction, user, change, ct),
                "profile" => await UpsertProfileAsync(connection, transaction, user, change, ct),
                _ => throw new ArgumentException($"Unsupported entity type '{change.EntityType}'.")
            };
            accepted.Add(new(entityType, change.EntityId, version));
        }
        await transaction.CommitAsync(ct);
        return new(accepted, await GetCursorAsync(connection, user.OrganizationId, ct));
    }

    private static async Task<long> DeleteAsync(
        MySqlConnection connection,
        MySqlTransaction transaction,
        UserContext user,
        string entityType,
        string clientId,
        CancellationToken ct)
    {
        var table = entityType switch
        {
            "lead" => "leads",
            "quotation" => "solar_quotations",
            "profile" => "customer_profiles",
            _ => throw new ArgumentException($"Unsupported entity type '{entityType}'.")
        };
        var existing = await GetExistingAsync(connection, transaction, table, user.OrganizationId, clientId, ct);
        if (existing.ServerId is null) return existing.Version;
        var version = existing.Version + 1;
        await using var command = new MySqlCommand(
            $"UPDATE {table} SET deleted_at=UTC_TIMESTAMP(6),updated_at=UTC_TIMESTAMP(6),version=@version WHERE organization_id=@org AND id=@id",
            connection,
            transaction);
        command.Parameters.AddWithValue("@version", version);
        command.Parameters.AddWithValue("@org", user.OrganizationId.ToString());
        command.Parameters.AddWithValue("@id", existing.ServerId);
        await command.ExecuteNonQueryAsync(ct);
        await AddDeleteChangeAsync(connection, transaction, user.OrganizationId, entityType, existing.ServerId, version, ct);
        return version;
    }

    private static async Task AddDeleteChangeAsync(
        MySqlConnection connection,
        MySqlTransaction transaction,
        Guid organizationId,
        string entityType,
        string serverId,
        long version,
        CancellationToken ct)
    {
        await using var command = new MySqlCommand(
            "INSERT INTO sync_change_log (organization_id,entity_type,entity_id,operation,entity_version,changed_at) VALUES (@org,@type,@id,'delete',@version,UTC_TIMESTAMP(6))",
            connection,
            transaction);
        command.Parameters.AddWithValue("@org", organizationId.ToString());
        command.Parameters.AddWithValue("@type", entityType);
        command.Parameters.AddWithValue("@id", serverId);
        command.Parameters.AddWithValue("@version", version);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task EnsureIdentityAsync(
        MySqlConnection connection,
        MySqlTransaction transaction,
        UserContext user,
        CancellationToken ct)
    {
        await using (var organization = new MySqlCommand(
            "INSERT IGNORE INTO organizations (id,name) VALUES (@id,@name)",
            connection,
            transaction))
        {
            organization.Parameters.AddWithValue("@id", user.OrganizationId.ToString());
            organization.Parameters.AddWithValue("@name", $"Lead Orbit {user.OrganizationId:N}");
            await organization.ExecuteNonQueryAsync(ct);
        }

        var role = user.Role is "Customer" or "SalesRepresentative" or "SalesManager" or "Administrator"
            ? user.Role
            : "Customer";
        var email = $"{user.UserId:N}@account.leadorbit.local";
        await using var account = new MySqlCommand("""
            INSERT IGNORE INTO users
              (id,organization_id,email,normalized_email,full_name,password_hash,password_salt,role,email_verified_at,security_stamp,created_at,updated_at)
            VALUES
              (@id,@org,@email,@normalized,@name,X'00',X'00',@role,UTC_TIMESTAMP(6),@stamp,UTC_TIMESTAMP(6),UTC_TIMESTAMP(6))
            """, connection, transaction);
        account.Parameters.AddWithValue("@id", user.UserId.ToString());
        account.Parameters.AddWithValue("@org", user.OrganizationId.ToString());
        account.Parameters.AddWithValue("@email", email);
        account.Parameters.AddWithValue("@normalized", email.ToUpperInvariant());
        account.Parameters.AddWithValue("@name", user.Name);
        account.Parameters.AddWithValue("@role", role);
        account.Parameters.AddWithValue("@stamp", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(user.UserId.ToString()))));
        await account.ExecuteNonQueryAsync(ct);
    }

    public async Task<SyncPullResponse> PullAsync(UserContext user, long after, int limit, CancellationToken ct)
    {
        limit = Math.Clamp(limit, 1, 500);
        await using var connection = connections.Create();
        await connection.OpenAsync(ct);
        await using var command = new MySqlCommand("SELECT sequence_id,entity_type,entity_id,operation,entity_version,changed_at FROM sync_change_log WHERE organization_id=@org AND sequence_id>@after ORDER BY sequence_id LIMIT @limit", connection);
        command.Parameters.AddWithValue("@org", user.OrganizationId.ToString());
        command.Parameters.AddWithValue("@after", after);
        command.Parameters.AddWithValue("@limit", limit);
        var rows = new List<(long Sequence, string Type, string Id, string Operation, long Version, DateTime ChangedAt)>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct)) rows.Add((reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetInt64(4), reader.GetDateTime(5)));

        var changes = new List<SyncChange>();
        foreach (var row in rows)
        {
            if (row.Operation == "delete")
            {
                var clientId = await ResolveClientIdAsync(connection, user.OrganizationId, row.Type, row.Id, ct);
                changes.Add(new(row.Sequence, row.Type, clientId, row.Operation, row.Version, new DateTimeOffset(DateTime.SpecifyKind(row.ChangedAt, DateTimeKind.Utc)), null));
                continue;
            }
            var resolved = row.Type switch
            {
                "lead" => await ReadLeadChangeAsync(connection, user.OrganizationId, row.Id, ct),
                "quotation" => await ReadQuotationChangeAsync(connection, user.OrganizationId, row.Id, ct),
                "profile" => await ReadProfileChangeAsync(connection, user.OrganizationId, row.Id, ct),
                _ => (row.Id, (JsonElement?)null)
            };
            changes.Add(new(row.Sequence, row.Type, resolved.Item1, row.Operation, row.Version, new DateTimeOffset(DateTime.SpecifyKind(row.ChangedAt, DateTimeKind.Utc)), resolved.Item2));
        }
        var cursor = changes.Count == 0 ? after : changes[^1].Sequence;
        return new(cursor, changes);
    }

    private static async Task<string> ResolveClientIdAsync(
        MySqlConnection connection,
        Guid organizationId,
        string entityType,
        string serverId,
        CancellationToken ct)
    {
        var table = entityType switch
        {
            "quotation" => "solar_quotations",
            "profile" => "customer_profiles",
            _ => "leads"
        };
        await using var command = new MySqlCommand(
            $"SELECT client_record_id FROM {table} WHERE organization_id=@org AND id=@id",
            connection);
        command.Parameters.AddWithValue("@org", organizationId.ToString());
        command.Parameters.AddWithValue("@id", serverId);
        return Convert.ToString(await command.ExecuteScalarAsync(ct)) ?? serverId;
    }

    public async Task<IReadOnlyList<SyncedQuotation>> GetQuotationsAsync(UserContext user, CancellationToken ct)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(ct);
        await using var command = new MySqlCommand("SELECT client_record_id,lead_id,title,monthly_kwh,market,system_type,solar_array_kw,panel_count,inverter_kw,battery_kwh,estimated_low,estimated_high,currency,monthly_savings,diy,created_at,updated_at FROM solar_quotations WHERE organization_id=@org AND deleted_at IS NULL ORDER BY updated_at DESC", connection);
        command.Parameters.AddWithValue("@org", user.OrganizationId.ToString());
        var values = new List<SyncedQuotation>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) values.Add(new(
            reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2), reader.GetDecimal(3), reader.GetString(4), reader.GetString(5), reader.GetDecimal(6), reader.GetInt32(7), reader.GetDecimal(8), reader.GetDecimal(9), reader.GetDecimal(10), reader.GetDecimal(11), reader.GetString(12), reader.GetDecimal(13), reader.GetBoolean(14), Utc(reader.GetDateTime(15)), Utc(reader.GetDateTime(16))));
        return values;
    }

    private static async Task<long> UpsertMobileLeadAsync(MySqlConnection connection, MySqlTransaction transaction, UserContext user, SyncMutation change, CancellationToken ct)
    {
        var payload = change.Payload;
        var existing = await GetExistingLeadAsync(connection, transaction, user.OrganizationId, change.EntityId, Optional(payload, "email"), Optional(payload, "phone"), ct);
        if (existing.UpdatedAt >= change.UpdatedAt.UtcDateTime) return existing.Version;
        var id = existing.ServerId ?? DeterministicId(user.OrganizationId, "lead", change.EntityId);
        var lead = new Lead
        {
            Id = id,
            OrganizationId = user.OrganizationId,
            OwnerId = user.UserId,
            FirstName = Required(payload, "firstName", "first_name"),
            LastName = Required(payload, "lastName", "last_name"),
            Email = Optional(payload, "email"),
            Phone = Optional(payload, "phone"),
            Company = Optional(payload, "company"),
            Status = (LeadStatus)Number(payload, "status"),
            CreatedAt = Date(payload, "createdAt", "created_at") ?? change.UpdatedAt,
            UpdatedAt = change.UpdatedAt
        };
        var version = existing.Version + 1;
        await MySqlLeadOrbitStore.UpsertLeadAsync(connection, transaction, lead, change.EntityId, version, ct);
        await MySqlLeadOrbitStore.AddChangeAsync(connection, transaction, user.OrganizationId, "lead", id, change.EntityId, version, ct);
        return version;
    }

    private static async Task<(string? ServerId, long Version, DateTime UpdatedAt)> GetExistingLeadAsync(MySqlConnection connection, MySqlTransaction transaction, Guid organizationId, string clientId, string? email, string? phone, CancellationToken ct)
    {
        await using var command = new MySqlCommand("""
            SELECT id,version,updated_at FROM leads
            WHERE organization_id=@org AND deleted_at IS NULL
              AND (client_record_id=@client
                OR (@email IS NOT NULL AND LOWER(TRIM(email))=LOWER(TRIM(@email)))
                OR (@phone IS NOT NULL AND REPLACE(REPLACE(REPLACE(REPLACE(phone,' ',''),'-',''),'(',''),')','')=REPLACE(REPLACE(REPLACE(REPLACE(@phone,' ',''),'-',''),'(',''),')','')))
            ORDER BY CASE WHEN client_record_id=@client THEN 0 WHEN @email IS NOT NULL AND LOWER(TRIM(email))=LOWER(TRIM(@email)) THEN 1 ELSE 2 END, created_at
            LIMIT 1 FOR UPDATE
            """, connection, transaction);
        command.Parameters.AddWithValue("@org", organizationId.ToString());
        command.Parameters.AddWithValue("@client", clientId);
        command.Parameters.AddWithValue("@email", string.IsNullOrWhiteSpace(email) ? DBNull.Value : email.Trim());
        command.Parameters.AddWithValue("@phone", string.IsNullOrWhiteSpace(phone) ? DBNull.Value : phone.Trim());
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? (reader.GetString(0), reader.GetInt64(1), reader.GetDateTime(2)) : (null, 0, DateTime.MinValue);
    }

    private static async Task<long> UpsertQuotationAsync(MySqlConnection connection, MySqlTransaction transaction, UserContext user, SyncMutation change, CancellationToken ct)
    {
        var existing = await GetExistingAsync(connection, transaction, "solar_quotations", user.OrganizationId, change.EntityId, ct);
        if (existing.UpdatedAt >= change.UpdatedAt.UtcDateTime) return existing.Version;
        var payload = change.Payload;
        var id = existing.ServerId ?? DeterministicId(user.OrganizationId, "quotation", change.EntityId);
        var clientLead = Optional(payload, "leadId", "lead_id");
        var serverLead = string.IsNullOrWhiteSpace(clientLead) ? null : DeterministicId(user.OrganizationId, "lead", clientLead);
        if (serverLead is not null && !await LeadExistsAsync(connection, transaction, user.OrganizationId, serverLead, ct)) serverLead = null;
        var version = existing.Version + 1;
        await using var command = new MySqlCommand("""
            INSERT INTO solar_quotations (id,client_record_id,organization_id,lead_id,created_by_user_id,title,monthly_kwh,market,system_type,solar_array_kw,panel_count,inverter_kw,battery_kwh,estimated_low,estimated_high,currency,monthly_savings,diy,version,created_at,updated_at)
            VALUES (@id,@client,@org,@lead,@user,@title,@kwh,@market,@system,@array,@panels,@inverter,@battery,@low,@high,@currency,@savings,@diy,@version,@created,@updated)
            ON DUPLICATE KEY UPDATE lead_id=VALUES(lead_id),title=VALUES(title),monthly_kwh=VALUES(monthly_kwh),market=VALUES(market),system_type=VALUES(system_type),solar_array_kw=VALUES(solar_array_kw),panel_count=VALUES(panel_count),inverter_kw=VALUES(inverter_kw),battery_kwh=VALUES(battery_kwh),estimated_low=VALUES(estimated_low),estimated_high=VALUES(estimated_high),currency=VALUES(currency),monthly_savings=VALUES(monthly_savings),diy=VALUES(diy),version=VALUES(version),updated_at=VALUES(updated_at),deleted_at=NULL
            """, connection, transaction);
        command.Parameters.AddWithValue("@id", id); command.Parameters.AddWithValue("@client", change.EntityId); command.Parameters.AddWithValue("@org", user.OrganizationId.ToString()); command.Parameters.AddWithValue("@lead", (object?)serverLead ?? DBNull.Value); command.Parameters.AddWithValue("@user", user.UserId.ToString());
        command.Parameters.AddWithValue("@title", Required(payload, "title")); command.Parameters.AddWithValue("@kwh", Decimal(payload, "monthlyKwh", "monthly_kwh")); command.Parameters.AddWithValue("@market", Required(payload, "market")); command.Parameters.AddWithValue("@system", Required(payload, "systemType", "system_type")); command.Parameters.AddWithValue("@array", Decimal(payload, "solarArrayKw", "solar_array_kw")); command.Parameters.AddWithValue("@panels", Number(payload, "panelCount", "panel_count")); command.Parameters.AddWithValue("@inverter", Decimal(payload, "inverterKw", "inverter_kw")); command.Parameters.AddWithValue("@battery", Decimal(payload, "batteryKwh", "battery_kwh")); command.Parameters.AddWithValue("@low", Decimal(payload, "estimatedLow", "estimated_low")); command.Parameters.AddWithValue("@high", Decimal(payload, "estimatedHigh", "estimated_high")); command.Parameters.AddWithValue("@currency", Required(payload, "currency")); command.Parameters.AddWithValue("@savings", Decimal(payload, "monthlySavings", "monthly_savings")); command.Parameters.AddWithValue("@diy", Boolean(payload, "diy")); command.Parameters.AddWithValue("@version", version); command.Parameters.AddWithValue("@created", (Date(payload, "createdAt", "created_at") ?? change.UpdatedAt).UtcDateTime); command.Parameters.AddWithValue("@updated", change.UpdatedAt.UtcDateTime);
        await command.ExecuteNonQueryAsync(ct);
        await MySqlLeadOrbitStore.AddChangeAsync(connection, transaction, user.OrganizationId, "quotation", id, change.EntityId, version, ct);
        return version;
    }

    private static async Task<long> UpsertProfileAsync(MySqlConnection connection, MySqlTransaction transaction, UserContext user, SyncMutation change, CancellationToken ct)
    {
        var existing = await GetExistingAsync(connection, transaction, "customer_profiles", user.OrganizationId, change.EntityId, ct);
        if (existing.UpdatedAt >= change.UpdatedAt.UtcDateTime) return existing.Version;
        var payload = change.Payload;
        var id = existing.ServerId ?? DeterministicId(user.OrganizationId, "profile", user.UserId.ToString());
        var version = existing.Version + 1;
        await using (var updateUser = new MySqlCommand(
            "UPDATE users SET full_name=@name,updated_at=@updated WHERE id=@user AND organization_id=@org",
            connection,
            transaction))
        {
            updateUser.Parameters.AddWithValue("@name", Required(payload, "fullName", "full_name"));
            updateUser.Parameters.AddWithValue("@updated", change.UpdatedAt.UtcDateTime);
            updateUser.Parameters.AddWithValue("@user", user.UserId.ToString());
            updateUser.Parameters.AddWithValue("@org", user.OrganizationId.ToString());
            await updateUser.ExecuteNonQueryAsync(ct);
        }
        await using var command = new MySqlCommand("""
            INSERT INTO customer_profiles
              (id,client_record_id,user_id,organization_id,phone,service_address,company,profile_image_key,qr_payload_encrypted,version,created_at,updated_at)
            VALUES
              (@id,@client,@user,@org,@phone,@address,@company,NULL,NULL,@version,@created,@updated)
            ON DUPLICATE KEY UPDATE client_record_id=VALUES(client_record_id),phone=VALUES(phone),service_address=VALUES(service_address),company=VALUES(company),version=VALUES(version),updated_at=VALUES(updated_at),deleted_at=NULL
            """, connection, transaction);
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@client", change.EntityId);
        command.Parameters.AddWithValue("@user", user.UserId.ToString());
        command.Parameters.AddWithValue("@org", user.OrganizationId.ToString());
        command.Parameters.AddWithValue("@phone", (object?)Optional(payload, "phone") ?? DBNull.Value);
        command.Parameters.AddWithValue("@address", (object?)Optional(payload, "address") ?? DBNull.Value);
        command.Parameters.AddWithValue("@company", (object?)Optional(payload, "company") ?? DBNull.Value);
        command.Parameters.AddWithValue("@version", version);
        command.Parameters.AddWithValue("@created", change.UpdatedAt.UtcDateTime);
        command.Parameters.AddWithValue("@updated", change.UpdatedAt.UtcDateTime);
        await command.ExecuteNonQueryAsync(ct);
        await MySqlLeadOrbitStore.AddChangeAsync(connection, transaction, user.OrganizationId, "profile", id, change.EntityId, version, ct);
        return version;
    }

    private static async Task<(string? ServerId, long Version, DateTime UpdatedAt)> GetExistingAsync(MySqlConnection connection, MySqlTransaction transaction, string table, Guid organizationId, string clientId, CancellationToken ct)
    {
        await using var command = new MySqlCommand($"SELECT id,version,updated_at FROM {table} WHERE organization_id=@org AND client_record_id=@client FOR UPDATE", connection, transaction);
        command.Parameters.AddWithValue("@org", organizationId.ToString()); command.Parameters.AddWithValue("@client", clientId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? (reader.GetString(0), reader.GetInt64(1), reader.GetDateTime(2)) : (null, 0, DateTime.MinValue);
    }

    private static async Task<bool> LeadExistsAsync(MySqlConnection connection, MySqlTransaction transaction, Guid organizationId, string id, CancellationToken ct)
    { await using var command = new MySqlCommand("SELECT 1 FROM leads WHERE organization_id=@org AND id=@id", connection, transaction); command.Parameters.AddWithValue("@org", organizationId.ToString()); command.Parameters.AddWithValue("@id", id); return await command.ExecuteScalarAsync(ct) is not null; }

    private static async Task<(string, JsonElement?)> ReadLeadChangeAsync(MySqlConnection connection, Guid organizationId, string id, CancellationToken ct)
    {
        await using var command = new MySqlCommand("SELECT client_record_id,first_name,last_name,email,phone,company,status,source,created_at,updated_at FROM leads WHERE organization_id=@org AND id=@id", connection);
        command.Parameters.AddWithValue("@org", organizationId.ToString()); command.Parameters.AddWithValue("@id", id);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return (id, null);
        var client = reader.IsDBNull(0) ? id : reader.GetString(0);
        var payload = JsonSerializer.SerializeToElement(new { id = client, firstName = reader.GetString(1), lastName = reader.GetString(2), email = reader.IsDBNull(3) ? null : reader.GetString(3), phone = reader.IsDBNull(4) ? null : reader.GetString(4), company = reader.IsDBNull(5) ? null : reader.GetString(5), status = reader.GetInt32(6), source = reader.GetString(7), createdAt = Utc(reader.GetDateTime(8)), updatedAt = Utc(reader.GetDateTime(9)) });
        return (client, payload);
    }

    private static async Task<(string, JsonElement?)> ReadQuotationChangeAsync(MySqlConnection connection, Guid organizationId, string id, CancellationToken ct)
    {
        await using var command = new MySqlCommand("""
            SELECT q.client_record_id,l.client_record_id,q.title,q.monthly_kwh,q.market,q.system_type,q.solar_array_kw,q.panel_count,q.inverter_kw,q.battery_kwh,q.estimated_low,q.estimated_high,q.currency,q.monthly_savings,q.diy,q.created_at,q.updated_at
            FROM solar_quotations q LEFT JOIN leads l ON l.id=q.lead_id WHERE q.organization_id=@org AND q.id=@id
            """, connection);
        command.Parameters.AddWithValue("@org", organizationId.ToString()); command.Parameters.AddWithValue("@id", id);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return (id, null);
        var client = reader.IsDBNull(0) ? id : reader.GetString(0);
        var payload = JsonSerializer.SerializeToElement(new { id = client, leadId = reader.IsDBNull(1) ? null : reader.GetString(1), title = reader.GetString(2), monthlyKwh = reader.GetDecimal(3), market = reader.GetString(4), systemType = reader.GetString(5), solarArrayKw = reader.GetDecimal(6), panelCount = reader.GetInt32(7), inverterKw = reader.GetDecimal(8), batteryKwh = reader.GetDecimal(9), estimatedLow = reader.GetDecimal(10), estimatedHigh = reader.GetDecimal(11), currency = reader.GetString(12), monthlySavings = reader.GetDecimal(13), diy = reader.GetBoolean(14), createdAt = Utc(reader.GetDateTime(15)), updatedAt = Utc(reader.GetDateTime(16)) });
        return (client, payload);
    }

    private static async Task<(string, JsonElement?)> ReadProfileChangeAsync(MySqlConnection connection, Guid organizationId, string id, CancellationToken ct)
    {
        await using var command = new MySqlCommand("""
            SELECT p.client_record_id,p.user_id,u.full_name,u.email,p.phone,p.service_address,p.company,u.email_verified_at,p.updated_at
            FROM customer_profiles p INNER JOIN users u ON u.id=p.user_id
            WHERE p.organization_id=@org AND p.id=@id
            """, connection);
        command.Parameters.AddWithValue("@org", organizationId.ToString());
        command.Parameters.AddWithValue("@id", id);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return (id, null);
        var client = reader.IsDBNull(0) ? id : reader.GetString(0);
        var userId = reader.GetString(1);
        var fullName = reader.GetString(2);
        var payload = JsonSerializer.SerializeToElement(new
        {
            id = client,
            fullName,
            email = reader.GetString(3),
            phone = reader.IsDBNull(4) ? null : reader.GetString(4),
            address = reader.IsDBNull(5) ? null : reader.GetString(5),
            company = reader.IsDBNull(6) ? null : reader.GetString(6),
            serverUserId = userId,
            qrPayload = $"leadorbit://customer/{client}?name={Uri.EscapeDataString(fullName)}",
            emailVerified = !reader.IsDBNull(7),
            passkeyReady = true,
            updatedAt = Utc(reader.GetDateTime(8))
        });
        return (client, payload);
    }

    private static async Task<long> GetCursorAsync(MySqlConnection connection, Guid organizationId, CancellationToken ct)
    { await using var command = new MySqlCommand("SELECT COALESCE(MAX(sequence_id),0) FROM sync_change_log WHERE organization_id=@org", connection); command.Parameters.AddWithValue("@org", organizationId.ToString()); return Convert.ToInt64(await command.ExecuteScalarAsync(ct)); }

    private static async Task EnsureColumnAsync(MySqlConnection connection, string table, string column, string definition, CancellationToken ct)
    {
        await using var check = new MySqlCommand("SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name=@table AND column_name=@column", connection); check.Parameters.AddWithValue("@table", table); check.Parameters.AddWithValue("@column", column);
        if (Convert.ToInt32(await check.ExecuteScalarAsync(ct)) == 0) { await using var alter = new MySqlCommand($"ALTER TABLE {table} ADD COLUMN {column} {definition}", connection); await alter.ExecuteNonQueryAsync(ct); }
    }

    private static async Task EnsureIndexAsync(MySqlConnection connection, string table, string index, string definition, CancellationToken ct)
    {
        await using var check = new MySqlCommand("SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name=@table AND index_name=@index", connection); check.Parameters.AddWithValue("@table", table); check.Parameters.AddWithValue("@index", index);
        if (Convert.ToInt32(await check.ExecuteScalarAsync(ct)) == 0) { await using var alter = new MySqlCommand($"ALTER TABLE {table} ADD CONSTRAINT {index} {definition}", connection); await alter.ExecuteNonQueryAsync(ct); }
    }

    private static string DeterministicId(Guid organizationId, string type, string clientId)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{organizationId:N}:{type}:{clientId}"));
        var guid = bytes[..16]; guid[6] = (byte)((guid[6] & 0x0F) | 0x50); guid[8] = (byte)((guid[8] & 0x3F) | 0x80);
        return new Guid(guid).ToString();
    }

    private static string Required(JsonElement value, params string[] names) => Optional(value, names) is { Length: > 0 } text ? text : throw new ArgumentException($"Missing required field '{names[0]}'.");
    private static string? Optional(JsonElement value, params string[] names) { foreach (var name in names) if (value.TryGetProperty(name, out var property) && property.ValueKind != JsonValueKind.Null) return property.GetString(); return null; }
    private static int Number(JsonElement value, params string[] names) { foreach (var name in names) if (value.TryGetProperty(name, out var property)) return property.GetInt32(); return 0; }
    private static decimal Decimal(JsonElement value, params string[] names) { foreach (var name in names) if (value.TryGetProperty(name, out var property)) return property.GetDecimal(); return 0; }
    private static bool Boolean(JsonElement value, params string[] names)
    {
        foreach (var name in names)
        {
            if (!value.TryGetProperty(name, out var property)) continue;
            switch (property.ValueKind)
            {
                case JsonValueKind.True:
                    return true;
                case JsonValueKind.False:
                case JsonValueKind.Null:
                    return false;
                case JsonValueKind.Number when property.TryGetInt64(out var number):
                    return number != 0;
                case JsonValueKind.String when bool.TryParse(property.GetString(), out var boolean):
                    return boolean;
                case JsonValueKind.String when long.TryParse(property.GetString(), out var numeric):
                    return numeric != 0;
                default:
                    throw new ArgumentException($"Field '{name}' must be a boolean or 0/1 value.");
            }
        }
        return false;
    }
    private static DateTimeOffset? Date(JsonElement value, params string[] names) { foreach (var name in names) if (value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(property.GetString(), out var date)) return date; return null; }
    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
