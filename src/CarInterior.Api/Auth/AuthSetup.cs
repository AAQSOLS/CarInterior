using System.Security.Claims;
using CarInterior.Domain.Identity;
using CarInterior.Infrastructure.Panel;
using CarInterior.Infrastructure.Persistence;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace CarInterior.Api.Auth;

public static class Roles
{
    public const string Owner = "owner";
    public const string Seller = "seller";
}

public static class Policies
{
    /// <summary>Owner role AND signed in with a second factor (TOTP or recovery code). Owner 2FA is mandatory (spec §6).</summary>
    public const string Owner = "owner";
    public const string Seller = "seller";
}

public static class PanelClaims
{
    public const string SellerId = "seller_id";
    /// <summary>Standard "authentication method reference"; Identity's security-stamp refresh preserves it.</summary>
    public const string Amr = "amr";
    public const string Mfa = "mfa";
}

public sealed class AuthOptions
{
    public const string Section = "Auth";
    public int LockoutMinutes { get; set; } = 15;
    public int MaxFailedAttempts { get; set; } = 5;
    public int SessionHours { get; set; } = 12;
    /// <summary>true = the sign-in survives closing the browser (a persistent cookie) for SessionHours, renewed on each visit.</summary>
    public bool RememberSignIn { get; set; }
    /// <summary>How quickly a disabled user / changed password ends existing sessions.</summary>
    public int SecurityStampMinutes { get; set; } = 5;
    public int InviteDays { get; set; } = 3;
    /// <summary>Where data-protection keys live (cookies + invite tokens survive restarts). Empty = %ProgramData%\CarInterior\keys.</summary>
    public string KeysDirectory { get; set; } = "";
    public string PanelUrl { get; set; } = "https://panel.carinterior.pk/panel/";
    public string TotpIssuer { get; set; } = "CarInterior.pk";
}

