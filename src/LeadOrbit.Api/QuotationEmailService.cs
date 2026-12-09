using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Text.Encodings.Web;
using LeadOrbit.Application;

namespace LeadOrbit.Api;

public sealed class QuotationEmailService(IConfiguration configuration, ILogger<QuotationEmailService> logger)
{
    public async Task SendAsync(UserContext user, SendQuotationEmailRequest request, CancellationToken ct)
    {
        var recipient = ValidEmail(request.RecipientEmail, "Enter a valid customer email address.");
        if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > 180)
            throw new ArgumentException("The quotation title is invalid.");
        if (request.MonthlyKwh <= 0 || request.SolarArrayKw <= 0 || request.PanelCount <= 0 || request.InverterKw <= 0)
            throw new ArgumentException("The quotation contains invalid system values.");
        if (request.EstimatedLow < 0 || request.EstimatedHigh < request.EstimatedLow || request.MonthlySavings < 0)
            throw new ArgumentException("The quotation contains invalid financial values.");

        var host = configuration["Brevo:SmtpHost"] ?? "smtp-relay.brevo.com";
        var login = configuration["Brevo:SmtpLogin"];
        var key = configuration["Brevo:SmtpKey"];
        var sender = configuration["Brevo:SenderEmail"];
        if (string.IsNullOrWhiteSpace(login) || string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(sender))
            throw new InvalidOperationException("Quotation email delivery is not configured on the API server.");

        using var message = new MailMessage(
            new MailAddress(ValidEmail(sender, "The API sender email is invalid."), "Lead Orbit Solar Team"),
            new MailAddress(recipient))
        {
            Subject = $"Your Lead Orbit Solar Proposal - {request.Title.Trim()}",
            Body = BuildHtml(request),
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
        logger.LogInformation("Solar quotation emailed by user {UserId} to {MaskedEmail}", user.UserId, Mask(recipient));
    }

