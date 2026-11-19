using System.Text.Json;

namespace CarInterior.Api.Web;

public sealed class TurnstileOptions
{
    public const string Section = "Turnstile";

    /// <summary>Cloudflare Turnstile secret key. Empty = verification off (Development only; Production logs a warning at start-up).</summary>
    public string SecretKey { get; set; } = "";

    public bool Enabled => !string.IsNullOrWhiteSpace(SecretKey);
}

/// <summary>Server-side Turnstile check (MP-004). Fails closed: if Cloudflare can't be reached the request is refused.</summary>
public sealed class TurnstileVerifier(HttpClient http, Microsoft.Extensions.Options.IOptions<TurnstileOptions> options, ILogger<TurnstileVerifier> log)
{
    public const string VerifyUrl = "https://challenges.cloudflare.com/turnstile/v0/siteverify";
    public const string FailedMessage = "Verification failed; please refresh the page and try again";

    public async Task<bool> VerifyAsync(string? token, string remoteIp, CancellationToken ct)
    {
        var opt = options.Value;
        if (!opt.Enabled) return true;
        if (string.IsNullOrWhiteSpace(token) || token.Length > 2048) return false;

        try
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["secret"] = opt.SecretKey,
                ["response"] = token,
                ["remoteip"] = remoteIp,
            });
            using var res = await http.PostAsync(VerifyUrl, form, ct);
            if (!res.IsSuccessStatusCode)
            {
                log.LogWarning("Turnstile siteverify returned HTTP {Status}", (int)res.StatusCode);
                return false;
            }
            await using var stream = await res.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            return doc.RootElement.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.True;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            log.LogWarning(ex, "Turnstile verification unavailable");
            return false;
        }
    }
}