/// <summary>Adds seller_id to the cookie principal so every seller query is scoped server-side.</summary>
public sealed class PanelClaimsFactory(UserManager<ApplicationUser> users, RoleManager<IdentityRole> roles, IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<ApplicationUser, IdentityRole>(users, roles, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(ApplicationUser user)
    {
        var id = await base.GenerateClaimsAsync(user);
        if (!string.IsNullOrEmpty(user.SellerId)) id.AddClaim(new Claim(PanelClaims.SellerId, user.SellerId));
        return id;
    }
}

public static class AuthSetup
{
    public const string CookieName = "ci_panel";
    public const string CsrfHeader = "X-CSRF-TOKEN";

    public static WebApplicationBuilder AddCarInteriorAuth(this WebApplicationBuilder builder)
    {
        var services = builder.Services;
        var cfg = builder.Configuration.GetSection(AuthOptions.Section).Get<AuthOptions>() ?? new AuthOptions();
        services.Configure<AuthOptions>(builder.Configuration.GetSection(AuthOptions.Section));
        var isDev = builder.Environment.IsDevelopment();

        services.AddIdentityCore<ApplicationUser>(o =>
            {
                o.User.RequireUniqueEmail = true;
                o.Password.RequiredLength = 12;
                o.Password.RequireNonAlphanumeric = false;
                o.Password.RequireUppercase = false;
                o.Password.RequireLowercase = false;
                o.Password.RequireDigit = false;
                o.Password.RequiredUniqueChars = 5;
                // Per ACCOUNT lockout (replaces MP-009/026); Cloudflare rate-limits /auth/* per IP on top.
                o.Lockout.AllowedForNewUsers = true;
                o.Lockout.MaxFailedAccessAttempts = cfg.MaxFailedAttempts;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(cfg.LockoutMinutes);
                o.SignIn.RequireConfirmedAccount = false;
            })
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<AppDbContext>()
            .AddSignInManager()
            .AddDefaultTokenProviders()
            .AddClaimsPrincipalFactory<PanelClaimsFactory>();

        services.Configure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = TimeSpan.FromDays(cfg.InviteDays));
        services.Configure<SecurityStampValidatorOptions>(o =>
        {
            o.ValidationInterval = TimeSpan.FromMinutes(cfg.SecurityStampMinutes);
            // The periodic stamp check rebuilds the principal from the DB and would drop "amr=mfa", silently
            // locking the owner out of owner screens after a few minutes. Carry the second-factor proof across.
            o.OnRefreshingPrincipal = ctx =>
            {
                var amr = ctx.CurrentPrincipal?.FindFirst(PanelClaims.Amr);
                if (amr != null && ctx.NewPrincipal?.Identity is ClaimsIdentity id && !id.HasClaim(PanelClaims.Amr, amr.Value))
                    id.AddClaim(new Claim(PanelClaims.Amr, amr.Value));
                return Task.CompletedTask;
            };
        });

        var dp = services.AddDataProtection().SetApplicationName("CarInterior");
        if (!isDev && !builder.Environment.IsEnvironment("Testing"))
        {
            var dir = string.IsNullOrWhiteSpace(cfg.KeysDirectory)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "CarInterior", "keys")
                : Environment.ExpandEnvironmentVariables(cfg.KeysDirectory);
            Directory.CreateDirectory(dir);
            dp.PersistKeysToFileSystem(new DirectoryInfo(dir));
            if (OperatingSystem.IsWindows()) dp.ProtectKeysWithDpapi(protectToLocalMachine: true);
        }

        services.AddAuthentication(IdentityConstants.ApplicationScheme)
            .AddCookie(IdentityConstants.ApplicationScheme, o =>
            {
                o.Cookie.Name = CookieName;
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = SameSiteMode.Strict;
                // Behind Cloudflare Tunnel Kestrel sees http, so force Secure outside Development.
                o.Cookie.SecurePolicy = isDev ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
                o.ExpireTimeSpan = TimeSpan.FromHours(cfg.SessionHours);
                o.SlidingExpiration = true;
                o.Events = new CookieAuthenticationEvents
                {
                    OnValidatePrincipal = SecurityStampValidator.ValidatePrincipalAsync,
                    OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; },
                    OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; },
                };
            })
            // SignInManager.SignOutAsync also signs out these schemes, so they must exist (unused otherwise).
            .AddCookie(IdentityConstants.ExternalScheme)
            .AddCookie(IdentityConstants.TwoFactorUserIdScheme)
            .AddCookie(IdentityConstants.TwoFactorRememberMeScheme);

        services.AddAuthorizationBuilder()
            .AddPolicy(Policies.Owner, p => p.RequireAuthenticatedUser().RequireRole(Roles.Owner).RequireClaim(PanelClaims.Amr, PanelClaims.Mfa))
            .AddPolicy(Policies.Seller, p => p.RequireAuthenticatedUser().RequireRole(Roles.Seller).RequireClaim(PanelClaims.SellerId));

        services.AddAntiforgery(o =>
        {
            o.HeaderName = CsrfHeader;
            o.Cookie.Name = "ci_csrf";
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = isDev ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        });

        services.AddScoped<SubOrderStatusService>();
        services.AddScoped<ApplicationDecisionService>();
        return builder;
    }

    /// <summary>Endpoint filter: every state-changing panel call must carry the antiforgery header (spec §6).</summary>
    public static async ValueTask<object?> RequireCsrf(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var af = ctx.HttpContext.RequestServices.GetRequiredService<IAntiforgery>();
        try
        {
            await af.ValidateRequestAsync(ctx.HttpContext);
        }
        catch (AntiforgeryValidationException)
        {
            return Results.Json(new { ok = false, error = "csrf_failed" }, statusCode: 400);
        }
        return await next(ctx);
    }

    public static Actor ActorOf(ClaimsPrincipal user) => new(
        user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "?",
        user.IsInRole(Roles.Owner) ? Roles.Owner : Roles.Seller,
        user.FindFirstValue(PanelClaims.SellerId));

    public static async Task EnsureRolesAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var r in new[] { Roles.Owner, Roles.Seller })
            if (!await roles.RoleExistsAsync(r)) await roles.CreateAsync(new IdentityRole(r));
    }
}
