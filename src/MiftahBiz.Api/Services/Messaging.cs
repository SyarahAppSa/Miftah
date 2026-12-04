using System.Net.Http.Json;
using System.Net.Mail;
using Microsoft.EntityFrameworkCore;
using MiftahBiz.Api.Data;
using MiftahBiz.Api.Infra;

namespace MiftahBiz.Api.Services;

/// <summary>قناة إرسال. CanVerify = تستطيع التأكد هل وصلت رسالة بمفتاحها، فنستكمل بعد الانقطاع بلا تكرار</summary>
public interface IMessageChannel
{
    string Name { get; }
    bool Configured { get; }
    bool CanVerify { get; }
    Task<string> SendAsync(OutboxMessage m, CancellationToken ct);
    Task<bool?> DeliveredAsync(OutboxMessage m, CancellationToken ct);
}

/// <summary>صندوق مستلم الاختبار: يُستخدم حين لا يوجد مزود حقيقي مضبوط. التسليم بمفتاح فريد فلا يتكرر</summary>
public class TestInboxChannel(IServiceScopeFactory sf) : IMessageChannel
{
    public string Name => "test_inbox";
    public bool Configured => true;
    public bool CanVerify => true;
    public async Task<string> SendAsync(OutboxMessage m, CancellationToken ct)
    {
        using var s = sf.CreateScope(); var db = s.ServiceProvider.GetRequiredService<MiftahDb>();
        if (!await db.TestInbox.AnyAsync(x => x.DedupeKey == m.DedupeKey, ct))
        {
            db.TestInbox.Add(new TestInboxItem { DedupeKey = m.DedupeKey, Channel = m.Channel, To = m.To, Subject = m.Subject, Body = m.Body, At = DateTimeOffset.UtcNow });
            try { await db.SaveChangesAsync(ct); } catch (DbUpdateException) { }
        }
        return "INBOX-" + m.Id;
    }
    public async Task<bool?> DeliveredAsync(OutboxMessage m, CancellationToken ct)
    {
        using var s = sf.CreateScope(); var db = s.ServiceProvider.GetRequiredService<MiftahDb>();
        return await db.TestInbox.AnyAsync(x => x.DedupeKey == m.DedupeKey, ct);
    }
}

/// <summary>بريد عبر SMTP (Smtp:Host, Smtp:Port, Smtp:User, Smtp:Password, Smtp:From). لا يمكن الاستعلام عن التسليم</summary>
public class SmtpChannel(IConfiguration cfg) : IMessageChannel
{
    public string Name => "smtp";
    public bool Configured => !string.IsNullOrEmpty(cfg["Smtp:Host"]);
    public bool CanVerify => false;
    public async Task<string> SendAsync(OutboxMessage m, CancellationToken ct)
    {
        using var client = new SmtpClient(cfg["Smtp:Host"], cfg.GetValue("Smtp:Port", 587)) { EnableSsl = cfg.GetValue("Smtp:Ssl", true) };
        if (!string.IsNullOrEmpty(cfg["Smtp:User"])) client.Credentials = new System.Net.NetworkCredential(cfg["Smtp:User"], cfg["Smtp:Password"]);
        using var msg = new MailMessage(cfg["Smtp:From"] ?? "miftah@syarah.app", m.To, m.Subject ?? "مفتاح", m.Body) { BodyEncoding = System.Text.Encoding.UTF8, SubjectEncoding = System.Text.Encoding.UTF8 };
        msg.Headers.Add("X-Miftah-Dedupe", m.DedupeKey);
        await client.SendMailAsync(msg, ct);
        return "SMTP-" + m.Id;
    }
    public Task<bool?> DeliveredAsync(OutboxMessage m, CancellationToken ct) => Task.FromResult<bool?>(null);
}

/// <summary>واتساب عبر WhatsApp Cloud API (WhatsApp:Token, WhatsApp:PhoneNumberId). الرسائل الدورية تحتاج قالبًا معتمدًا من Meta (WhatsApp:Template)</summary>
public class WhatsAppChannel(IConfiguration cfg, IHttpClientFactory hf) : IMessageChannel
{
    public string Name => "whatsapp_cloud";
    public bool Configured => !string.IsNullOrEmpty(cfg["WhatsApp:Token"]) && !string.IsNullOrEmpty(cfg["WhatsApp:PhoneNumberId"]);
    public bool CanVerify => false;
    public async Task<string> SendAsync(OutboxMessage m, CancellationToken ct)
    {
        var http = hf.CreateClient("whatsapp");
        using var req = new HttpRequestMessage(HttpMethod.Post, $"https://graph.facebook.com/v21.0/{cfg["WhatsApp:PhoneNumberId"]}/messages");
        req.Headers.Authorization = new("Bearer", cfg["WhatsApp:Token"]);
        object payload = string.IsNullOrEmpty(cfg["WhatsApp:Template"])
            ? new { messaging_product = "whatsapp", to = m.To.TrimStart('+'), type = "text", text = new { body = m.Body } }
            : new { messaging_product = "whatsapp", to = m.To.TrimStart('+'), type = "template", template = new { name = cfg["WhatsApp:Template"], language = new { code = "ar" }, components = new[] { new { type = "body", parameters = new[] { new { type = "text", text = m.Body.Length > 1000 ? m.Body[..1000] : m.Body } } } } } };
        req.Content = JsonContent.Create(payload);
        var res = await http.SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"whatsapp {(int)res.StatusCode}");
        var id = System.Text.RegularExpressions.Regex.Match(body, "\"id\":\"(wamid[^\"]+)\"").Groups[1].Value;
        return string.IsNullOrEmpty(id) ? "WA-" + m.Id : id;
    }
    public Task<bool?> DeliveredAsync(OutboxMessage m, CancellationToken ct) => Task.FromResult<bool?>(null);
}

