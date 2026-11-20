using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CarInterior.Infrastructure.Common;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;

namespace CarInterior.Infrastructure.Notifications;

public enum SendOutcome
{
    Sent,
    /// <summary>Can't ever work as configured (channel not set up, no recipient, rejected credentials or number). No retry on this channel.</summary>
    Permanent,
    /// <summary>Our own cap is reached. Retry at <see cref="SendResult.RetryAt"/> without using an attempt.</summary>
    Capped,
    /// <summary>Network / 5xx / provider throttling. Retry with backoff.</summary>
    Transient,
}

public sealed record SendResult(SendOutcome Outcome, string Detail = "", DateTimeOffset? RetryAt = null)
{
    public static readonly SendResult Ok = new(SendOutcome.Sent);
    public static SendResult Permanent(string why) => new(SendOutcome.Permanent, why);
    public static SendResult Transient(string why) => new(SendOutcome.Transient, why);
    public bool IsSent => Outcome == SendOutcome.Sent;
}

public interface IWhatsAppSender
{
    /// <summary>Sends an approved template. Parameters must already be sanitised.</summary>
    Task<SendResult> SendTemplateAsync(string toE164, string template, IReadOnlyList<string> parameters, CancellationToken ct);
}

public interface IEmailSender
{
    Task<SendResult> SendAsync(string to, string subject, string textBody, CancellationToken ct);
}

/// <summary>WhatsApp Cloud API (Meta). Typed HttpClient with a 10 s timeout (spec §5).</summary>
public sealed class WhatsAppCloudSender(HttpClient http, IOptions<NotificationOptions> options, ILogger<WhatsAppCloudSender> log) : IWhatsAppSender
{
    public async Task<SendResult> SendTemplateAsync(string toE164, string template, IReadOnlyList<string> parameters, CancellationToken ct)
    {
        var wa = options.Value.WhatsApp;
        if (!wa.Configured) return SendResult.Permanent("whatsapp_not_configured");
        var to = new string((toE164 ?? "").Where(char.IsAsciiDigit).ToArray());
        if (to.Length < 10) return SendResult.Permanent("no_whatsapp_number");

        var body = new
        {
            messaging_product = "whatsapp",
            to,
            type = "template",
            template = new
            {
                name = template,
                language = new { code = wa.TemplateLanguage },
                components = new object[]
                {
                    new { type = "body", parameters = parameters.Select(p => new { type = "text", text = p }).ToArray() },
                },
            },
        };

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, wa.ApiBaseUrl.TrimEnd('/') + "/" + wa.PhoneNumberId + "/messages")
            {
                Content = JsonContent.Create(body),
            };
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", wa.AccessToken);
            using var res = await http.SendAsync(req, ct);
            if (res.IsSuccessStatusCode) return SendResult.Ok;

            var text = await res.Content.ReadAsStringAsync(ct);
            var code = ErrorCode(text);
            var detail = $"wa_http_{(int)res.StatusCode}_code_{code}";
            log.LogWarning("WhatsApp send failed: HTTP {Status}, Meta error code {Code}", (int)res.StatusCode, code);
            // 190 = bad/expired token, 10/200 = permission, 131026 = undeliverable number, 132001 = template missing.
            if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                || code is 190 or 10 or 200 or 131026 or 132000 or 132001 or 131009)
                return SendResult.Permanent(detail);
            return SendResult.Transient(detail);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            log.LogWarning("WhatsApp send failed: {Error}", ex.GetType().Name);
            return SendResult.Transient("wa_" + ex.GetType().Name);
        }
    }

    static int ErrorCode(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("error", out var e) && e.TryGetProperty("code", out var c) && c.TryGetInt32(out var n) ? n : 0;
        }
        catch (JsonException) { return 0; }
    }
}

/// <summary>SMTP via MailKit (orders@carinterior.pk).</summary>
public sealed class SmtpEmailSender(IOptions<NotificationOptions> options, ILogger<SmtpEmailSender> log) : IEmailSender
{
    public async Task<SendResult> SendAsync(string to, string subject, string textBody, CancellationToken ct)
    {
        var mail = options.Value.Email;
        if (!mail.Configured) return SendResult.Permanent("email_not_configured");
        if (string.IsNullOrWhiteSpace(to) || !TextClean.IsEmail(to) || !MailboxAddress.TryParse(to, out var recipient))
            return SendResult.Permanent("no_email_address");
        if (!MailboxAddress.TryParse(mail.From, out var sender)) return SendResult.Permanent("email_from_invalid");
        sender.Name = mail.FromName;

        var msg = new MimeMessage();
        msg.From.Add(sender);
        msg.To.Add(recipient);
        msg.Subject = TextClean.Line(subject, 200);
        msg.Body = new TextPart("plain") { Text = textBody };

        using var smtp = new SmtpClient { Timeout = 15000 };
        try
        {
            var security = string.Equals(mail.Security, "SslOnConnect", StringComparison.OrdinalIgnoreCase)
                ? SecureSocketOptions.SslOnConnect
                : SecureSocketOptions.StartTls;
            await smtp.ConnectAsync(mail.Host, mail.Port, security, ct);
            if (!string.IsNullOrEmpty(mail.Username)) await smtp.AuthenticateAsync(mail.Username, mail.Password, ct);
            await smtp.SendAsync(msg, ct);
        }
        catch (AuthenticationException)
        {
            log.LogError("SMTP authentication failed: check Notifications:Email Username/Password");
            return SendResult.Permanent("smtp_auth_failed");
        }
        catch (SmtpCommandException ex) when (ex.ErrorCode is SmtpErrorCode.RecipientNotAccepted)
        {
            return SendResult.Permanent("smtp_recipient_rejected");
        }
        catch (SmtpCommandException ex) when (ex.ErrorCode is SmtpErrorCode.SenderNotAccepted)
        {
            log.LogError("SMTP server refused the sender address {From}", mail.From);
            return SendResult.Permanent("smtp_sender_rejected");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Network, TLS, protocol or anything else: retry later. Every failure is classified here so the
            // processor keeps the WhatsApp result next to it (no generic "internal_error").
            log.LogWarning("SMTP send failed: {Error}", ex.GetType().Name);
            return SendResult.Transient("smtp_" + ex.GetType().Name);
        }

        // Delivered. Servers often drop the connection on QUIT; that must not turn a sent email into a retry (duplicate).
        try
        {
            await smtp.DisconnectAsync(true, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogDebug("SMTP disconnect after a successful send failed: {Error}", ex.GetType().Name);
        }
        return SendResult.Ok;
    }
}
