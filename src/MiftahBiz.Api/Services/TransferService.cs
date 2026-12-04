using Microsoft.EntityFrameworkCore;
using MiftahBiz.Api.Auth;
using MiftahBiz.Api.Data;
using MiftahBiz.Api.Infra;
using MiftahBiz.Api.Syarah;

namespace MiftahBiz.Api.Services;

/// <summary>
/// مرحلة التوسع: أرصدة المحافظ وتوزيع الرصيد بين الفروع. مغلقة افتراضيًا لكل شركة (الخدمة "transfers").
/// المعاينة تعرض المصدر والوجهة والمبلغ والرصيد بعد العملية. الاعتماد يعيد التحقق من الصلاحية والرصيد، ثم يُنفّذ عبر مسار سيارة آب
/// بمفتاح منع تكرار = رقم الطلب. إذا انقطع الرد، يُسأل عن نتيجة العملية الأصلية قبل أي إعادة حتى لا يتكرر التوزيع.
/// </summary>
public class TransferService(MiftahDb db, ISyarahClient syarah, Requests requests, Controls controls, AuditLog audit)
{
    async Task GuardAsync(UserCtx u, string perm, CancellationToken ct)
    {
        u.RequireService("transfers");
        if (!await controls.FeatureAsync("transfers", ct)) throw new AppError(503, "feature_off", "توزيع الرصيد متوقف مؤقتًا.");
        u.Require(perm);
    }

    public async Task<object> WalletsAsync(UserCtx u, Request r, CancellationToken ct)
    {
        u.RequireService("transfers");
        u.Require(Perm.WalletView);
        var w = await syarah.WalletsAsync(u.UserId, u.CompanyId, ct);
        requests.MarkUseful(r, r.CreatedAt); requests.Complete(r, null, null); await db.SaveChangesAsync(ct);
        return new { type = "wallets", request = Requests.View(r), wallets = w, canTransfer = u.Can(Perm.BalanceTransfer) };
    }

    public async Task<object> PreviewAsync(UserCtx u, Request r, NewTransfer t, CancellationToken ct)
    {
        await GuardAsync(u, Perm.BalanceTransfer, ct);
        var (from, to) = await CheckAsync(u, t, ct);
        r.Status = "preview"; r.ParamsJson = Json.S(t);
        requests.MarkUseful(r, r.CreatedAt);
        await db.SaveChangesAsync(ct);
        return new
        {
            type = "transfer_preview", request = Requests.View(r), amount = t.Amount,
            from = new { from.Id, from.Name, before = from.Balance, after = from.Balance - t.Amount },
            to = new { to.Id, to.Name, before = to.Balance, after = to.Balance + t.Amount }
        };
    }

    async Task<(Wallet From, Wallet To)> CheckAsync(UserCtx u, NewTransfer t, CancellationToken ct)
    {
        if (t.Amount <= 0 || t.Amount > 1_000_000 || decimal.Round(t.Amount, 2) != t.Amount) throw new AppError(422, "invalid_amount", "المبلغ غير صالح.");
        if (t.From == t.To) throw new AppError(422, "same_wallet", "المصدر والوجهة متطابقان.");
        var wallets = await syarah.WalletsAsync(u.UserId, u.CompanyId, ct);
        var from = wallets.FirstOrDefault(w => w.Id == t.From) ?? throw new AppError(403, "out_of_scope", "محفظة المصدر خارج نطاقك.");
        var to = wallets.FirstOrDefault(w => w.Id == t.To) ?? throw new AppError(403, "out_of_scope", "محفظة الوجهة خارج نطاقك.");
        if (from.Balance < t.Amount) throw new AppError(422, "insufficient_balance", $"رصيد {from.Name} ({Money.Sar(from.Balance)} ريال) لا يكفي.");
        return (from, to);
    }

    public async Task<object> ConfirmAsync(UserCtx u, Request r, CancellationToken ct)
    {
        if (r.Status != "preview") throw new AppError(409, "not_preview", "هذا الطلب ليس بانتظار الاعتماد.");
        await GuardAsync(u, Perm.BalanceTransfer, ct);
        var t = Json.D<NewTransfer>(r.ParamsJson)!;
        await CheckAsync(u, t, ct); // الرصيد والصلاحية لحظة التنفيذ
        await requests.ClaimAsync(r, "preview", "queued", ct);
        db.Steps.Add(new RequestStep { RequestId = r.Id, Seq = 1, Name = "submit_transfer", IdempotencyKey = "trf-" + r.Id.ToString("N") });
        r.Status = "queued"; r.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(u.UserId, "customer", "transfer.confirm", r.Ref, u.CompanyId, detail: $"{t.From} → {t.To} {t.Amount}", ct: ct);
        await ExecuteAsync(db, syarah, r, ct);
        return new { type = "transfer_status", request = Requests.View(r), result = Json.E(r.ResultJson) };
    }

