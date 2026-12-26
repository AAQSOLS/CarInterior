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

    // Identity's own UserStore keeps the active authenticator key as this token; a pending key sits next to it.
    const string IdentityStoreProvider = "[AspNetUserStore]";
    const string AuthenticatorKeyName = "AuthenticatorKey";
    const string PendingKeyProvider = "[CarInterior]";
    const string PendingKeyName = "PendingAuthenticatorKey";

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

        g.MapPost("/login", async (HttpContext ctx, UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn, ILoggerFactory lf, IOptions<AuthOptions> opt, CancellationToken ct) =>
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

            // Accounts with 2FA: a wrong password does NOT count towards the lockout, so nobody can lock the owner out
            // by spamming bad passwords (the password alone can't sign in anyway: the code is still required, and wrong
            // codes DO count). Accounts without 2FA (shops) keep the 5-tries / 15-minute lockout.
            var pw = await signIn.CheckPasswordSignInAsync(user, req.Password, lockoutOnFailure: !user.TwoFactorEnabled);
            if (pw.IsLockedOut || !pw.Succeeded)
            {
                // Locked and wrong-password give the SAME answer, so a lockout never confirms that an account exists.
                log.LogInformation("Failed panel login for user {UserId} (locked={Locked})", user.Id, pw.IsLockedOut);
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
                    await users.AccessFailedAsync(user); // wrong codes count towards the account lockout
                    return Fail(401, "invalid_code");
                }
                await users.ResetAccessFailedCountAsync(user);
                mfa = true;
            }

            var claims = mfa ? new[] { new Claim(PanelClaims.Amr, PanelClaims.Mfa) } : [];
            await signIn.SignInWithClaimsAsync(user, isPersistent: opt.Value.RememberSignIn, claims);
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
            // The new key is only stored as "pending"; the current authenticator keeps working (and the session and
            // security stamp stay as they are) until /2fa/enable confirms a code from the new one. Safe phone switch.
            var key = Totp.NewKey();
            await users.SetAuthenticationTokenAsync(user, PendingKeyProvider, PendingKeyName, key);
            var issuer = UrlEncoder.Default.Encode(opt.Value.TotpIssuer);
            var account = UrlEncoder.Default.Encode(user.Email ?? user.UserName ?? "user");
            var uri = $"otpauth://totp/{issuer}:{account}?secret={key}&issuer={issuer}&digits=6";
            return Results.Json(new { ok = true, shared_key = key, otpauth_uri = uri });
        }).RequireAuthorization().AddEndpointFilter(AuthSetup.RequireCsrf);

        g.MapPost("/2fa/enable", async (HttpContext ctx, UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn, IOptions<AuthOptions> opt, CancellationToken ct) =>
        {
            var user = await users.GetUserAsync(ctx.User);
            if (user == null) return Results.Unauthorized();
            if (user.TwoFactorEnabled && !ctx.User.HasClaim(PanelClaims.Amr, PanelClaims.Mfa)) return Fail(403, "mfa_required");
            if (await users.IsLockedOutAsync(user)) return Fail(429, "locked_out");
            var pending = await users.GetAuthenticationTokenAsync(user, PendingKeyProvider, PendingKeyName);
            if (string.IsNullOrEmpty(pending)) return Fail(400, "setup_first");
            var body = await JsonBody.ReadAsync<CodeRequest>(ctx.Request, 1024, ct);
            var code = new string((body.Value?.Code ?? "").Where(char.IsAsciiDigit).ToArray());
            if (!Totp.Verify(pending, code, DateTimeOffset.UtcNow))
            {
                await users.AccessFailedAsync(user);
                return Fail(400, "invalid_code");
            }
            // Promote the confirmed key to the active authenticator key (the slot Identity's own store uses).
            await users.SetAuthenticationTokenAsync(user, IdentityStoreProvider, AuthenticatorKeyName, pending);
            await users.RemoveAuthenticationTokenAsync(user, PendingKeyProvider, PendingKeyName);
            await users.ResetAccessFailedCountAsync(user);
            await users.SetTwoFactorEnabledAsync(user, true); // also rotates the security stamp: other sessions end
            var recovery = await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 8) ?? [];
            await signIn.SignInWithClaimsAsync(user, isPersistent: opt.Value.RememberSignIn, [new Claim(PanelClaims.Amr, PanelClaims.Mfa)]);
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
            if (await users.IsLockedOutAsync(user)) return Fail(429, "locked_out");
            if (!await users.CheckPasswordAsync(user, req.Current))
            {
                await users.AccessFailedAsync(user); // a stolen session can't brute-force the real password here
                return Fail(400, "password_change_failed", new[] { "The current password is wrong." });
            }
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
