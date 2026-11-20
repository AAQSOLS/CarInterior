using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json.Serialization;
using CarInterior.Api.Web;
using CarInterior.Domain.Identity;
using CarInterior.Infrastructure.Common;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace CarInterior.Api.Auth;

public static class AuthEndpoints
{
    public sealed class LoginRequest
    {
        [JsonPropertyName("email")] public string? Email { get; set; }
        [JsonPropertyName("password")] public string? Password { get; set; }
        [JsonPropertyName("code")] public string? Code { get; set; }
        [JsonPropertyName("recovery_code")] public string? RecoveryCode { get; set; }
    }

    public sealed class CodeRequest
    {
        [JsonPropertyName("code")] public string? Code { get; set; }
    }

    public sealed class InviteAcceptRequest
    {
        [JsonPropertyName("user_id")] public string? UserId { get; set; }
        [JsonPropertyName("token")] public string? Token { get; set; }
        [JsonPropertyName("password")] public string? Password { get; set; }
    }

    public sealed class PasswordChangeRequest
    {
        [JsonPropertyName("current_password")] public string? Current { get; set; }
        [JsonPropertyName("new_password")] public string? New { get; set; }
    }

    static IResult Fail(int status, string error, object? extra = null) =>
        Results.Json(extra == null ? new { ok = false, error } : new { ok = false, error, detail = extra }, statusCode: status);

    public static object Me(ClaimsPrincipal user, ApplicationUser? entity) => new
    {
        ok = true,
        authenticated = user.Identity?.IsAuthenticated == true,
        user_id = user.FindFirstValue(ClaimTypes.NameIdentifier),
        email = entity?.Email ?? user.FindFirstValue(ClaimTypes.Email) ?? user.Identity?.Name,
        role = user.IsInRole(Roles.Owner) ? Roles.Owner : user.IsInRole(Roles.Seller) ? Roles.Seller : null,
        seller_id = user.FindFirstValue(PanelClaims.SellerId),
        mfa = user.HasClaim(PanelClaims.Amr, PanelClaims.Mfa),
        two_factor_enabled = entity?.TwoFactorEnabled ?? false,
        needs_2fa_setup = user.IsInRole(Roles.Owner) && entity is { TwoFactorEnabled: false },
    };

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/auth");

        // SPA calls this on load and after login/logout; the token is bound to the current user.
        g.MapGet("/csrf", (HttpContext ctx, IAntiforgery af) =>
        {
            var tokens = af.GetAndStoreTokens(ctx);
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.Json(new { ok = true, token = tokens.RequestToken, header = AuthSetup.CsrfHeader });
        });

