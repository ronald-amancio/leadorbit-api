using System.Collections.Concurrent;
using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using LeadOrbit.Application;
using LeadOrbit.Infrastructure;
using MySqlConnector;

namespace LeadOrbit.Api;

public sealed class RegistrationService(IConfiguration configuration, ILogger<RegistrationService> logger, IServiceProvider services)
{
    private sealed record PendingRegistration(
        string Id,
        string FullName,
        string Email,
        string PasswordHash,
        string PasswordSalt,
        string CodeHash,
        DateTimeOffset ExpiresAt,
        int FailedAttempts);

    private sealed record VerifiedAccount(
        Guid UserId,
        string FullName,
        string Email,
        string PasswordHash,
        string PasswordSalt);

    private readonly ConcurrentDictionary<string, PendingRegistration> _pending = new();
    private readonly ConcurrentDictionary<string, VerifiedAccount> _accounts =
        new(StringComparer.OrdinalIgnoreCase);

    public async Task<RegistrationPendingResponse> RegisterAsync(RegisterRequest request, CancellationToken ct)
    {
        var email = new MailAddress(request.Email.Trim()).Address.ToLowerInvariant();
        if (_accounts.ContainsKey(email) || await AccountExistsAsync(email, ct)) throw new InvalidOperationException("Email is already registered.");
        ValidatePassword(request.Password);
        if (string.IsNullOrWhiteSpace(request.FullName) || request.FullName.Trim().Length > 120)
            throw new ArgumentException("Enter a valid full name.");

        var salt = RandomNumberGenerator.GetBytes(16);
        var code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var pending = new PendingRegistration(
            id,
            request.FullName.Trim(),
            email,
            HashPassword(request.Password, salt),
            Convert.ToBase64String(salt),
            Hash(code),
            DateTimeOffset.UtcNow.AddMinutes(10),
            0);
        _pending[id] = pending;
        await SendVerificationEmailAsync(email, pending.FullName, code, ct);
        return new(id, pending.ExpiresAt, Mask(email));
    }

    public async Task<RegistrationVerifiedResponse> VerifyAsync(VerifyRegistrationRequest request, CancellationToken ct)
    {
        if (!_pending.TryGetValue(request.RegistrationId, out var pending) || pending.ExpiresAt <= DateTimeOffset.UtcNow)
            throw new UnauthorizedAccessException("The verification request expired.");
        if (pending.FailedAttempts >= 5) throw new UnauthorizedAccessException("Too many failed attempts.");
        if (!CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(pending.CodeHash),
                Convert.FromHexString(Hash(request.Code.Trim()))))
        {
            _pending[pending.Id] = pending with { FailedAttempts = pending.FailedAttempts + 1 };
            throw new UnauthorizedAccessException("The verification code is invalid.");
        }

