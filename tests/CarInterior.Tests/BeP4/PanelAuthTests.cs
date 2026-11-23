using System.Net;
using System.Text.Json;
using CarInterior.Domain.Entities;
using CarInterior.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using static CarInterior.Tests.Infrastructure.PanelClient;

namespace CarInterior.Tests.BeP4;

/// <summary>BE-P4 acceptance: cross-seller attempts all 403/404, lockout, CSRF, owner 2FA, atomic approval, invites.</summary>
[Collection(DbCollection.Name)]
public class PanelAuthTests(PostgresFixture pg) : IAsyncLifetime
{
    const string SellerA = "S001";
    const string SellerB = "S8QB";
    string _subA = "", _subB = "", _orderB = "";

    public async Task InitializeAsync()
    {
        if (!pg.IsReady) return;
        await TestApi.EnsureCatalogAsync(pg);
        await using var db = TestApi.Db(pg);
        if (await db.Sellers.FindAsync(SellerB) == null)
        {
            db.Sellers.Add(new Seller { Id = SellerB, Name = "QA Shop B", Slug = "qa-shop-b", City = "Karachi", Status = "active", CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }
        var sku = (await db.Products.AsNoTracking().FirstAsync(p => p.Active)).Sku;
        (_, _subA) = await SeedAsync(db, SellerA, sku, "Customer A");
        (_orderB, _subB) = await SeedAsync(db, SellerB, sku, "Customer B");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    static async Task<(string, string)> SeedAsync(CarInterior.Infrastructure.Persistence.AppDbContext db, string seller, string sku, string name)
    {
        var id = "CIPK-QA4-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        var o = new Order
        {
            Id = id, IdempotencyKey = "qa4|" + id, CustomerName = name, CustomerPhone = "03001112233", City = "Lahore", Address = "Street 1",
            Subtotal = 1000, DeliveryTotal = 250, Total = 1250, CreatedAt = DateTimeOffset.UtcNow,
        };
        var s = new SubOrder { Id = id + "-" + seller, SellerId = seller, Subtotal = 1000, Shipping = 250, Total = 1250 };
        s.Items.Add(new OrderItem { Sku = sku, Name = "QA item", Qty = 1, UnitPrice = 1000, LineTotal = 1000 });
        o.SubOrders.Add(s);
        db.Orders.Add(o);
        await db.SaveChangesAsync();
        return (id, s.Id);
    }

    void Ready() => Skip.IfNot(pg.IsReady, pg.SkipReason ?? "PostgreSQL not available");

    static WebApplicationFactory<Program> App(PostgresFixture pg, IDictionary<string, string?>? extra = null) => TestApi.Create(pg, extra);

    async Task<PanelClient> OwnerAsync(WebApplicationFactory<Program> app)
    {
        var email = PanelUsers.Email("owner");
        var owner = await PanelUsers.CreateAsync(app, email, "owner", twoFactor: true);
        var key = await PanelUsers.AuthenticatorKeyAsync(app, owner.Id);
        var c = For(app);
        var res = await c.LoginAsync(email, PanelUsers.Password, PanelUsers.Totp(key));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return c;
    }

    async Task<PanelClient> SellerAsync(WebApplicationFactory<Program> app, string sellerId)
    {
        var email = PanelUsers.Email("seller");
        await PanelUsers.CreateAsync(app, email, "seller", sellerId);
        var c = For(app);
        Assert.Equal(HttpStatusCode.OK, (await c.LoginAsync(email, PanelUsers.Password)).StatusCode);
        return c;
    }

    // ------------------------------------------------------------------ anonymous + login

    [SkippableFact]
    public async Task Anonymous_requests_are_rejected()
    {
        Ready();
        await using var app = App(pg);
        var c = For(app);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/v1/owner/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/v1/seller/orders")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/v1/owner/orders.csv")).StatusCode);
        Assert.False((await Json(await c.GetAsync("/api/v1/auth/me"))).GetProperty("authenticated").GetBoolean());
    }

