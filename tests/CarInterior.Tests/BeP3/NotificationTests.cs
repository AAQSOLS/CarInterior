using System.Collections.Concurrent;
using CarInterior.Domain.Entities;
using CarInterior.Infrastructure.Common;
using CarInterior.Infrastructure.Notifications;
using CarInterior.Infrastructure.Persistence;
using CarInterior.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace CarInterior.Tests.BeP3;

/// <summary>BE-P3 acceptance: no duplicate sends, retries, caps don't burn attempts, email fallback counts as done, digests.</summary>
[Collection(DbCollection.Name)]
public class NotificationTests(PostgresFixture pg) : IAsyncLifetime
{
    const string SellerId = "S7QA";
    const string SellerWa = "923001110001";
    const string SellerMail = "shop@qa.test";
    const string OwnerWa = "923009990000";
    const string OwnerMail = "owner@qa.test";

    readonly FakeWhatsApp _wa = new();
    readonly FakeEmail _mail = new();
    FakeTimeProvider _time = null!;
    NotificationOptions _opt = null!;
    ServiceProvider _sp = null!;
    string _sku = "";

    public async Task InitializeAsync()
    {
        if (!pg.IsReady) return;
        await TestApi.EnsureCatalogAsync(pg);

        // 10:00 Pakistan time today, so the 21:00 digest stays out of the way unless a test moves the clock.
        var pkToday = TimeZoneHelper.PakistanToday(DateTimeOffset.UtcNow);
        _time = new FakeTimeProvider(NotificationDispatcher.PakistanMidnightUtc(pkToday).AddHours(10));
        _opt = new NotificationOptions
        {
            BatchSize = 20,
            WhatsApp = new WhatsAppOptions { PhoneNumberId = "pn-test", AccessToken = "token-test" },
            Email = new EmailOptions { Host = "smtp.qa.test", From = "orders@qa.test" },
            Owner = new OwnerOptions { WhatsappE164 = OwnerWa, Email = OwnerMail },
        };

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseNpgsql(pg.ConnectionString));
        services.AddSingleton<IOptions<NotificationOptions>>(Options.Create(_opt));
        services.AddSingleton<IWhatsAppSender>(_wa);
        services.AddSingleton<IEmailSender>(_mail);
        services.AddSingleton<TimeProvider>(_time);
        services.AddSingleton<WorkerStatus>();
        services.AddScoped<NotificationDispatcher>();
        services.AddScoped<NotificationProcessor>();
        _sp = services.BuildServiceProvider();