/// <summary>اختيار القناة: المزود الحقيقي إن ضُبط، وإلا صندوق مستلم الاختبار</summary>
public class MessageRouter(TestInboxChannel inbox, SmtpChannel smtp, WhatsAppChannel wa, IConfiguration cfg)
{
    public IMessageChannel For(string channel) => channel switch
    {
        "email" when smtp.Configured => smtp,
        "whatsapp" when wa.Configured => wa,
        _ => inbox
    };
    public decimal CostSar(string channel) => channel == "whatsapp" ? cfg.GetValue("Messaging:WhatsAppCostSar", 0.06m) : cfg.GetValue("Messaging:EmailCostSar", 0.002m);
    public object Status() => new { email = For("email").Name, whatsapp = For("whatsapp").Name };
}

public class Outbox(MiftahDb db)
{
    /// <summary>يضيف رسالة مرة واحدة فقط لكل مفتاح (تكرار التشغيل لا يكرر الإرسال)</summary>
    public async Task<bool> EnqueueAsync(string dedupeKey, string? companyId, Guid? requestId, long? runId, string channel, string to, string? subject, string body, CancellationToken ct)
    {
        if (await db.Outbox.AnyAsync(x => x.DedupeKey == dedupeKey, ct)) return false;
        db.Outbox.Add(new OutboxMessage { DedupeKey = dedupeKey, CompanyId = companyId, RequestId = requestId, ReportRunId = runId, Channel = channel, To = to, Subject = subject, Body = body, CreatedAt = DateTimeOffset.UtcNow });
        try { await db.SaveChangesAsync(ct); return true; }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); return false; }
    }
}

/// <summary>
/// مرسل الخلفية: pending ← sending (يُحفظ قبل الإرسال) ← sent.
/// بعد انقطاع أثناء الإرسال: إن أمكن التحقق من القناة نعرف هل وصلت فلا نكرر، وإلا تتحول «unknown» لمراجعة الدعم بدل الإرسال مرة ثانية.
/// </summary>
public class OutboxWorker(IServiceScopeFactory sf, ILogger<OutboxWorker> log, IConfiguration cfg) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var every = TimeSpan.FromSeconds(cfg.GetValue("Messaging:TickSeconds", 2.0));
        while (!ct.IsCancellationRequested)
        {
            try { await RunOnceAsync(sf, ct); } catch (Exception e) when (!ct.IsCancellationRequested) { log.LogWarning(e, "outbox loop"); }
            await Task.Delay(every, ct).ContinueWith(_ => { });
        }
    }
    public static async Task<int> RunOnceAsync(IServiceScopeFactory sf, CancellationToken ct, TimeSpan? stuckAfter = null)
    {
        using var scope = sf.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MiftahDb>();
        var router = scope.ServiceProvider.GetRequiredService<MessageRouter>();
        var controls = scope.ServiceProvider.GetRequiredService<Controls>();
        if (!await controls.FeatureAsync("sending", ct)) return 0;
        var stuck = DateTimeOffset.UtcNow - (stuckAfter ?? TimeSpan.FromMinutes(2));
        foreach (var m in await db.Outbox.Where(x => x.Status == "sending" && x.SendingAt < stuck).Take(50).ToListAsync(ct))
        {
            var ch = router.For(m.Channel);
            var delivered = ch.CanVerify ? await ch.DeliveredAsync(m, ct) : null;
            if (delivered == true) { m.Status = "sent"; m.SentAt = DateTimeOffset.UtcNow; m.CostSar = router.CostSar(m.Channel); m.Error = "استُكمل بعد انقطاع: ثبت التسليم"; }
            else if (delivered == false) { m.Status = "pending"; m.Error = "استُكمل بعد انقطاع: لم يصل، سيُعاد"; }
            else { m.Status = "unknown"; m.Error = "انقطع أثناء الإرسال ولا يمكن التحقق من المزود — راجعها قبل إعادة الإرسال"; }
        }
        await db.SaveChangesAsync(ct);
        var due = await db.Outbox.Where(x => x.Status == "pending" && x.Attempts < 5).OrderBy(x => x.Id).Take(20).ToListAsync(ct);
        foreach (var m in due)
        {
            m.Status = "sending"; m.SendingAt = DateTimeOffset.UtcNow; m.Attempts++;
            await db.SaveChangesAsync(ct);
            try
            {
                m.ProviderRef = await router.For(m.Channel).SendAsync(m, ct);
                m.Status = "sent"; m.SentAt = DateTimeOffset.UtcNow; m.Error = null; m.CostSar = router.CostSar(m.Channel);
            }
            catch (Exception e) { m.Error = e.Message; m.Status = m.Attempts >= 5 ? "failed" : "pending"; }
            await db.SaveChangesAsync(ct);
            if (m.RequestId is { } rid && m.Status == "sent")
            {
                var r = await db.Requests.FindAsync([rid], ct);
                if (r is not null) { r.MsgCostSar += m.CostSar; await db.SaveChangesAsync(ct); }
            }
        }
        return due.Count;
    }
}