    [SkippableFact]
    public async Task Wrong_passwords_lock_the_account_for_15_minutes_and_unknown_emails_look_the_same()
    {
        Ready();
        await using var app = App(pg);
        var email = PanelUsers.Email("lock");
        await PanelUsers.CreateAsync(app, email, "seller", SellerA);
        var c = For(app);

        var unknown = await c.LoginAsync(PanelUsers.Email("nobody"), "whatever-password");
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal("invalid_login", (await Json(unknown)).GetProperty("error").GetString());

        for (var i = 1; i <= 4; i++)
        {
            var r = await c.LoginAsync(email, "wrong password " + i);
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
            Assert.Equal("invalid_login", (await Json(r)).GetProperty("error").GetString());
        }
        var fifth = await c.LoginAsync(email, "wrong password 5");
        Assert.Equal(HttpStatusCode.Unauthorized, fifth.StatusCode);

        // Locked: even the right password fails, with the SAME answer as a wrong one (a lockout reveals nothing).
        var correct = await c.LoginAsync(email, PanelUsers.Password);
        Assert.Equal(HttpStatusCode.Unauthorized, correct.StatusCode);
        Assert.Equal("invalid_login", (await Json(correct)).GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/v1/seller/orders")).StatusCode);
    }

    [SkippableFact]
    public async Task Owner_must_enrol_2fa_before_owner_screens_open_and_then_always_needs_a_code()
    {
        Ready();
        await using var app = App(pg);
        var email = PanelUsers.Email("newowner");
        var owner = await PanelUsers.CreateAsync(app, email, "owner");
        var c = For(app);

        var first = await Json(await c.LoginAsync(email, PanelUsers.Password));
        Assert.True(first.GetProperty("needs_2fa_setup").GetBoolean());
        Assert.False(first.GetProperty("mfa").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync("/api/v1/owner/dashboard")).StatusCode);

        var setup = await Json(await c.PostAsync("/api/v1/auth/2fa/setup"));
        var key = setup.GetProperty("shared_key").GetString()!;
        Assert.StartsWith("otpauth://totp/", setup.GetProperty("otpauth_uri").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsync("/api/v1/auth/2fa/enable", new { code = "000000" })).StatusCode);
        var enabled = await c.PostAsync("/api/v1/auth/2fa/enable", new { code = PanelUsers.Totp(key) });
        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
        var recovery = (await Json(enabled)).GetProperty("recovery_codes").EnumerateArray().Select(x => x.GetString()!).ToList();
        Assert.Equal(8, recovery.Count);
        await c.RefreshCsrfAsync();
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/v1/owner/dashboard")).StatusCode);

