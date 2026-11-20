using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CarInterior.Domain.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace CarInterior.Tests.Infrastructure;

/// <summary>Drives the panel API like the SPA does: cookie session + X-CSRF-TOKEN header from GET /auth/csrf.</summary>
public sealed class PanelClient(HttpClient http)
{
    string _csrf = "";
    public HttpClient Http => http;

    public async Task RefreshCsrfAsync()
    {
        var res = await http.GetAsync("/api/v1/auth/csrf");
        res.EnsureSuccessStatusCode();
        _csrf = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
    }

    public async Task<HttpResponseMessage> PostAsync(string path, object? body = null, bool withCsrf = true)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(body ?? new { }), Encoding.UTF8, "application/json"),
        };
        if (withCsrf) req.Headers.Add("X-CSRF-TOKEN", _csrf);
        return await http.SendAsync(req);
    }

    public async Task<HttpResponseMessage> PutAsync(string path, object body)
    {
        var req = new HttpRequestMessage(HttpMethod.Put, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("X-CSRF-TOKEN", _csrf);
        return await http.SendAsync(req);
    }

    public Task<HttpResponseMessage> GetAsync(string path) => http.GetAsync(path);

    /// <summary>Login; refreshes the CSRF token before (anonymous) and after (bound to the new user).</summary>
    public async Task<HttpResponseMessage> LoginAsync(string email, string password, string? code = null, string? recovery = null)
    {
        await RefreshCsrfAsync();
        var res = await PostAsync("/api/v1/auth/login", new { email, password, code, recovery_code = recovery });
        if (res.IsSuccessStatusCode) await RefreshCsrfAsync();
        return res;
    }

    public static async Task<JsonElement> Json(HttpResponseMessage res) => await res.Content.ReadFromJsonAsync<JsonElement>();

    public static PanelClient For(WebApplicationFactory<Program> app) =>
        new(app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true, AllowAutoRedirect = false }));
}

public static class PanelUsers
{
    public const string Password = "correct horse battery staple";

    public static string Email(string prefix) => $"{prefix}-{Guid.NewGuid():N}@qa.test";

    public static async Task<ApplicationUser> CreateAsync(WebApplicationFactory<Program> app, string email, string role, string? sellerId = null,
        bool twoFactor = false)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var r in new[] { "owner", "seller" })
            if (!await roles.RoleExistsAsync(r)) await roles.CreateAsync(new IdentityRole(r));
        var user = new ApplicationUser { UserName = email, Email = email, SellerId = sellerId, LockoutEnabled = true, EmailConfirmed = true };
        var res = await users.CreateAsync(user, Password);
        if (!res.Succeeded) throw new InvalidOperationException(string.Join("; ", res.Errors.Select(e => e.Description)));
        await users.AddToRoleAsync(user, role);
        if (twoFactor)
        {
            await users.ResetAuthenticatorKeyAsync(user);
            await users.SetTwoFactorEnabledAsync(user, true);
        }
        return user;
    }

    public static async Task<string> AuthenticatorKeyAsync(WebApplicationFactory<Program> app, string userId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return (await users.GetAuthenticatorKeyAsync((await users.FindByIdAsync(userId))!))!;
    }

    /// <summary>RFC 6238 TOTP (SHA-1, 30 s, 6 digits), what an authenticator app shows.</summary>
    public static string Totp(string base32Key, DateTimeOffset? at = null)
    {
        var key = Base32Decode(base32Key);
        var counter = (at ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds() / 30;
        var msg = BitConverter.GetBytes(counter);
        if (BitConverter.IsLittleEndian) Array.Reverse(msg);
        var hash = HMACSHA1.HashData(key, msg);
        var o = hash[^1] & 0x0f;
        var bin = ((hash[o] & 0x7f) << 24) | (hash[o + 1] << 16) | (hash[o + 2] << 8) | hash[o + 3];
        return (bin % 1_000_000).ToString("D6");
    }

    static byte[] Base32Decode(string s)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        s = s.TrimEnd('=').ToUpperInvariant().Replace(" ", "");
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in s)
        {
            buffer = (buffer << 5) | alphabet.IndexOf(c);
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }
        }
        return bytes.ToArray();
    }
}
