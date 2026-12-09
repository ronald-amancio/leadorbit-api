using System.Text.Encodings.Web;

namespace LeadOrbit.Api;

public sealed record BrandedEmail(string Subject, string HtmlBody);

public static class BrandedEmailTemplates
{
    public static BrandedEmail VerificationCode(string fullName, string code) => new(
        "Your Lead Orbit verification code",
        Layout(
            eyebrow: "SECURE ACCOUNT VERIFICATION",
            title: "Confirm your email address",
            preview: "Use your six-digit verification code to finish creating your Lead Orbit account.",
            content: $$"""
<p style="margin:0 0 18px;font-size:16px;line-height:1.7">Hello <strong>{{HtmlEncoder.Default.Encode(fullName)}}</strong>,</p>
<p style="margin:0 0 22px;font-size:16px;line-height:1.7;color:#334155">Welcome to Lead Orbit. Enter the verification code below in the app to confirm your email address and finish creating your account.</p>
<div style="margin:24px 0;padding:24px;background:#eff6ff;border:1px solid #bfdbfe;border-radius:14px;text-align:center">
  <div style="font-size:12px;font-weight:bold;letter-spacing:1.5px;color:#1d4ed8">YOUR VERIFICATION CODE</div>
  <div style="margin-top:12px;font-size:36px;line-height:1;font-weight:bold;letter-spacing:8px;color:#10233f">{{HtmlEncoder.Default.Encode(code)}}</div>
  <div style="margin-top:14px;font-size:13px;color:#64748b">This code expires in 10 minutes.</div>
</div>
<p style="margin:20px 0 0;font-size:14px;line-height:1.7;color:#64748b">For your security, never share this code with anyone. Lead Orbit will never ask for your password or verification code by phone, chat, or email.</p>
<div style="margin-top:24px;padding:16px;background:#fff7ed;border-left:4px solid #f59e0b;border-radius:6px;font-size:13px;line-height:1.6;color:#7c2d12"><strong>Didn’t request this account?</strong><br>You can safely ignore this email. No account will be activated without the correct verification code.</div>
"""));

    public static string Layout(string eyebrow, string title, string preview, string content) => $$"""
<!doctype html><html><head><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="x-apple-disable-message-reformatting"></head>
<body style="margin:0;background:#f1f5f9;font-family:Arial,Helvetica,sans-serif;color:#172033">
<div style="display:none;max-height:0;overflow:hidden;opacity:0">{{HtmlEncoder.Default.Encode(preview)}}</div>
<table role="presentation" width="100%" cellspacing="0" cellpadding="0" style="background:#f1f5f9;padding:28px 12px"><tr><td align="center">
<table role="presentation" width="100%" cellspacing="0" cellpadding="0" style="max-width:640px;background:#ffffff;border-radius:16px;overflow:hidden;box-shadow:0 8px 28px rgba(15,23,42,.10)">
<tr><td style="padding:30px;background:#10233f;color:#ffffff"><div style="font-size:13px;letter-spacing:1.8px;color:#a7f3d0;font-weight:bold">LEAD ORBIT</div><div style="margin-top:8px;font-size:12px;letter-spacing:1.2px;color:#93c5fd">{{HtmlEncoder.Default.Encode(eyebrow)}}</div><h1 style="margin:10px 0 0;font-size:28px;line-height:1.25">{{HtmlEncoder.Default.Encode(title)}}</h1></td></tr>
<tr><td style="padding:30px">{{content}}<p style="margin:30px 0 0;line-height:1.6">Warm regards,<br><strong>Lead Orbit Team</strong></p><div style="margin-top:28px;padding-top:18px;border-top:1px solid #e2e8f0;text-align:center;font-size:12px;line-height:1.6;color:#94a3b8">This is an automated transactional email from Lead Orbit.</div></td></tr>
</table></td></tr></table></body></html>
""";
}
