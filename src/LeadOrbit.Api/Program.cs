using LeadOrbit.Application;
using LeadOrbit.Domain;
using LeadOrbit.Infrastructure;
using LeadOrbit.Api;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddProblemDetails();
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? ["http://localhost:5174"];
builder.Services.AddCors(options =>
{
    options.AddPolicy("web-client", policy => policy
        .WithOrigins(allowedOrigins)
        .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS")
        .WithHeaders("Authorization", "Content-Type", "X-Requested-With")
        .SetPreflightMaxAge(TimeSpan.FromHours(1)));
});
var mysqlConnection = builder.Configuration.GetConnectionString("LeadOrbit");
if (string.IsNullOrWhiteSpace(mysqlConnection))
{
    builder.Services.AddSingleton<ILeadOrbitStore, InMemoryLeadOrbitStore>();
    builder.Services.AddSingleton<IMobileSyncStore, UnavailableMobileSyncStore>();
    builder.Services.AddSingleton<IAuditTrail, UnavailableAuditTrail>();
}
else
{
    var initializeDevelopmentTenant = builder.Configuration.GetValue<bool>("Database:InitializeDevelopmentTenant");
    builder.Services.AddSingleton(new MySqlConnectionFactory(mysqlConnection, initializeDevelopmentTenant));
    builder.Services.AddSingleton<ILeadOrbitStore, MySqlLeadOrbitStore>();
    builder.Services.AddSingleton<IMobileSyncStore, MySqlMobileSyncStore>();
    builder.Services.AddSingleton<IAuditTrail, MySqlAuditTrail>();
}
builder.Services.AddSingleton<ISessionService, DevelopmentSessionService>();
builder.Services.AddScoped<CrmService>();
builder.Services.AddSingleton<RegistrationService>();
builder.Services.AddSingleton<QuotationEmailService>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("registration", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 5,
            Window = TimeSpan.FromMinutes(10),
            QueueLimit = 0
        }));
    options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(10),
            QueueLimit = 0
        }));
    options.AddPolicy("quotation-email", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Items["user"] is UserContext user ? user.UserId.ToString() : context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(10),
            QueueLimit = 0
        }));
});
var app = builder.Build();
var syncStore = app.Services.GetRequiredService<IMobileSyncStore>();
if (syncStore.IsAvailable) await syncStore.InitializeAsync(app.Lifetime.ApplicationStopping);
app.UseExceptionHandler();
if (!app.Environment.IsDevelopment()) app.UseHsts();
app.UseCors("web-client");
app.UseRateLimiter();
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
    await next();
});
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api/v1/auth") || context.Request.Path == "/health") { await next(); return; }
    var header = context.Request.Headers.Authorization.ToString();
    var user = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? context.RequestServices.GetRequiredService<ISessionService>().ValidateAccessToken(header[7..]) : null;
    if (user is null) { context.Response.StatusCode = 401; await context.Response.WriteAsJsonAsync(new { title = "Unauthorized", status = 401 }); return; }
    context.Items["user"] = user;
    await next();
    if (context.Request.Method is "POST" or "PUT" or "PATCH" or "DELETE")
    {
        var details = System.Text.Json.JsonSerializer.Serialize(new { context.Response.StatusCode, ip = context.Connection.RemoteIpAddress?.ToString(), userAgent = context.Request.Headers.UserAgent.ToString() });
        await context.RequestServices.GetRequiredService<IAuditTrail>().RecordAsync(user, $"{context.Request.Method} {context.Request.Path}", "http_request", null, details, context.RequestAborted);
    }
});