        var userId = Guid.NewGuid();
        var account = new VerifiedAccount(
            userId,
            pending.FullName,
            pending.Email,
            pending.PasswordHash,
            pending.PasswordSalt);
        _accounts[account.Email] = account;
        await SaveVerifiedAccountAsync(account, ct);
        _pending.TryRemove(pending.Id, out _);
        var qr = $"leadorbit://customer/{userId:D}?v=1";
        return new(userId, account.FullName, account.Email, qr, true);
    }

    public async Task<UserContext?> ValidateCredentialsAsync(string email, string password, CancellationToken ct)
    {
        var normalizedEmail = email.Trim().ToLowerInvariant();
        if (!_accounts.TryGetValue(normalizedEmail, out var account))
        {
            account = await LoadAccountAsync(normalizedEmail, ct);
            if (account is null) return null;
            _accounts[account.Email] = account;
        }
        var salt = Convert.FromBase64String(account.PasswordSalt);
        var candidate = HashPassword(password, salt);
        if (!CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(account.PasswordHash),
                Convert.FromHexString(candidate))) return null;
        return new(account.UserId, Guid.Parse("10000000-0000-0000-0000-000000000001"), account.FullName, "Customer");
    }

    private MySqlConnectionFactory? Connections => services.GetService<MySqlConnectionFactory>();

    private async Task<bool> AccountExistsAsync(string email, CancellationToken ct)
    {
        if (Connections is not { } factory) return false;
        await using var connection = factory.Create();
        await connection.OpenAsync(ct);
        await using var command = new MySqlCommand("SELECT 1 FROM users WHERE normalized_email=@email LIMIT 1", connection);
        command.Parameters.AddWithValue("@email", email.ToUpperInvariant());
        return await command.ExecuteScalarAsync(ct) is not null;
    }

    private async Task SaveVerifiedAccountAsync(VerifiedAccount account, CancellationToken ct)
    {
        if (Connections is not { } factory) return;
        var organizationId = "10000000-0000-0000-0000-000000000001";
        await using var connection = factory.Create();
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var user = new MySqlCommand("""
            INSERT INTO users (id,organization_id,email,normalized_email,full_name,password_hash,password_salt,role,email_verified_at,security_stamp,created_at,updated_at)
            VALUES (@id,@org,@email,@normalized,@name,@hash,@salt,'Customer',UTC_TIMESTAMP(6),@stamp,UTC_TIMESTAMP(6),UTC_TIMESTAMP(6))
            ON DUPLICATE KEY UPDATE full_name=VALUES(full_name),password_hash=VALUES(password_hash),password_salt=VALUES(password_salt),email_verified_at=UTC_TIMESTAMP(6),updated_at=UTC_TIMESTAMP(6)
            """, connection, transaction))
        {
            user.Parameters.AddWithValue("@id", account.UserId.ToString());
            user.Parameters.AddWithValue("@org", organizationId);
            user.Parameters.AddWithValue("@email", account.Email);
            user.Parameters.AddWithValue("@normalized", account.Email.ToUpperInvariant());
            user.Parameters.AddWithValue("@name", account.FullName);
            user.Parameters.AddWithValue("@hash", Convert.FromHexString(account.PasswordHash));
            user.Parameters.AddWithValue("@salt", Convert.FromBase64String(account.PasswordSalt));
            user.Parameters.AddWithValue("@stamp", Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
            await user.ExecuteNonQueryAsync(ct);
        }
        await using (var profile = new MySqlCommand("""
            INSERT IGNORE INTO customer_profiles (id,client_record_id,user_id,organization_id,version,created_at,updated_at)
            VALUES (@id,@client,@user,@org,1,UTC_TIMESTAMP(6),UTC_TIMESTAMP(6))
            """, connection, transaction))
        {
            var id = account.UserId.ToString();
            profile.Parameters.AddWithValue("@id", id);
            profile.Parameters.AddWithValue("@client", id);
            profile.Parameters.AddWithValue("@user", id);
            profile.Parameters.AddWithValue("@org", organizationId);
            await profile.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    private async Task<VerifiedAccount?> LoadAccountAsync(string email, CancellationToken ct)
    {
        if (Connections is not { } factory) return null;
        await using var connection = factory.Create();
        await connection.OpenAsync(ct);
        await using var command = new MySqlCommand("SELECT id,full_name,email,password_hash,password_salt FROM users WHERE normalized_email=@email AND email_verified_at IS NOT NULL LIMIT 1", connection);
        command.Parameters.AddWithValue("@email", email.ToUpperInvariant());
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new VerifiedAccount(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            reader.GetString(2).ToLowerInvariant(),
            Convert.ToHexString((byte[])reader[3]),
            Convert.ToBase64String((byte[])reader[4]));
    }

    private async Task SendVerificationEmailAsync(string email, string fullName, string code, CancellationToken ct)
    {
        var host = configuration["Brevo:SmtpHost"] ?? "smtp-relay.brevo.com";
        var login = configuration["Brevo:SmtpLogin"];
        var key = configuration["Brevo:SmtpKey"];
        var sender = configuration["Brevo:SenderEmail"];
        if (string.IsNullOrWhiteSpace(login) || string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(sender))
            throw new InvalidOperationException("Brevo server configuration is incomplete.");

        var template = BrandedEmailTemplates.VerificationCode(fullName, code);
        using var message = new MailMessage(
            new MailAddress(sender, "Lead Orbit"),
            new MailAddress(email))
        {
            Subject = template.Subject,
            Body = template.HtmlBody,
            IsBodyHtml = true
        };
        using var smtp = new SmtpClient(host, configuration.GetValue("Brevo:SmtpPort", 587))
        {
            EnableSsl = true,
            Credentials = new NetworkCredential(login, key),
            DeliveryMethod = SmtpDeliveryMethod.Network
        };
        ct.ThrowIfCancellationRequested();
        await smtp.SendMailAsync(message, ct);
        logger.LogInformation("Registration verification email sent to {MaskedEmail}", Mask(email));
    }

    private static void ValidatePassword(string password)
    {
        if (password.Length < 12 || !password.Any(char.IsUpper) || !password.Any(char.IsLower) ||
            !password.Any(char.IsDigit) || !password.Any(ch => !char.IsLetterOrDigit(ch)))
            throw new ArgumentException("Password must have at least 12 characters with upper, lower, number, and symbol.");
    }

    private static string HashPassword(string value, byte[] salt) =>
        Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(value, salt, 210_000, HashAlgorithmName.SHA256, 32));

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static string Mask(string email)
    {
        var parts = email.Split('@');
        return parts[0].Length <= 2 ? $"**@{parts[1]}" : $"{parts[0][..2]}***@{parts[1]}";
    }
}