    private static string BuildHtml(SendQuotationEmailRequest q)
    {
        var e = HtmlEncoder.Default;
        var currency = e.Encode(q.Currency.Trim().ToUpperInvariant());
        var title = e.Encode(q.Title.Trim());
        var system = e.Encode(q.SystemType.Trim());
        var market = e.Encode(q.Market.Trim());
        var diy = q.Diy ? "<span style=\"color:#475569\"> (DIY-oriented plan)</span>" : "";
        return $$"""
<!doctype html><html><body style="margin:0;background:#f1f5f9;font-family:Arial,Helvetica,sans-serif;color:#172033">
<table role="presentation" width="100%" cellspacing="0" cellpadding="0" style="background:#f1f5f9;padding:28px 12px"><tr><td align="center">
<table role="presentation" width="100%" cellspacing="0" cellpadding="0" style="max-width:680px;background:#ffffff;border-radius:16px;overflow:hidden;box-shadow:0 8px 28px rgba(15,23,42,.10)">
<tr><td style="padding:30px;background:#10233f;color:#ffffff"><div style="font-size:13px;letter-spacing:1.8px;color:#a7f3d0;font-weight:bold">LEAD ORBIT SOLAR</div><h1 style="margin:10px 0 6px;font-size:28px">Your Hybrid Solar Proposal</h1><p style="margin:0;color:#dbeafe;line-height:1.5">A smarter path toward reliable, lower-cost energy.</p></td></tr>
<tr><td style="padding:30px"><p style="margin-top:0;font-size:16px;line-height:1.7">Hello,</p><p style="font-size:16px;line-height:1.7">Thank you for considering a cleaner, more reliable way to power your home or business. Based on the information provided, we prepared this preliminary hybrid solar recommendation for you.</p>
<div style="margin:24px 0;padding:20px;border:1px solid #dbe4ee;border-radius:12px;background:#f8fafc"><div style="font-size:12px;color:#64748b;font-weight:bold;letter-spacing:1px">PROPOSAL</div><h2 style="margin:7px 0 0;font-size:21px;color:#10233f">{{title}}</h2></div>
<h2 style="font-size:18px;color:#10233f;margin:28px 0 12px">Recommended solar solution</h2>
<table role="presentation" width="100%" cellspacing="0" cellpadding="9" style="border-collapse:collapse;font-size:15px">
<tr style="background:#f8fafc"><td>Market</td><td align="right"><strong>{{market}}</strong></td></tr><tr><td>Recommended system</td><td align="right"><strong>{{system}}</strong>{{diy}}</td></tr><tr style="background:#f8fafc"><td>Energy consumption</td><td align="right"><strong>{{q.MonthlyKwh:N1}} kWh/month</strong></td></tr><tr><td>Solar array</td><td align="right"><strong>{{q.SolarArrayKw:N2}} kW</strong></td></tr><tr style="background:#f8fafc"><td>Solar panels</td><td align="right"><strong>{{q.PanelCount}} x 550 W</strong></td></tr><tr><td>Hybrid inverter</td><td align="right"><strong>{{q.InverterKw:N1}} kW</strong></td></tr><tr style="background:#f8fafc"><td>Battery storage</td><td align="right"><strong>{{q.BatteryKwh:N1}} kWh</strong></td></tr></table>
<table role="presentation" width="100%" cellspacing="0" cellpadding="0" style="margin:26px 0"><tr><td style="width:50%;padding:18px;background:#ecfdf5;border-radius:12px 0 0 12px"><div style="font-size:12px;color:#047857;font-weight:bold">ESTIMATED INVESTMENT</div><div style="margin-top:7px;font-size:19px;font-weight:bold;color:#065f46">{{currency}} {{Money(q.EstimatedLow)}} - {{Money(q.EstimatedHigh)}}</div></td><td style="width:50%;padding:18px;background:#eff6ff;border-radius:0 12px 12px 0"><div style="font-size:12px;color:#1d4ed8;font-weight:bold">POTENTIAL SAVINGS</div><div style="margin-top:7px;font-size:19px;font-weight:bold;color:#1e40af">{{currency}} {{Money(q.MonthlySavings)}}/month</div></td></tr></table>
<h2 style="font-size:18px;color:#10233f">Why choose hybrid solar?</h2><ul style="padding-left:22px;line-height:1.8;color:#334155"><li>Reduce dependence on the utility grid</li><li>Store solar energy for evenings and power interruptions</li><li>Protect essential appliances with a properly designed backup supply</li><li>Lower long-term electricity costs while using cleaner energy</li></ul>
<div style="margin:28px 0;padding:22px;background:#10233f;border-radius:12px;color:#ffffff;text-align:center"><h2 style="margin:0 0 9px;font-size:21px">Ready to take the next step?</h2><p style="margin:0;line-height:1.6;color:#dbeafe">Reply with your preferred inspection date, installation address, and contact number. Our team will arrange a site assessment and prepare your detailed installation proposal.</p></div>
<p style="line-height:1.7">We would be glad to help you build a safe, efficient, and dependable solar system.</p><p style="line-height:1.6">Warm regards,<br><strong>Lead Orbit Solar Team</strong></p>
<div style="margin-top:28px;padding-top:18px;border-top:1px solid #e2e8f0;font-size:12px;line-height:1.6;color:#64748b"><strong>Important:</strong> This is a preliminary planning estimate, not a final engineering design or binding quotation. Final pricing and sizing require a site survey, structural and shading assessment, surge-load review, electrical protection design, product availability, and applicable utility or government approvals.</div>
</td></tr></table></td></tr></table></body></html>
""";
    }

    private static string Money(decimal value) => value.ToString("N0", CultureInfo.InvariantCulture);
    private static string ValidEmail(string value, string error)
    {
        try { return new MailAddress(value.Trim()).Address; }
        catch { throw new ArgumentException(error); }
    }
    private static string Mask(string value)
    {
        var parts = value.Split('@');
        return parts.Length == 2 ? $"{parts[0][..Math.Min(2, parts[0].Length)]}***@{parts[1]}" : "***";
    }
}