app.MapGet("/health", () => Results.Ok(new
{
    status = "healthy",
    syncAvailable = syncStore.IsAvailable,
    database = syncStore.IsAvailable ? "mysql" : "not-configured",
    utc = DateTimeOffset.UtcNow
}));
var auth = app.MapGroup("/api/v1/auth");
auth.MapPost("/login", async (LoginRequest request, ISessionService sessions, RegistrationService registrations, CancellationToken ct) =>
{
    try
    {
        var registered = await registrations.ValidateCredentialsAsync(request.Email, request.Password, ct);
        return Results.Ok(registered is null ? sessions.Login(request) : sessions.Issue(registered));
    }
    catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
}).RequireRateLimiting("login");
auth.MapPost("/register", async (RegisterRequest request, RegistrationService registrations, CancellationToken ct) =>
{
    try { return Results.Accepted(value: await registrations.RegisterAsync(request, ct)); }
    catch (ArgumentException error) { return Results.BadRequest(new { title = error.Message, status = 400 }); }
    catch (InvalidOperationException error) { return Results.BadRequest(new { title = error.Message, status = 400 }); }
}).RequireRateLimiting("registration");
auth.MapPost("/verify-registration", async (VerifyRegistrationRequest request, RegistrationService registrations, CancellationToken ct) =>
{
    try { return Results.Ok(await registrations.VerifyAsync(request, ct)); }
    catch (UnauthorizedAccessException error) { return Results.BadRequest(new { title = error.Message, status = 400 }); }
}).RequireRateLimiting("registration");
auth.MapPost("/refresh", (RefreshRequest request, ISessionService sessions) => Attempt(() => Results.Ok(sessions.Refresh(request.RefreshToken))));
auth.MapPost("/logout", (RefreshRequest request, ISessionService sessions) => { sessions.Logout(request.RefreshToken); return Results.NoContent(); });
var api = app.MapGroup("/api/v1");
api.MapGet("/dashboard", (HttpContext h, CrmService crm, CancellationToken ct) => crm.GetDashboardAsync(Current(h), ct));
api.MapGet("/leads", (HttpContext h, CrmService crm, string? search, LeadStatus? status, int page = 1, int pageSize = 20, CancellationToken ct = default) => crm.GetLeadsAsync(Current(h), search, status, page, pageSize, ct));
api.MapGet("/leads/{id}", async (HttpContext h, CrmService crm, string id, CancellationToken ct) => await crm.GetLeadAsync(Current(h), id, ct) is { } lead ? Results.Ok(lead) : Results.NotFound());
api.MapPost("/leads", async (HttpContext h, CrmService crm, CreateLeadRequest request, CancellationToken ct) => Results.Created("/api/v1/leads", await crm.CreateLeadAsync(Current(h), request, ct)));
api.MapPut("/leads/{id}", async (HttpContext h, CrmService crm, string id, UpdateLeadRequest request, CancellationToken ct) => await crm.UpdateLeadAsync(Current(h), id, request, ct) ? Results.NoContent() : Results.NotFound());
api.MapGet("/deals", (HttpContext h, CrmService crm, int page = 1, int pageSize = 20, CancellationToken ct = default) => crm.GetDealsAsync(Current(h), page, pageSize, ct));
api.MapPost("/deals", async (HttpContext h, CrmService crm, CreateDealRequest request, CancellationToken ct) => Results.Created("/api/v1/deals", await crm.CreateDealAsync(Current(h), request, ct)));
api.MapGet("/tasks", (HttpContext h, CrmService crm, bool? completed, int page = 1, int pageSize = 20, CancellationToken ct = default) => crm.GetTasksAsync(Current(h), completed, page, pageSize, ct));
api.MapPost("/tasks", async (HttpContext h, CrmService crm, CreateTaskRequest request, CancellationToken ct) => Results.Created("/api/v1/tasks", await crm.CreateTaskAsync(Current(h), request, ct)));
api.MapPost("/sync/push", async (HttpContext h, IMobileSyncStore sync, SyncPushRequest request, CancellationToken ct) =>
    sync.IsAvailable ? Results.Ok(await sync.PushAsync(Current(h), request, ct)) : Results.Problem("MySQL synchronization is not configured.", statusCode: 503));
api.MapGet("/sync/pull", async (HttpContext h, IMobileSyncStore sync, long after = 0, int limit = 200, CancellationToken ct = default) =>
    sync.IsAvailable ? Results.Ok(await sync.PullAsync(Current(h), Math.Max(0, after), limit, ct)) : Results.Problem("MySQL synchronization is not configured.", statusCode: 503));
api.MapGet("/sync/status", (IMobileSyncStore sync) => Results.Ok(new { available = sync.IsAvailable, utc = DateTimeOffset.UtcNow }));
api.MapPost("/audit/events", async (HttpContext h, IAuditTrail audit, AuditEventRequest request, CancellationToken ct) =>
{
    await audit.RecordAsync(Current(h), request.Action, request.EntityType, request.EntityId, request.Details, ct);
    return Results.Accepted();
});
api.MapGet("/quotations", async (HttpContext h, IMobileSyncStore sync, CancellationToken ct) =>
    sync.IsAvailable ? Results.Ok(await sync.GetQuotationsAsync(Current(h), ct)) : Results.Problem("MySQL synchronization is not configured.", statusCode: 503));
api.MapPost("/quotations/email", async (HttpContext h, QuotationEmailService email, SendQuotationEmailRequest request, CancellationToken ct) =>
{
    try
    {
        await email.SendAsync(Current(h), request, ct);
        return Results.Ok(new { sent = true, recipient = request.RecipientEmail.Trim().ToLowerInvariant() });
    }
    catch (ArgumentException error)
    {
        return Results.BadRequest(new { title = error.Message, status = 400 });
    }
    catch (InvalidOperationException error)
    {
        return Results.Problem(error.Message, statusCode: 503);
    }
}).RequireRateLimiting("quotation-email");
app.Run();

static UserContext Current(HttpContext context) => (UserContext)context.Items["user"]!;
static IResult Attempt(Func<IResult> action) { try { return action(); } catch (UnauthorizedAccessException) { return Results.Unauthorized(); } }
public partial class Program;