        await using var db = TestApi.Db(pg);
        // Each test starts with an empty outbox/log (earlier API tests leave pending rows).
        await db.Database.ExecuteSqlRawAsync("DELETE FROM outbox_notifications; DELETE FROM notification_log;");
        _sku = (await db.Products.AsNoTracking().FirstAsync(p => p.Active && p.SellerId == "S001")).Sku;
        await SetSellerContactAsync(SellerWa, SellerMail);
    }

    public async Task DisposeAsync()
    {
        if (_sp != null) await _sp.DisposeAsync();
    }

    void Ready() => Skip.IfNot(pg.IsReady, pg.SkipReason ?? "PostgreSQL not available");

    async Task<RunSummary> RunAsync()
    {
        await using var scope = _sp.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<NotificationProcessor>().RunOnceAsync();
    }

    async Task SetSellerContactAsync(string wa, string mail, string status = "active")
    {
        await using var db = TestApi.Db(pg);
        var s = await db.Sellers.FindAsync(SellerId);
        if (s == null)
        {
            s = new Seller { Id = SellerId, Name = "QA Notify Shop", Slug = "qa-notify", City = "Rawalpindi", CreatedAt = DateTimeOffset.UtcNow };
            db.Sellers.Add(s);
        }
        s.WhatsappE164 = wa;
        s.Email = mail;
        s.Status = status;
        await db.SaveChangesAsync();
    }

    /// <summary>Same shape OrderService writes: order + 1 sub-order + item + wa_seller + wa_owner rows.</summary>
    async Task<(string OrderId, string SubId)> SeedOrderAsync(string customerName = "QA Customer", string address = "House 1, Saddar",
        int goods = 4500, int shipping = 250)
    {
        var now = _time.GetUtcNow();
        var id = "CIPK-QA3-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        var order = new Order
        {
            Id = id, IdempotencyKey = "qa3|" + id, CustomerName = customerName, CustomerPhone = "03001234567",
            City = "Rawalpindi", Address = address, Subtotal = goods, DeliveryTotal = shipping, Total = goods + shipping, CreatedAt = now,
        };
        var sub = new SubOrder { Id = id + "-" + SellerId, SellerId = SellerId, Subtotal = goods, Shipping = shipping, Total = goods + shipping };
        sub.Items.Add(new OrderItem { Sku = _sku, Name = "QA Bulb", Qty = 1, UnitPrice = goods, LineTotal = goods });
        sub.OutboxNotifications.Add(new OutboxNotification { Order = order, Channel = OutboxChannels.WaSeller, NextAttemptAt = now, CreatedAt = now });
        order.SubOrders.Add(sub);
        order.OutboxNotifications.Add(new OutboxNotification { Channel = OutboxChannels.WaOwner, NextAttemptAt = now, CreatedAt = now });
        await using var db = TestApi.Db(pg);
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        return (id, sub.Id);
    }

    async Task<OutboxNotification> RowAsync(string subId)
    {
        await using var db = TestApi.Db(pg);
        return await db.OutboxNotifications.AsNoTracking().SingleAsync(n => n.SubOrderId == subId);
    }

    // ------------------------------------------------------------------ delivery + fallback

    [SkippableFact]
    public async Task WhatsApp_success_sends_once_to_seller_and_owner_and_never_again()
    {
        Ready();
        var (orderId, subId) = await SeedOrderAsync();
        var run = await RunAsync();
        Assert.Equal(2, run.Claimed);
        Assert.Equal(2, run.Sent);

        var seller = await RowAsync(subId);
        Assert.Equal("sent", seller.Status);
        Assert.Equal("wa", seller.SentVia);
        Assert.Single(_wa.Sent, s => s.To == SellerWa && s.Template == "new_order_seller" && s.Params[0] == subId);
        Assert.Single(_wa.Sent, s => s.To == OwnerWa && s.Template == "new_order_owner" && s.Params[0] == orderId);
        Assert.Empty(_mail.Sent);

        _time.Advance(TimeSpan.FromMinutes(30));
        await RunAsync();
        await RunAsync();
        Assert.Equal(2, _wa.Sent.Count);
    }

    [SkippableFact]
    public async Task WhatsApp_failure_falls_back_to_email_and_counts_as_done()
    {
        Ready();
        _wa.Behave[SellerWa] = SendResult.Transient("wa_http_500");
        var (_, subId) = await SeedOrderAsync();
        await RunAsync();

        var row = await RowAsync(subId);
        Assert.Equal("sent", row.Status);
        Assert.Equal("email", row.SentVia);
        Assert.Equal(0, row.Attempts);
        Assert.Contains("wa_http_500", row.LastError);
        var mail = Assert.Single(_mail.Sent, m => m.To == SellerMail);
        Assert.Contains(subId, mail.Subject);
        Assert.Contains("03001234567", mail.Body);

        _time.Advance(TimeSpan.FromHours(2));
        await RunAsync();
        Assert.Single(_mail.Sent, m => m.To == SellerMail);
        Assert.Single(_wa.Sent, s => s.To == SellerWa); // the one failed attempt, no retry after email succeeded
    }

    [SkippableFact]
    public async Task Emails_say_free_delivery_when_the_saved_fee_is_0()
    {
        Ready();
        // The WhatsApp templates carry only the amount to collect; the email fallback spells out goods + delivery.
        _wa.Behave[SellerWa] = SendResult.Permanent("wa_test_off");
        _wa.Behave[OwnerWa] = SendResult.Permanent("wa_test_off");
        var (freeOrder, freeSub) = await SeedOrderAsync(goods: 4500, shipping: 0);   // the shop's items reached Rs 3,000
        var (paidOrder, paidSub) = await SeedOrderAsync(goods: 2500, shipping: 250); // below Rs 3,000
        await RunAsync();

        var mails = _mail.Sent;
        Assert.Contains("Goods: Rs 4,500 + free delivery = collect Rs 4,500 on delivery",
            Assert.Single(mails, m => m.To == SellerMail && m.Subject.Contains(freeSub)).Body);
        Assert.Contains("Goods: Rs 2,500 + delivery Rs 250 = collect Rs 2,750 on delivery",
            Assert.Single(mails, m => m.To == SellerMail && m.Subject.Contains(paidSub)).Body);
        Assert.Contains("(1 shop(s), free delivery)", Assert.Single(mails, m => m.To == OwnerMail && m.Subject.Contains(freeOrder)).Body);
        Assert.Contains("(1 shop(s), delivery Rs 250)", Assert.Single(mails, m => m.To == OwnerMail && m.Subject.Contains(paidOrder)).Body);
    }

    [SkippableFact]
    public async Task Seller_without_whatsapp_number_gets_email_only()
    {
        Ready();
        await SetSellerContactAsync("", SellerMail);
        var (_, subId) = await SeedOrderAsync();
        await RunAsync();
        var row = await RowAsync(subId);
        Assert.Equal("sent", row.Status);
        Assert.Equal("email", row.SentVia);
        Assert.DoesNotContain(_wa.Sent, s => s.Template == "new_order_seller");
    }

    // ------------------------------------------------------------------ needs_manual + attention digest

    [SkippableFact]
    public async Task No_usable_channel_is_needs_manual_with_one_owner_attention_then_new_items_alert_again()
    {
        Ready();
        await SetSellerContactAsync("", "");
        var (_, subA) = await SeedOrderAsync();
        var run = await RunAsync();
        Assert.True(run.AttentionSent);

        var row = await RowAsync(subA);
        Assert.Equal("needs_manual", row.Status);
        Assert.Contains("no_whatsapp_number", row.LastError);
        Assert.Contains("no_email_address", row.LastError);
        Assert.NotNull(row.AttentionAlertedAt);
        var alert = Assert.Single(_wa.Sent, s => s.Template == "owner_attention");
        Assert.Equal(OwnerWa, alert.To);
        Assert.Contains(subA, alert.Params[0]);

        _time.Advance(TimeSpan.FromMinutes(20));
        await RunAsync();
        Assert.Single(_wa.Sent, s => s.Template == "owner_attention"); // same item: no repeat

        var (_, subB) = await SeedOrderAsync();
        await RunAsync();
        Assert.Single(_wa.Sent, s => s.Template == "owner_attention"); // new item, but max 1 per hour

        _time.Advance(TimeSpan.FromMinutes(45));
        await RunAsync();
        var alerts = _wa.Sent.Where(s => s.Template == "owner_attention").ToList();
        Assert.Equal(2, alerts.Count);
        Assert.Contains(subB, alerts[1].Params[0]);
        Assert.DoesNotContain(subA, alerts[1].Params[0]);
    }

    [SkippableFact]
    public async Task Attention_digest_falls_back_to_owner_email()
    {
        Ready();
        await SetSellerContactAsync("", "");
        _wa.Behave[OwnerWa] = SendResult.Permanent("wa_http_401_code_190");
        await SeedOrderAsync();
        await RunAsync();
        Assert.Single(_mail.Sent, m => m.To == OwnerMail && m.Subject.StartsWith("[Action needed]"));
    }

    // ------------------------------------------------------------------ retries + gave_up

    [SkippableFact]
    public async Task Transient_failures_back_off_and_give_up_after_max_attempts()
    {
        Ready();
        _wa.Behave[SellerWa] = SendResult.Transient("wa_HttpRequestException");
        _mail.Behave[SellerMail] = SendResult.Transient("smtp_IOException");
        var (_, subId) = await SeedOrderAsync();

        await RunAsync();
        var row = await RowAsync(subId);
        Assert.Equal("failed_retry", row.Status);
        Assert.Equal(1, row.Attempts);
        Assert.Equal(_time.GetUtcNow().AddMinutes(2), row.NextAttemptAt);

        await RunAsync(); // too early: not claimed again
        Assert.Single(_wa.Sent, s => s.To == SellerWa);

        for (var i = 0; i < 10 && (await RowAsync(subId)).Status != "gave_up"; i++)
        {
            _time.Advance(TimeSpan.FromMinutes(20));
            await RunAsync();
        }
        row = await RowAsync(subId);
        Assert.Equal("gave_up", row.Status);
        Assert.Equal(_opt.MaxAttempts, row.Attempts);
        Assert.Equal(_opt.MaxAttempts, _wa.Sent.Count(s => s.To == SellerWa));
        Assert.Equal(_opt.MaxAttempts, _mail.Sent.Count(m => m.To == SellerMail));
        Assert.NotNull(row.AttentionAlertedAt);
    }

    // ------------------------------------------------------------------ caps (MP-031)

    [SkippableFact]
    public async Task Caps_delay_without_using_attempts()
    {
        Ready();
        _opt.Caps.WhatsAppPerHour = 0;
        _opt.Email.Host = ""; // email not configured → WhatsApp is the only channel
        var (_, subId) = await SeedOrderAsync();
        await RunAsync();

        var row = await RowAsync(subId);
        Assert.Equal("failed_retry", row.Status);
        Assert.Equal(0, row.Attempts);
        Assert.Equal(_time.GetUtcNow().AddHours(1), row.NextAttemptAt);
        Assert.Empty(_wa.Sent);

        _opt.Caps.WhatsAppPerHour = 100;
        _time.Advance(TimeSpan.FromMinutes(61));
        await RunAsync();
        row = await RowAsync(subId);
        Assert.Equal("sent", row.Status);
        Assert.Equal(0, row.Attempts);
    }

    [SkippableFact]
    public async Task Hourly_cap_retries_when_the_oldest_send_leaves_the_window()
    {
        Ready();
        _opt.Caps.WhatsAppPerHour = 1;
        _opt.Email.Host = "";
        var sentAt = _time.GetUtcNow().AddMinutes(-20);
        await using (var db = TestApi.Db(pg))
        {
            db.NotificationLog.Add(new NotificationLog { Kind = "qa", Via = "wa", SentAt = sentAt });
            await db.SaveChangesAsync();
        }
        var (_, subId) = await SeedOrderAsync();
        await RunAsync();
        var row = await RowAsync(subId);
        Assert.Equal("failed_retry", row.Status);
        Assert.Equal(sentAt.AddHours(1), row.NextAttemptAt);
        Assert.Equal(0, row.Attempts);
    }

    // ------------------------------------------------------------------ concurrency + reclaim (MP-032)

    [SkippableFact]
    public async Task Two_workers_in_parallel_never_send_the_same_row_twice()
    {
        Ready();
        _opt.Caps.WhatsAppPerHour = 10_000;
        _opt.Caps.WhatsAppPerDay = 10_000;
        _wa.Delay = TimeSpan.FromMilliseconds(5);
        var subs = new List<string>();
        for (var i = 0; i < 25; i++) subs.Add((await SeedOrderAsync()).SubId);

        async Task Drain()
        {
            for (var i = 0; i < 10; i++)
                if ((await RunAsync()).Claimed == 0) break;
        }
        await Task.WhenAll(Drain(), Drain(), Drain());

        var sellerSends = _wa.Sent.Where(s => s.Template == "new_order_seller").Select(s => s.Params[0]).ToList();
        Assert.Equal(25, sellerSends.Count);
        Assert.Equal(25, sellerSends.Distinct().Count());
        Assert.Equal(25, _wa.Sent.Count(s => s.Template == "new_order_owner"));
        await using var db = TestApi.Db(pg);
        Assert.Equal(50, await db.OutboxNotifications.CountAsync(n => n.Status == "sent"));
    }

    [SkippableFact]
    public async Task Rows_stuck_in_sending_for_10_minutes_are_reclaimed()
    {
        Ready();
        var (_, oldSub) = await SeedOrderAsync();
        var (_, freshSub) = await SeedOrderAsync();
        await using (var db = TestApi.Db(pg))
        {
            var now = _time.GetUtcNow();
            await db.OutboxNotifications.Where(n => n.SubOrderId == oldSub)
                .ExecuteUpdateAsync(u => u.SetProperty(n => n.Status, "sending").SetProperty(n => n.ClaimedAt, now.AddMinutes(-11)));
            await db.OutboxNotifications.Where(n => n.SubOrderId == freshSub)
                .ExecuteUpdateAsync(u => u.SetProperty(n => n.Status, "sending").SetProperty(n => n.ClaimedAt, now.AddMinutes(-5)));
        }
        var run = await RunAsync();
        Assert.Equal(1, run.Reclaimed);
        Assert.Equal("sent", (await RowAsync(oldSub)).Status);
        Assert.Equal("sending", (await RowAsync(freshSub)).Status);
    }

    [SkippableFact]
    public async Task A_row_reported_as_stuck_is_reported_again_when_it_finally_gives_up()
    {
        Ready();
        _wa.Behave[SellerWa] = SendResult.Transient("wa_http_500");
        _mail.Behave[SellerMail] = SendResult.Transient("smtp_IOException");
        var (_, subId) = await SeedOrderAsync();
        await RunAsync();

        _time.Advance(TimeSpan.FromMinutes(16)); // past StuckAfterMinutes: first alert says "stuck"
        await RunAsync();
        var first = Assert.Single(_wa.Sent, s => s.Template == "owner_attention");
        Assert.Contains("[stuck]", first.Params[0]);

        for (var i = 0; i < 10 && (await RowAsync(subId)).Status != "gave_up"; i++)
        {
            _time.Advance(TimeSpan.FromMinutes(20));
            await RunAsync();
        }
        Assert.Equal("gave_up", (await RowAsync(subId)).Status);
        _time.Advance(TimeSpan.FromMinutes(61)); // past the 1-per-hour attention limit
        await RunAsync();

        var alerts = _wa.Sent.Where(s => s.Template == "owner_attention").ToList();
        Assert.True(alerts.Count >= 2, $"expected a second alert after give-up, got {alerts.Count}");
        Assert.Contains(alerts.Skip(1), a => a.Params[0].Contains("[gave_up]") && a.Params[0].Contains(subId));
    }

    [SkippableFact]
    public async Task Reclaimed_rows_use_an_attempt_and_a_crash_looping_row_gives_up()
    {
        Ready();
        var (_, looping) = await SeedOrderAsync();
        var (_, once) = await SeedOrderAsync();
        await using (var db = TestApi.Db(pg))
        {
            var now = _time.GetUtcNow();
            await db.OutboxNotifications.Where(n => n.SubOrderId == looping).ExecuteUpdateAsync(u => u
                .SetProperty(n => n.Status, "sending").SetProperty(n => n.ClaimedAt, now.AddMinutes(-11))
                .SetProperty(n => n.Attempts, _opt.MaxAttempts - 1));
            await db.OutboxNotifications.Where(n => n.SubOrderId == once).ExecuteUpdateAsync(u => u
                .SetProperty(n => n.Status, "sending").SetProperty(n => n.ClaimedAt, now.AddMinutes(-11)));
        }
        var run = await RunAsync();
        Assert.Equal(2, run.Reclaimed);

        var dead = await RowAsync(looping);
        Assert.Equal("gave_up", dead.Status);
        Assert.Equal(_opt.MaxAttempts, dead.Attempts);
        Assert.DoesNotContain(_wa.Sent, s => s.Template == "new_order_seller" && s.Params[0] == looping); // not re-sent

        var retried = await RowAsync(once);
        Assert.Equal("sent", retried.Status);
        Assert.Equal(1, retried.Attempts);
        Assert.Contains(_wa.Sent, s => s.Template == "owner_attention" && s.Params[0].Contains(looping));
    }

    // ------------------------------------------------------------------ sanitising (MP-018)

    [SkippableFact]
    public async Task Template_parameters_are_single_line_and_capped()
    {
        Ready();
        await SeedOrderAsync(customerName: "Ali\r\nKhan\tTest", address: new string('x', 400));
        await RunAsync();
        var send = Assert.Single(_wa.Sent, s => s.Template == "new_order_seller");
        Assert.All(send.Params, p =>
        {
            Assert.DoesNotContain('\n', p);
            Assert.DoesNotContain('\t', p);
            Assert.InRange(p.Length, 1, 200);
        });
        Assert.Equal("Ali Khan Test", send.Params[3]);
    }

    // ------------------------------------------------------------------ daily digest (MP-008)

    [SkippableFact]
    public async Task Daily_digest_goes_once_after_21_00_to_sellers_with_activity()
    {
        Ready();
        var day = TimeZoneHelper.PakistanToday(_time.GetUtcNow());
        await using (var db = TestApi.Db(pg))
        {
            await db.EventDaily.Where(e => e.Date == day).ExecuteDeleteAsync();
            db.EventDaily.Add(new EventDaily { Date = day, Sku = _sku, SellerId = SellerId, Views = 7, AddToCart = 2, CheckoutStarted = 1 });
            await db.SaveChangesAsync();
        }

        _time.SetUtcNow(NotificationDispatcher.PakistanMidnightUtc(day).AddHours(20).AddMinutes(59));
        Assert.Equal(0, (await RunAsync()).DigestsSent);

        _time.Advance(TimeSpan.FromMinutes(2));
        await RunAsync();
        var digest = Assert.Single(_wa.Sent, s => s.Template == "daily_interest_seller");
        Assert.Equal(SellerWa, digest.To);
        Assert.Equal(day.ToString("yyyy-MM-dd"), digest.Params[0]);
        Assert.Equal("7", digest.Params[1]);
        Assert.Equal("2", digest.Params[2]);

        _time.Advance(TimeSpan.FromMinutes(30));
        await RunAsync();
        Assert.Single(_wa.Sent, s => s.Template == "daily_interest_seller" && s.To == SellerWa);

        await using (var db = TestApi.Db(pg))
            await db.EventDaily.Where(e => e.SellerId == SellerId).ExecuteDeleteAsync();
    }

    [SkippableFact]
    public async Task Paused_sellers_get_no_digest()
    {
        Ready();
        await SetSellerContactAsync(SellerWa, SellerMail, status: "paused");
        try
        {
            var day = TimeZoneHelper.PakistanToday(_time.GetUtcNow());
            await using (var db = TestApi.Db(pg))
            {
                db.EventDaily.Add(new EventDaily { Date = day, Sku = _sku + "-P", SellerId = SellerId, Views = 3 });
                await db.SaveChangesAsync();
            }
            _time.SetUtcNow(NotificationDispatcher.PakistanMidnightUtc(day).AddHours(21).AddMinutes(5));
            await RunAsync();
            Assert.DoesNotContain(_wa.Sent, s => s.Template == "daily_interest_seller" && s.To == SellerWa);
        }
        finally
        {
            await using var db = TestApi.Db(pg);
            await db.EventDaily.Where(e => e.SellerId == SellerId).ExecuteDeleteAsync();
            await SetSellerContactAsync(SellerWa, SellerMail);
        }
    }

    // ------------------------------------------------------------------ global order limit → owner alert

    [SkippableFact]
    public async Task Global_limit_creates_one_owner_alert_per_hour()
    {
        Ready();
        int recent;
        await using (var db = TestApi.Db(pg))
        {
            var since = DateTimeOffset.UtcNow.AddHours(-1);
            recent = await db.Orders.CountAsync(o => o.CreatedAt >= since);
        }
        await using var app = TestApi.Create(pg, new Dictionary<string, string?> { ["Orders:GlobalPerHour"] = recent.ToString() });
        var client = app.CreateClient();
        Product p;
        await using (var db = TestApi.Db(pg)) p = await db.Products.AsNoTracking().FirstAsync(x => x.Sku == _sku);
        for (var i = 0; i < 3; i++)
        {
            var res = await TestApi.PostOrderAsync(client, TestApi.Order(TestApi.Phone(), TestApi.OrderId(), (p.Sku, 1, p.Price)));
            Assert.Equal(System.Net.HttpStatusCode.TooManyRequests, res.StatusCode);
        }
        await using (var db = TestApi.Db(pg))
        {
            var alert = Assert.Single(await db.OutboxNotifications.Where(n => n.Channel == "alert_owner").ToListAsync());
            Assert.StartsWith("Global order limit hit", alert.Payload);
            // Created with the real clock; let the fake clock catch up so it is due. The fake clock starts at 10:00
            // Pakistan time, so before 10:00 it is already ahead (the alert is due) and must not be moved back.
            var due = DateTimeOffset.UtcNow.AddSeconds(5);
            if (due > _time.GetUtcNow()) _time.SetUtcNow(due);
        }
        await RunAsync();
        Assert.Single(_wa.Sent, s => s.To == OwnerWa && s.Template == "owner_attention" && s.Params[0].StartsWith("Global order limit hit"));
    }

    // ------------------------------------------------------------------ fakes

    public sealed record WaSend(string To, string Template, IReadOnlyList<string> Params);
    public sealed record MailSend(string To, string Subject, string Body);

    sealed class FakeWhatsApp : IWhatsAppSender
    {
        public ConcurrentQueue<WaSend> Queue { get; } = new();
        public List<WaSend> Sent => Queue.ToList();
        public ConcurrentDictionary<string, SendResult> Behave { get; } = new();
        public TimeSpan Delay { get; set; }

        public async Task<SendResult> SendTemplateAsync(string toE164, string template, IReadOnlyList<string> parameters, CancellationToken ct)
        {
            if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
            Queue.Enqueue(new WaSend(toE164, template, parameters));
            return Behave.TryGetValue(toE164, out var r) ? r : SendResult.Ok;
        }
    }

    sealed class FakeEmail : IEmailSender
    {
        public ConcurrentQueue<MailSend> Queue { get; } = new();
        public List<MailSend> Sent => Queue.ToList();
        public ConcurrentDictionary<string, SendResult> Behave { get; } = new();

        public Task<SendResult> SendAsync(string to, string subject, string textBody, CancellationToken ct)
        {
            Queue.Enqueue(new MailSend(to, subject, textBody));
            return Task.FromResult(Behave.TryGetValue(to, out var r) ? r : SendResult.Ok);
        }
    }
}