        // New session: password alone is not enough any more.
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsync("/api/v1/auth/logout")).StatusCode);
        var noCode = await c.LoginAsync(email, PanelUsers.Password);
        Assert.Equal(HttpStatusCode.Unauthorized, noCode.StatusCode);
        Assert.True((await Json(noCode)).GetProperty("needs_code").GetBoolean());
        Assert.Equal("invalid_code", (await Json(await c.LoginAsync(email, PanelUsers.Password, "123456"))).GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/v1/owner/dashboard")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await c.LoginAsync(email, PanelUsers.Password, PanelUsers.Totp(key))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/v1/owner/dashboard")).StatusCode);

        // Recovery code: works once.
        var c2 = For(app);
        Assert.Equal(HttpStatusCode.OK, (await c2.LoginAsync(email, PanelUsers.Password, recovery: recovery[0])).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c2.GetAsync("/api/v1/owner/dashboard")).StatusCode);
        var c3 = For(app);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c3.LoginAsync(email, PanelUsers.Password, recovery: recovery[0])).StatusCode);
    }

    [SkippableFact]
    public async Task Wrong_password_spam_cannot_lock_out_an_owner_with_2fa()
    {
        Ready();
        await using var app = App(pg);
        var email = PanelUsers.Email("dosowner");
        var owner = await PanelUsers.CreateAsync(app, email, "owner", twoFactor: true);
        var key = await PanelUsers.AuthenticatorKeyAsync(app, owner.Id);
        var attacker = For(app);
        for (var i = 0; i < 12; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await attacker.LoginAsync(email, "guess " + i)).StatusCode);

        var real = For(app);
        Assert.Equal(HttpStatusCode.OK, (await real.LoginAsync(email, PanelUsers.Password, PanelUsers.Totp(key))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await real.GetAsync("/api/v1/owner/dashboard")).StatusCode);
    }

    [SkippableFact]
    public async Task Switching_phones_keeps_the_old_authenticator_until_the_new_one_is_confirmed()
    {
        Ready();
        await using var app = App(pg, new Dictionary<string, string?> { ["Auth:SecurityStampMinutes"] = "0" });
        var email = PanelUsers.Email("rekey");
        var owner = await PanelUsers.CreateAsync(app, email, "owner", twoFactor: true);
        var oldKey = await PanelUsers.AuthenticatorKeyAsync(app, owner.Id);
        var c = For(app);
        Assert.Equal(HttpStatusCode.OK, (await c.LoginAsync(email, PanelUsers.Password, PanelUsers.Totp(oldKey))).StatusCode);

        var setup = await Json(await c.PostAsync("/api/v1/auth/2fa/setup"));
        var newKey = setup.GetProperty("shared_key").GetString()!;
        Assert.NotEqual(oldKey, newKey);
        // Setup alone changes nothing: this session still works and the OLD phone still signs in.
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/v1/owner/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await For(app).LoginAsync(email, PanelUsers.Password, PanelUsers.Totp(oldKey))).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsync("/api/v1/auth/2fa/enable", new { code = PanelUsers.Totp(oldKey) })).StatusCode);
        var enabled = await c.PostAsync("/api/v1/auth/2fa/enable", new { code = PanelUsers.Totp(newKey) });
        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
        await c.RefreshCsrfAsync();
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/v1/owner/dashboard")).StatusCode);

        // Now only the new phone works.
        Assert.Equal(HttpStatusCode.Unauthorized, (await For(app).LoginAsync(email, PanelUsers.Password, PanelUsers.Totp(oldKey))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await For(app).LoginAsync(email, PanelUsers.Password, PanelUsers.Totp(newKey))).StatusCode);
        Assert.Equal(newKey, await PanelUsers.AuthenticatorKeyAsync(app, owner.Id));
    }

    [SkippableFact]
    public async Task Wrong_current_password_on_change_counts_towards_lockout()
    {
        Ready();
        await using var app = App(pg);
        var email = PanelUsers.Email("pwchange");
        await PanelUsers.CreateAsync(app, email, "seller", SellerA);
        var c = For(app);
        Assert.Equal(HttpStatusCode.OK, (await c.LoginAsync(email, PanelUsers.Password)).StatusCode);
        for (var i = 0; i < 5; i++)
            await c.PostAsync("/api/v1/auth/password", new { current_password = "nope " + i, new_password = "another long password 123" });
        var locked = await c.PostAsync("/api/v1/auth/password", new { current_password = PanelUsers.Password, new_password = "another long password 123" });
        Assert.Equal((HttpStatusCode)429, locked.StatusCode);
    }

    [SkippableFact]
    public async Task Mutations_without_the_csrf_header_are_refused()
    {
        Ready();
        await using var app = App(pg);
        var owner = await OwnerAsync(app);
        var res = await owner.PostAsync($"/api/v1/owner/sub-orders/{_subA}/status", new { status = "confirmed" }, withCsrf: false);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("csrf_failed", (await Json(res)).GetProperty("error").GetString());

        var anon = For(app);
        var login = await anon.PostAsync("/api/v1/auth/login", new { email = "x@qa.test", password = "y" }, withCsrf: false);
        Assert.Equal("csrf_failed", (await Json(login)).GetProperty("error").GetString());

        await using var db = TestApi.Db(pg);
        Assert.Equal("new", (await db.SubOrders.AsNoTracking().SingleAsync(s => s.Id == _subA)).Status);
    }

    // ------------------------------------------------------------------ seller isolation

    [SkippableFact]
    public async Task Seller_sees_and_changes_only_their_own_sub_orders()
    {
        Ready();
        await using var app = App(pg);
        var a = await SellerAsync(app, SellerA);

        var list = await Json(await a.GetAsync("/api/v1/seller/orders?seller_id=" + SellerB));
        var ids = list.GetProperty("orders").EnumerateArray().Select(o => o.GetProperty("id").GetString()).ToList();
        Assert.Contains(_subA, ids);
        Assert.DoesNotContain(_subB, ids);
        Assert.All(ids, id => Assert.EndsWith("-" + SellerA, id));

        Assert.Equal(HttpStatusCode.OK, (await a.GetAsync($"/api/v1/seller/orders/{_subA}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync($"/api/v1/seller/orders/{_subB}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.PostAsync($"/api/v1/seller/orders/{_subB}/status", new { status = "confirmed" })).StatusCode);

        var interest = await Json(await a.GetAsync("/api/v1/seller/interest?days=30"));
        Assert.All(interest.GetProperty("rows").EnumerateArray(), r => Assert.Equal(SellerA, r.GetProperty("seller_id").GetString()));

        foreach (var path in new[] { "/api/v1/owner/dashboard", "/api/v1/owner/orders", $"/api/v1/owner/orders/{_orderB}", "/api/v1/owner/orders.csv", "/api/v1/owner/sellers" })
            Assert.Equal(HttpStatusCode.Forbidden, (await a.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await a.PostAsync($"/api/v1/owner/sub-orders/{_subB}/status", new { status = "cancelled", reason = "x" })).StatusCode);

        await using var db = TestApi.Db(pg);
        Assert.Equal("new", (await db.SubOrders.AsNoTracking().SingleAsync(s => s.Id == _subB)).Status);
    }

    [SkippableFact]
    public async Task Seller_status_flow_is_enforced_and_audited()
    {
        Ready();
        await using var app = App(pg);
        var a = await SellerAsync(app, SellerA);
        string Err(JsonElement j) => j.GetProperty("error").GetString()!;

        Assert.Equal("Can't change new to dispatched", Err(await Json(await a.PostAsync($"/api/v1/seller/orders/{_subA}/status", new { status = "dispatched" }))));
        Assert.Equal("A reason is required", Err(await Json(await a.PostAsync($"/api/v1/seller/orders/{_subA}/status", new { status = "cancelled" }))));
        Assert.Equal("Invalid status", Err(await Json(await a.PostAsync($"/api/v1/seller/orders/{_subA}/status", new { status = "paid" }))));

        foreach (var s in new[] { "confirmed", "dispatched", "delivered" })
            Assert.Equal(HttpStatusCode.OK, (await a.PostAsync($"/api/v1/seller/orders/{_subA}/status", new { status = s })).StatusCode);
        Assert.Equal("Can't change delivered to cancelled",
            Err(await Json(await a.PostAsync($"/api/v1/seller/orders/{_subA}/status", new { status = "cancelled", reason = "x" }))));

        var detail = await Json(await a.GetAsync($"/api/v1/seller/orders/{_subA}"));
        Assert.Equal("delivered", detail.GetProperty("order").GetProperty("status").GetString());
        Assert.Equal(3, detail.GetProperty("history").GetArrayLength());

        await using var db = TestApi.Db(pg);
        var sub = await db.SubOrders.AsNoTracking().SingleAsync(s => s.Id == _subA);
        Assert.NotNull(sub.DeliveredAt);
        var audit = await db.AuditLog.AsNoTracking().Where(x => x.EntityId == _subA).ToListAsync();
        Assert.Equal(3, audit.Count);
        Assert.All(audit, x => Assert.StartsWith("seller:", x.Who));
        Assert.All(audit, x => Assert.DoesNotContain("0300", (x.AfterJson ?? "") + (x.BeforeJson ?? "")));
    }

    [SkippableFact]
    public async Task Owner_sees_all_sellers_and_can_set_any_status()
    {
        Ready();
        await using var app = App(pg);
        var owner = await OwnerAsync(app);
        var orders = await Json(await owner.GetAsync("/api/v1/owner/orders?q=CIPK-QA4"));
        var subs = orders.GetProperty("orders").EnumerateArray().SelectMany(o => o.GetProperty("sub_orders").EnumerateArray())
            .Select(s => s.GetProperty("id").GetString()).ToList();
        Assert.Contains(_subA, subs);
        Assert.Contains(_subB, subs);

        var res = await owner.PostAsync($"/api/v1/owner/sub-orders/{_subB}/status", new { status = "delivered" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var detail = await Json(await owner.GetAsync($"/api/v1/owner/orders/{_orderB}"));
        Assert.Equal("delivered", detail.GetProperty("order").GetProperty("sub_orders")[0].GetProperty("status").GetString());
    }

    // ------------------------------------------------------------------ applications (MP-011)

    [SkippableFact]
    public async Task Approving_an_application_is_atomic_under_double_clicks()
    {
        Ready();
        long appId;
        var shop = "QA Double Click Motors " + Guid.NewGuid().ToString("N")[..6]; // unique: safe on a re-used test DB
        await using (var db = TestApi.Db(pg))
        {
            var a = new SellerApplication
            {
                ShopName = shop, ContactPerson = "QA", Phone = "03211234567", City = "Multan", Area = "Cantt",
                Categories = "LED", Consent = true, CreatedAt = DateTimeOffset.UtcNow,
            };
            db.SellerApplications.Add(a);
            await db.SaveChangesAsync();
            appId = a.Id;
        }
        await using var app = App(pg);
        var owner = await OwnerAsync(app);
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => owner.PostAsync($"/api/v1/owner/applications/{appId}/approve")));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Equal(5, results.Count(r => r.StatusCode == HttpStatusCode.Conflict));

        await using (var db = TestApi.Db(pg))
        {
            var created = await db.Sellers.AsNoTracking().Where(s => s.Name == shop).ToListAsync();
            var seller = Assert.Single(created);
            Assert.Equal("923211234567", seller.WhatsappE164);
            Assert.Equal("approved", (await db.SellerApplications.AsNoTracking().SingleAsync(x => x.Id == appId)).Status);
        }
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/v1/owner/applications/{appId}/reject", new { reason = "late" })).StatusCode);
    }

    // ------------------------------------------------------------------ invites, disable

    [SkippableFact]
    public async Task Invite_link_sets_password_and_disable_ends_the_session()
    {
        Ready();
        await using var app = App(pg, new Dictionary<string, string?> { ["Auth:SecurityStampMinutes"] = "0" });
        var owner = await OwnerAsync(app);
        var email = PanelUsers.Email("invited");
        var invite = await owner.PostAsync($"/api/v1/owner/sellers/{SellerA}/users", new { email });
        Assert.Equal(HttpStatusCode.OK, invite.StatusCode);
        var j = await Json(invite);
        var link = new Uri(j.GetProperty("invite_link").GetString()!);
        var query = System.Web.HttpUtility.ParseQueryString(link.Fragment[(link.Fragment.IndexOf('?') + 1)..]);
        var userId = query["uid"]!;
        var token = query["token"]!;
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/v1/owner/sellers/{SellerA}/users", new { email })).StatusCode);

        var shop = For(app);
        await shop.RefreshCsrfAsync();
        var weak = await shop.PostAsync("/api/v1/auth/invite/accept", new { user_id = userId, token, password = "short" });
        Assert.Equal("weak_password", (await Json(weak)).GetProperty("error").GetString());
        var forged = await shop.PostAsync("/api/v1/auth/invite/accept", new { user_id = userId, token = "forged", password = PanelUsers.Password });
        Assert.Equal("invalid_or_expired_link", (await Json(forged)).GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.OK, (await shop.PostAsync("/api/v1/auth/invite/accept", new { user_id = userId, token, password = PanelUsers.Password })).StatusCode);
        // Single use: the token is bound to the old security stamp.
        Assert.Equal(HttpStatusCode.BadRequest, (await shop.PostAsync("/api/v1/auth/invite/accept", new { user_id = userId, token, password = PanelUsers.Password + "x" })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await shop.LoginAsync(email, PanelUsers.Password)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await shop.GetAsync("/api/v1/seller/orders")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync($"/api/v1/owner/users/{userId}/disable")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await shop.GetAsync("/api/v1/seller/orders")).StatusCode); // existing session ended
        Assert.Equal(HttpStatusCode.Unauthorized, (await For(app).LoginAsync(email, PanelUsers.Password)).StatusCode);
    }

    // ------------------------------------------------------------------ CSV, notifications, panel hosting

    [SkippableFact]
    public async Task Csv_export_neutralises_spreadsheet_formulas()
    {
        Ready();
        await using (var db = TestApi.Db(pg))
            await db.Orders.Where(o => o.Id == _orderB).ExecuteUpdateAsync(u => u.SetProperty(o => o.CustomerName, "=HYPERLINK(\"http://evil\",\"x\")"));
        await using var app = App(pg);
        var owner = await OwnerAsync(app);
        var res = await owner.GetAsync("/api/v1/owner/orders.csv?q=" + _orderB);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.StartsWith("text/csv", res.Content.Headers.ContentType!.ToString());
        var csv = await res.Content.ReadAsStringAsync();
        Assert.Contains("\"'=HYPERLINK(\"\"http://evil\"\",\"\"x\"\")\"", csv);
        Assert.Contains(_subB, csv);
    }

    [SkippableFact]
    public async Task Owner_can_retry_and_resolve_failed_notifications()
    {
        Ready();
        long id;
        await using (var db = TestApi.Db(pg))
        {
            var n = new OutboxNotification { OrderId = _orderB, Channel = "wa_owner", Status = "needs_manual", Attempts = 0, LastError = "no_whatsapp_number", CreatedAt = DateTimeOffset.UtcNow };
            db.OutboxNotifications.Add(n);
            await db.SaveChangesAsync();
            id = n.Id;
        }
        await using var app = App(pg);
        var owner = await OwnerAsync(app);
        var list = await Json(await owner.GetAsync("/api/v1/owner/notifications?status=needs_manual"));
        Assert.Contains(list.GetProperty("notifications").EnumerateArray(), x => x.GetProperty("id").GetInt64() == id);

        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync($"/api/v1/owner/notifications/{id}/retry")).StatusCode);
        await using (var db = TestApi.Db(pg)) Assert.Equal("pending", (await db.OutboxNotifications.AsNoTracking().SingleAsync(x => x.Id == id)).Status);
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync($"/api/v1/owner/notifications/{id}/resolve")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/v1/owner/notifications/{id}/retry")).StatusCode);
        await using (var db = TestApi.Db(pg))
        {
            var n = await db.OutboxNotifications.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.Equal("sent", n.Status);
            Assert.Equal("manual", n.SentVia);
        }
    }

    [SkippableFact]
    public async Task Panel_is_served_with_a_strict_csp_and_session_cookie_is_httponly_strict()
    {
        Ready();
        await using var app = App(pg);
        var c = For(app);
        var res = await c.GetAsync("/panel/");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var csp = res.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("script-src 'self'", csp);
        Assert.DoesNotContain("unsafe-inline", csp);
        Assert.Contains("frame-ancestors 'none'", csp);

        var email = PanelUsers.Email("cookie");
        await PanelUsers.CreateAsync(app, email, "seller", SellerA);
        await c.RefreshCsrfAsync();
        var login = await c.PostAsync("/api/v1/auth/login", new { email, password = PanelUsers.Password });
        var cookie = login.Headers.GetValues("Set-Cookie").Single(h => h.StartsWith("ci_panel="));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
    }
}