        g.MapGet("/me", async (HttpContext ctx, UserManager<ApplicationUser> users) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            if (ctx.User.Identity?.IsAuthenticated != true) return Results.Json(new { ok = true, authenticated = false });
            return Results.Json(Me(ctx.User, await users.GetUserAsync(ctx.User)));
        });

        g.MapPost("/login", async (HttpContext ctx, UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn, ILoggerFactory lf, CancellationToken ct) =>
        {
            var log = lf.CreateLogger("CarInterior.Auth");
            var body = await JsonBody.ReadAsync<LoginRequest>(ctx.Request, 4096, ct);
            if (!body.Ok) return Fail(400, "invalid_request");
            var req = body.Value!;
            var email = (req.Email ?? "").Trim();
            var user = email.Length == 0 ? null : await users.FindByEmailAsync(email);
            if (user == null || string.IsNullOrEmpty(req.Password))
            {
                // Same answer for unknown email and wrong password (no account enumeration).
                await Task.Delay(Random.Shared.Next(150, 400), ct);
                return Fail(401, "invalid_login");
            }

            var pw = await signIn.CheckPasswordSignInAsync(user, req.Password, lockoutOnFailure: true);
            if (pw.IsLockedOut) return Fail(429, "locked_out");
            if (!pw.Succeeded)
            {
                log.LogInformation("Failed panel login for user {UserId}", user.Id);
                return Fail(401, "invalid_login");
            }

            var mfa = false;
            if (user.TwoFactorEnabled)
            {
                var code = new string((req.Code ?? "").Where(char.IsAsciiDigit).ToArray());
                var recovery = (req.RecoveryCode ?? "").Replace(" ", "").Trim();
                if (code.Length == 0 && recovery.Length == 0) return Results.Json(new { ok = false, error = "code_required", needs_code = true }, statusCode: 401);

                var valid = code.Length > 0
                    ? await users.VerifyTwoFactorTokenAsync(user, TokenOptions.DefaultAuthenticatorProvider, code)
                    : (await users.RedeemTwoFactorRecoveryCodeAsync(user, recovery)).Succeeded;
                if (!valid)
                {
                    await users.AccessFailedAsync(user); // wrong codes count towards the account lockout too
                    return await users.IsLockedOutAsync(user) ? Fail(429, "locked_out") : Fail(401, "invalid_code");
                }
                await users.ResetAccessFailedCountAsync(user);
                mfa = true;
            }

            var claims = mfa ? new[] { new Claim(PanelClaims.Amr, PanelClaims.Mfa) } : [];
            await signIn.SignInWithClaimsAsync(user, isPersistent: false, claims);
            log.LogInformation("Panel login {UserId} (mfa={Mfa})", user.Id, mfa);
            var principal = await signIn.CreateUserPrincipalAsync(user);
            if (mfa) ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(PanelClaims.Amr, PanelClaims.Mfa));
            return Results.Json(Me(principal, user));
        }).AddEndpointFilter(AuthSetup.RequireCsrf).RequireRateLimiting(WebSetup.OrdersLimiter);

        g.MapPost("/logout", async (SignInManager<ApplicationUser> signIn) =>
        {
            await signIn.SignOutAsync();
            return Results.Json(new { ok = true });
        }).AddEndpointFilter(AuthSetup.RequireCsrf);

        // ---- owner 2FA enrolment (allowed before 2FA is on; only for the signed-in user themself)

        g.MapPost("/2fa/setup", async (HttpContext ctx, UserManager<ApplicationUser> users, IOptions<AuthOptions> opt) =>
        {
            var user = await users.GetUserAsync(ctx.User);
            if (user == null) return Results.Unauthorized();
            // Once 2FA is on, re-keying needs a session that already passed 2FA.
            if (user.TwoFactorEnabled && !ctx.User.HasClaim(PanelClaims.Amr, PanelClaims.Mfa)) return Fail(403, "mfa_required");
            await users.ResetAuthenticatorKeyAsync(user);
            var key = await users.GetAuthenticatorKeyAsync(user) ?? "";
            var issuer = UrlEncoder.Default.Encode(opt.Value.TotpIssuer);
            var account = UrlEncoder.Default.Encode(user.Email ?? user.UserName ?? "user");
            var uri = $"otpauth://totp/{issuer}:{account}?secret={key}&issuer={issuer}&digits=6";
            return Results.Json(new { ok = true, shared_key = key, otpauth_uri = uri });
        }).RequireAuthorization().AddEndpointFilter(AuthSetup.RequireCsrf);

        g.MapPost("/2fa/enable", async (HttpContext ctx, UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn, CancellationToken ct) =>
        {
            var user = await users.GetUserAsync(ctx.User);
            if (user == null) return Results.Unauthorized();
            var body = await JsonBody.ReadAsync<CodeRequest>(ctx.Request, 1024, ct);
            var code = new string((body.Value?.Code ?? "").Where(char.IsAsciiDigit).ToArray());
            if (code.Length == 0 || !await users.VerifyTwoFactorTokenAsync(user, TokenOptions.DefaultAuthenticatorProvider, code))
            {
                await users.AccessFailedAsync(user);
                return Fail(400, "invalid_code");
            }
            await users.SetTwoFactorEnabledAsync(user, true);
            var recovery = await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 8) ?? [];
            await signIn.SignInWithClaimsAsync(user, isPersistent: false, [new Claim(PanelClaims.Amr, PanelClaims.Mfa)]);
            return Results.Json(new { ok = true, recovery_codes = recovery });
        }).RequireAuthorization().AddEndpointFilter(AuthSetup.RequireCsrf);

        // ---- invites (owner creates the user; the link sets the password) and password change

        g.MapPost("/invite/accept", async (HttpContext ctx, UserManager<ApplicationUser> users, CancellationToken ct) =>
        {
            var body = await JsonBody.ReadAsync<InviteAcceptRequest>(ctx.Request, 4096, ct);
            var req = body.Value;
            var user = string.IsNullOrEmpty(req?.UserId) ? null : await users.FindByIdAsync(req.UserId);
            if (user == null || string.IsNullOrEmpty(req!.Token) || string.IsNullOrEmpty(req.Password)) return Fail(400, "invalid_or_expired_link");
            var res = await users.ResetPasswordAsync(user, req.Token, req.Password);
            if (!res.Succeeded)
            {
                var weak = res.Errors.Where(e => e.Code.StartsWith("Password", StringComparison.Ordinal)).Select(e => e.Description).ToList();
                return weak.Count > 0 ? Fail(400, "weak_password", weak) : Fail(400, "invalid_or_expired_link");
            }
            user.EmailConfirmed = true;
            await users.UpdateAsync(user);
            return Results.Json(new { ok = true });
        }).AddEndpointFilter(AuthSetup.RequireCsrf).RequireRateLimiting(WebSetup.OrdersLimiter);

        g.MapPost("/password", async (HttpContext ctx, UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn, CancellationToken ct) =>
        {
            var user = await users.GetUserAsync(ctx.User);
            if (user == null) return Results.Unauthorized();
            var body = await JsonBody.ReadAsync<PasswordChangeRequest>(ctx.Request, 4096, ct);
            var req = body.Value;
            if (req == null || string.IsNullOrEmpty(req.Current) || string.IsNullOrEmpty(req.New)) return Fail(400, "invalid_request");
            var res = await users.ChangePasswordAsync(user, req.Current, req.New);
            if (!res.Succeeded) return Fail(400, "password_change_failed", res.Errors.Select(e => e.Description).ToList());
            var mfa = ctx.User.HasClaim(PanelClaims.Amr, PanelClaims.Mfa);
            await signIn.SignInWithClaimsAsync(user, false, mfa ? [new Claim(PanelClaims.Amr, PanelClaims.Mfa)] : []);
            return Results.Json(new { ok = true });
        }).RequireAuthorization().AddEndpointFilter(AuthSetup.RequireCsrf);

        return app;
    }

    /// <summary>Invite / reset link for a user (owner sends it by WhatsApp; nothing secret is logged).</summary>
    public static async Task<string> InviteLinkAsync(UserManager<ApplicationUser> users, ApplicationUser user, AuthOptions opt)
    {
        var token = await users.GeneratePasswordResetTokenAsync(user);
        // Hash routing: the token stays in the fragment, so it never reaches server logs or Referer headers.
        return opt.PanelUrl.TrimEnd('/') + "/#/invite?uid=" + Uri.EscapeDataString(user.Id) + "&token=" + Uri.EscapeDataString(token);
    }

    public static string Mask(string? email) => TextClean.Line(email, 120) is var e && e.Contains('@') ? e[0] + "***" + e[e.IndexOf('@')..] : "***";
}