    public static async Task ExecuteAsync(MiftahDb db, ISyarahClient syarah, Request r, CancellationToken ct)
    {
        var step = await db.Steps.FirstAsync(s => s.RequestId == r.Id && s.Name == "submit_transfer", ct);
        if (step.Status is "done" or "failed") return;
        var t = Json.D<NewTransfer>(r.ParamsJson)!;
        try
        {
            if (step.Status == "sending")
            {
                var op = await syarah.OperationAsync(r.CompanyId, step.IdempotencyKey, ct);
                if (op.Found) { Finish(r, step, op.Status, op.OperationRef, op.Response); await db.SaveChangesAsync(ct); return; }
            }
            step.Status = "sending"; step.Attempts++; step.StartedAt ??= DateTimeOffset.UtcNow; r.Status = "running";
            await db.SaveChangesAsync(ct);
            var res = await syarah.TransferAsync(r.UserId, r.CompanyId, t, step.IdempotencyKey, ct);
            Finish(r, step, res.Status, res.OperationRef, res.Result);
        }
        catch (SyarahUnavailableException e)
        {
            step.Error = e.Message; step.NextAttemptAt = DateTimeOffset.UtcNow.AddSeconds(Math.Pow(2, step.Attempts));
            r.Error = "انقطع الاتصال، سنتحقق من نتيجة العملية قبل أي إعادة"; r.ErrorStep = step.Name;
            if (step.Attempts >= 6) { step.Status = "unknown"; r.Status = "failed"; r.Error = "تعذر تأكيد نتيجة التوزيع — يتحقق فريق الدعم قبل إعادة المحاولة"; }
        }
        await db.SaveChangesAsync(ct);
    }
    static void Finish(Request r, RequestStep step, int status, string? opRef, System.Text.Json.JsonElement result)
    {
        step.FinishedAt = DateTimeOffset.UtcNow; step.OutputJson = result.GetRawText();
        if (status is 200 or 201)
        {
            step.Status = "done";
            r.Status = "completed"; r.SyarahRef = result.TryGetProperty("transferId", out var tr) ? tr.GetString() : opRef;
            r.ResultJson = result.GetRawText(); r.CompletedAt = DateTimeOffset.UtcNow; r.Error = null; r.ErrorStep = null;
        }
        else
        {
            step.Status = "failed"; step.Error = result.TryGetProperty("message", out var m) ? m.GetString() : $"رفض ({status})";
            r.Status = "failed"; r.Error = step.Error; r.ErrorStep = step.Name;
        }
        r.UpdatedAt = DateTimeOffset.UtcNow;
    }
}

/// <summary>
/// عامل التنفيذ: يستكمل من حيث توقف بعد أي انقطاع أو إعادة إقلاع — صفوف المركبات (queued/sending) وخطوات التوزيع.
/// </summary>
public class Executor(IServiceScopeFactory sf, ILogger<Executor> log, IConfiguration cfg) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var every = TimeSpan.FromSeconds(cfg.GetValue("Executor:TickSeconds", 1.0));
        while (!ct.IsCancellationRequested)
        {
            try { await RunOnceAsync(sf, ct); } catch (Exception e) when (!ct.IsCancellationRequested) { log.LogWarning(e, "executor"); }
            await Task.Delay(every, ct).ContinueWith(_ => { });
        }
    }
    public static async Task<int> RunOnceAsync(IServiceScopeFactory sf, CancellationToken ct)
    {
        using var scope = sf.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MiftahDb>();
        var syarah = scope.ServiceProvider.GetRequiredService<ISyarahClient>();
        var controls = scope.ServiceProvider.GetRequiredService<Controls>();
        var now = DateTimeOffset.UtcNow;
        var n = 0;
        if (await controls.FeatureAsync("vehicles", ct))
        {
            var rows = await db.ImportRows.Where(x => (x.Status == "queued" || x.Status == "sending") && (x.NextAttemptAt == null || x.NextAttemptAt <= now)).OrderBy(x => x.Id).Take(50).ToListAsync(ct);
            var batches = new Dictionary<Guid, ImportBatch>();
            foreach (var row in rows)
            {
                if (!batches.TryGetValue(row.BatchId, out var b)) batches[row.BatchId] = b = await db.ImportBatches.FirstAsync(x => x.Id == row.BatchId, ct);
                var r = await db.Requests.FirstAsync(x => x.Id == b.RequestId, ct);
                if (r.Status == "queued") { r.Status = "running"; await db.SaveChangesAsync(ct); }
                await ImportService.ExecuteRowAsync(db, syarah, b, row, ct);
                n++;
            }
            foreach (var b in batches.Values) await ImportService.SettleAsync(db, b, ct);
        }
        if (await controls.FeatureAsync("transfers", ct))
        {
            var steps = await db.Steps.Where(s => (s.Status == "pending" || s.Status == "sending") && (s.NextAttemptAt == null || s.NextAttemptAt <= now)).Take(20).ToListAsync(ct);
            foreach (var s in steps)
            {
                var r = await db.Requests.FirstAsync(x => x.Id == s.RequestId, ct);
                if (r.Kind == "transfer") { await TransferService.ExecuteAsync(db, syarah, r, ct); n++; }
            }
        }
        return n;
    }
}
