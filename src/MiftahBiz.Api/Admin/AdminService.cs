using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using MiftahBiz.Api.Assist;
using MiftahBiz.Api.Data;
using MiftahBiz.Api.Infra;
using MiftahBiz.Api.Services;
using MiftahBiz.Api.Syarah;

namespace MiftahBiz.Api.Admin;

public record StaffCtx(string Id, string Name, string Role)
{
    public bool IsAdmin => Role == "admin";
    public void RequireAdmin() { if (!IsAdmin) throw new AppError(403, "forbidden", "هذا الإجراء لمدير التجربة فقط."); }
}

/// <summary>بوابة أدمن مفتاح: التجربة حسب الشركة، متابعة الطلبات، التكاملات، الطوارئ، التكلفة، والسجل</summary>
public class AdminService(MiftahDb db, Controls controls, AuditLog audit, IConfiguration cfg, ISyarahClient syarah, MessageRouter router, IEnumerable<IAiProvider> ai, IServiceScopeFactory sf)
{
    public async Task SeedAsync(CancellationToken ct)
    {
        if (!await db.Staff.AnyAsync(ct))
        {
            db.Staff.Add(new Staff { Id = "ADM-1", Name = "مدير تجربة مفتاح", Role = "admin" });
            db.Staff.Add(new Staff { Id = "SUP-1", Name = "موظف الدعم", Role = "support" });
            await db.SaveChangesAsync(ct);
        }
        if (cfg.GetValue("Miftah:TestEnvironment", true))
            foreach (var (id, name, on) in new[] { ("C-1001", "شركة النخبة للنقل", true), ("C-1002", "مؤسسة الرواد للتوزيع", true) })
                if (!await db.Companies.AnyAsync(c => c.Id == id, ct))
                {
                    db.Companies.Add(new CompanySettings { Id = id, Name = name, PilotEnabled = on, PilotStartedAt = DateTimeOffset.UtcNow, CreatedAt = DateTimeOffset.UtcNow });
                    await db.SaveChangesAsync(ct);
                }
    }

    // ---------------- لوحة التجربة: الدقة والوقت والتكلفة ----------------
    public async Task<object> OverviewAsync(DateTimeOffset? since, CancellationToken ct)
    {
        var since0 = since ?? DateTimeOffset.UtcNow.AddDays(-14);
        var companies = await db.Companies.AsNoTracking().OrderBy(c => c.Id).ToListAsync(ct);
        var reqs = await db.Requests.AsNoTracking().Where(r => r.CreatedAt >= since0).ToListAsync(ct);
        var aiCalls = await db.AiCalls.AsNoTracking().Where(a => a.At >= since0).ToListAsync(ct);
        var msgs = await db.Outbox.AsNoTracking().Where(o => o.CreatedAt >= since0).ToListAsync(ct);
        var rows = await db.ImportRows.Join(db.ImportBatches.Where(b => b.CreatedAt >= since0 && b.Status != "draft"), row => row.BatchId, b => b.Id, (row, b) => new { b.CompanyId, row.Status }).ToListAsync(ct);
        var runs = await db.ReportRuns.AsNoTracking().Where(x => x.CreatedAt >= since0).ToListAsync(ct);
        var monthStart = new DateTimeOffset(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var baseline = new Dictionary<string, double>
        {
            ["statement"] = cfg.GetValue("Pilot:BaselineMinutes:statement", 4.0), ["report_now"] = cfg.GetValue("Pilot:BaselineMinutes:report_now", 5.0),
            ["report_schedule"] = cfg.GetValue("Pilot:BaselineMinutes:report_schedule", 6.0), ["vehicles_import"] = cfg.GetValue("Pilot:BaselineMinutes:vehicle", 1.5),
        };
        object Stats(string? cid)
        {
            var rq = reqs.Where(r => cid == null || r.CompanyId == cid).ToList();
            var service = rq.Where(r => r.Kind != "chat").ToList();
            var done = service.Where(r => r.Status == "completed").ToList();
            var aiCost = aiCalls.Where(a => cid == null || a.CompanyId == cid).Sum(a => a.CostSar);
            var msgCost = msgs.Where(m => (cid == null || m.CompanyId == cid) && m.Status == "sent").Sum(m => m.CostSar);
            var monthCost = aiCalls.Where(a => (cid == null || a.CompanyId == cid) && a.At >= monthStart).Sum(a => a.CostSar) + msgs.Where(m => (cid == null || m.CompanyId == cid) && m.SentAt >= monthStart).Sum(m => m.CostSar);
            var fu = rq.Where(r => r.FirstUsefulMs is not null).Select(r => r.FirstUsefulMs!.Value).OrderBy(x => x).ToList();
            var st = service.Where(r => r.Kind == "statement" && r.Reconciled is not null).ToList();
            var rw = rows.Where(x => cid == null || x.CompanyId == cid).ToList();
            var rn = runs.Where(x => cid == null || x.CompanyId == cid).ToList();
            double saved = 0;
            foreach (var r in done)
            {
                if (!baseline.TryGetValue(r.Kind, out var bmin)) continue;
                var target = r.Kind == "vehicles_import" ? bmin * Math.Max(1, r.Units) : bmin;
                var actual = ((r.CompletedAt ?? r.UpdatedAt) - r.CreatedAt).TotalMinutes;
                saved += Math.Max(0, target - Math.Min(actual, target));
            }
            var withoutModel = rq.Count == 0 ? (double?)null : 100.0 * rq.Count(r => r.ResolvedBy is "button" or "rules") / rq.Count;
            var accuracyParts = new List<double>();
            if (st.Count > 0) accuracyParts.Add(100.0 * st.Count(r => r.Reconciled == true) / st.Count);
            var attempted = rw.Count(x => x.Status is "saved" or "failed");
            if (attempted > 0) accuracyParts.Add(100.0 * rw.Count(x => x.Status == "saved") / attempted);
            var runsDone = rn.Count(x => x.Status is "sent" or "failed");
            if (runsDone > 0) accuracyParts.Add(100.0 * rn.Count(x => x.Status == "sent") / runsDone);
            return new
            {
                requests = service.Count, completed = done.Count, failed = service.Count(r => r.Status == "failed"), partial = service.Count(r => r.Status == "partial"),
                inProgress = service.Count(r => r.Status is "queued" or "running"),
                byKind = service.GroupBy(r => r.Kind).ToDictionary(g => g.Key, g => g.Count()),
                aiCostSar = Math.Round(aiCost, 4), msgCostSar = Math.Round(msgCost, 4), totalCostSar = Math.Round(aiCost + msgCost, 4),
                monthCostSar = Math.Round(monthCost, 4),
                costPerCompletedSar = done.Count == 0 ? (decimal?)null : Math.Round((aiCost + msgCost) / done.Count, 4),
                withoutModelPct = withoutModel is null ? (double?)null : Math.Round(withoutModel.Value, 1),
                aiCalls = aiCalls.Count(a => cid == null || a.CompanyId == cid), aiFailures = aiCalls.Count(a => (cid == null || a.CompanyId == cid) && !a.Ok),
                firstUsefulP50Ms = Pct(fu, 0.5), firstUsefulP90Ms = Pct(fu, 0.9),
                statementsReconciledPct = st.Count == 0 ? (double?)null : Math.Round(100.0 * st.Count(r => r.Reconciled == true) / st.Count, 1),
                vehiclesSaved = rw.Count(x => x.Status == "saved"), vehiclesFailed = rw.Count(x => x.Status == "failed"),
                reportRunsSent = rn.Count(x => x.Status == "sent"), reportRunsFailed = rn.Count(x => x.Status == "failed"),
                accuracyPct = accuracyParts.Count == 0 ? (double?)null : Math.Round(accuracyParts.Min(), 1),
                minutesSaved = Math.Round(saved, 1)
            };
        }
        var perCompany = companies.Select(c =>
        {
            dynamic s = Stats(c.Id);
            string decision = !c.PilotEnabled ? "غير مفعلة" :
                (int)s.completed < 5 ? "بيانات غير كافية" :
                (s.accuracyPct is double acc && acc < cfg.GetValue("Pilot:MinAccuracyPct", 99.0)) ? "راجع الدقة قبل التوسع" :
                (decimal)s.monthCostSar >= c.CostCapSar ? "تجاوز سقف التكلفة" :
                (double)s.minutesSaved <= 0 ? "لا وقت موفر بعد" : "يوصى بالتوسع";
            return new { c.Id, c.Name, c.PilotEnabled, c.Services, c.CostCapSar, c.AllowAi, c.AllowAiFallback, stats = s, decision };
        }).ToList();
        return new { since = since0, totals = Stats(null), companies = perCompany, baselineMinutes = baseline };
    }
    static int? Pct(List<int> sorted, double p) => sorted.Count == 0 ? null : sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p * sorted.Count) - 1)];

    // ---------------- الشركات ----------------
    public async Task<object> UpdateCompanyAsync(StaffCtx s, string id, CompanyPatch p, CancellationToken ct)
    {
        s.RequireAdmin();
        if (string.IsNullOrWhiteSpace(p.Reason)) throw new AppError(422, "reason_required", "اكتب سبب التعديل.");
        var c = await db.Companies.FindAsync([id], ct) ?? throw new AppError(404, "not_found", "الشركة غير موجودة");
        var before = Json.S(new { c.PilotEnabled, c.Services, c.CostCapSar, c.AllowAi, c.AllowAiFallback });
        if (p.PilotEnabled is { } pe) { c.PilotEnabled = pe; if (pe) c.PilotStartedAt ??= DateTimeOffset.UtcNow; }
        if (p.Services is not null)
        {
            var allowed = new[] { "statement", "reports", "vehicles", "transfers" };
            if (p.Services.Any(x => !allowed.Contains(x))) throw new AppError(422, "bad_service", "خدمة غير معروفة");
            c.Services = string.Join(',', p.Services.Distinct());
        }
        if (p.CostCapSar is { } cap) { if (cap < 0 || cap > 100000) throw new AppError(422, "bad_cap", "سقف غير صالح"); c.CostCapSar = cap; }
        if (p.AllowAi is { } a) c.AllowAi = a;
        if (p.AllowAiFallback is { } f) c.AllowAiFallback = f;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(s.Id, s.Role, "company.update", id, id, p.Reason, detail: before + " → " + Json.S(new { c.PilotEnabled, c.Services, c.CostCapSar, c.AllowAi, c.AllowAiFallback }), ct: ct);
        return c;
    }

    // ---------------- الطلبات ----------------
    public async Task<object> RequestsAsync(StaffCtx s, string? status, string? company, string? kind, CancellationToken ct)
    {
        var q = db.Requests.AsNoTracking().Where(r => r.Kind != "chat" || r.ResolvedBy == "none");
        if (!string.IsNullOrEmpty(status)) q = status == "attention" ? q.Where(r => r.Status == "failed" || r.Status == "partial" || ((r.Status == "queued" || r.Status == "running") && r.UpdatedAt < DateTimeOffset.UtcNow.AddMinutes(-5))) : q.Where(r => r.Status == status);
        if (!string.IsNullOrEmpty(company)) q = q.Where(r => r.CompanyId == company);
        if (!string.IsNullOrEmpty(kind)) q = q.Where(r => r.Kind == kind);
        var list = await q.OrderByDescending(r => r.CreatedAt).Take(200).ToListAsync(ct);
        var names = await db.Companies.ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        return list.Select(r => new
        {
            r.Id, r.Ref, r.Kind, kindName = Requests.KindNames.GetValueOrDefault(r.Kind, r.Kind), r.Status, statusLabel = Requests.StatusLabel(r.Status), r.CompanyId,
            company = names.GetValueOrDefault(r.CompanyId), user = s.IsAdmin ? r.UserName : Initials(r.UserName), r.SyarahRef, r.Error, r.ErrorStep,
            r.ResolvedBy, r.AiProvider, cost = r.AiCostSar + r.MsgCostSar, r.FirstUsefulMs, r.CreatedAt, r.CompletedAt
        });
    }
    static string Initials(string name) => string.Join(" ", name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select((p, i) => i == 0 ? p : p[..1] + "."));

    public async Task<object> RequestDetailAsync(StaffCtx s, Guid id, CancellationToken ct)
    {
        var r = await db.Requests.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new AppError(404, "not_found", "الطلب غير موجود");
        var steps = await db.Steps.AsNoTracking().Where(x => x.RequestId == id).OrderBy(x => x.Seq).ToListAsync(ct);
        var batch = await db.ImportBatches.AsNoTracking().FirstOrDefaultAsync(b => b.RequestId == id, ct);
        var rows = batch is null ? [] : await db.ImportRows.AsNoTracking().Where(x => x.BatchId == batch.Id).OrderBy(x => x.RowNo).ToListAsync(ct);
        var calls = await db.AiCalls.AsNoTracking().Where(a => a.RequestId == id).OrderBy(a => a.At).ToListAsync(ct);
        var msgs = await db.Outbox.AsNoTracking().Where(o => o.RequestId == id).OrderBy(o => o.Id).ToListAsync(ct);
        var sched = await db.Schedules.AsNoTracking().FirstOrDefaultAsync(x => x.RequestId == id, ct);
        var runs = sched is null ? [] : await db.ReportRuns.AsNoTracking().Where(x => x.ScheduleId == sched.Id).OrderByDescending(x => x.Id).Take(20).ToListAsync(ct);
        // التسلسل الزمني من البداية إلى النتيجة
        var timeline = new List<object> { new { at = r.CreatedAt, step = "استلام الطلب", detail = $"{(r.Source == "button" ? "زر سريع" : "نص")} — فُهم عبر {ResolvedName(r.ResolvedBy)}", ok = true } };
        foreach (var c in calls) timeline.Add(new { at = c.At, step = $"استدعاء {c.Provider} ({c.Model}){(c.Fallback ? " — احتياطي" : "")}", detail = c.Ok ? $"{c.Ms}ms · {c.InputTokens}+{c.OutputTokens} رمز · {c.CostSar:0.####} ريال" : "فشل: " + c.Error, ok = c.Ok });
        if (r.FirstUsefulMs is not null) timeline.Add(new { at = r.CreatedAt.AddMilliseconds(r.FirstUsefulMs.Value), step = "أول رد مفيد", detail = $"{r.FirstUsefulMs}ms", ok = true });
        foreach (var st in steps) timeline.Add(new { at = st.StartedAt ?? r.CreatedAt, step = "خطوة " + st.Name, detail = $"{st.Status} · محاولات {st.Attempts}{(st.Error is null ? "" : " · " + st.Error)}", ok = st.Status == "done" });
        if (batch?.ConfirmedAt is not null) timeline.Add(new { at = batch.ConfirmedAt.Value, step = "اعتماد العميل للدفعة", detail = $"{rows.Count(x => x.Status is "saved" or "failed" or "queued" or "sending")} صف للحفظ", ok = true });
        foreach (var m in msgs) timeline.Add(new { at = m.SentAt ?? m.CreatedAt, step = $"رسالة {(m.Channel == "whatsapp" ? "واتساب" : "إيميل")}", detail = $"{m.Status} → {Ids.Mask(m.Channel, m.To)}", ok = m.Status == "sent" });
        if (r.CompletedAt is not null || r.Status is "failed" or "partial") timeline.Add(new { at = r.CompletedAt ?? r.UpdatedAt, step = "النتيجة", detail = Requests.StatusLabel(r.Status) + (r.SyarahRef is null ? "" : " · " + r.SyarahRef) + (r.Error is null ? "" : " · " + r.Error), ok = r.Status == "completed" });
        return new
        {
            request = new
            {
                r.Id, r.Ref, r.Kind, kindName = Requests.KindNames.GetValueOrDefault(r.Kind, r.Kind), r.Status, statusLabel = Requests.StatusLabel(r.Status), r.CompanyId,
                user = s.IsAdmin ? r.UserName : Initials(r.UserName), userId = s.IsAdmin ? r.UserId : null,
                input = r.InputText is null ? null : s.IsAdmin ? r.InputText : AiRouter.Redact(r.InputText),
                @params = s.IsAdmin && r.ParamsJson is not null ? (object?)Json.E(r.ParamsJson) : null, r.SyarahRef, r.Error, r.ErrorStep, r.ResolvedBy, r.AiProvider, r.AiCostSar, r.MsgCostSar, r.FirstUsefulMs, r.Reconciled, r.CreatedAt, r.CompletedAt
            },
            timeline = timeline.OrderBy(t => ((dynamic)t).at),
            retry = RetryHint(r, rows.Select(x => (x.Status, x.Retryable)).ToList(), steps, runs),
            rows = rows.Select(x => new { x.RowNo, plate = s.IsAdmin ? x.PlateDisplay : Mask(x.PlateDisplay), x.BranchId, x.Status, x.Issues, x.Error, x.Retryable, x.Attempts, x.SyarahVehicleId, x.OperationRef }),
            messages = msgs.Select(m => new { m.Id, m.Channel, to = Ids.Mask(m.Channel, m.To), m.Status, m.Attempts, m.Error, m.CostSar, m.SentAt }),
            schedule = sched is null ? null : new { sched.Ref, sched.Status, sched.Frequency, sched.TimeOfDay, sched.Channel, nextRun = Riyadh.Fmt(sched.NextRunAt), sched.PausedReason },
            runs = runs.Select(x => new { x.Id, x.PeriodKey, x.Status, x.Attempts, x.Error, x.DoneAt })
        };
    }
    static string Mask(string plate) => plate.Length <= 3 ? plate : plate[..^3] + "•••";
    static string ResolvedName(string r) => r switch { "button" => "زر بلا نموذج", "rules" => "قواعد اللهجة بلا نموذج", "ai" => "نموذج ذكاء اصطناعي", _ => "تعذر الفهم" };
    static object RetryHint(Request r, List<(string Status, bool Retryable)> rows, List<RequestStep> steps, List<ReportRun> runs)
    {
        if (r.Kind == "vehicles_import" && rows.Any(x => x.Status == "failed" && x.Retryable)) return new { can = true, what = $"إعادة {rows.Count(x => x.Status == "failed" && x.Retryable)} صف متعثر بسبب الاتصال", step = "create_vehicle" };
        if (r.Kind == "vehicles_import" && rows.Any(x => x.Status == "failed")) return new { can = false, what = "الصفوف المتعثرة رفضتها قواعد سيارة آب وتحتاج تصحيحًا من العميل", step = "create_vehicle" };
        if (r.Kind == "transfer" && steps.Any(x => x.Status == "unknown")) return new { can = true, what = "التحقق من نتيجة التوزيع الأصلي في سيارة آب ثم الاستكمال (لا يُعاد الإرسال إن كان نُفّذ)", step = "submit_transfer" };
        if (r.Kind == "report_schedule" && runs.Any(x => x.Status == "failed")) return new { can = true, what = "إعادة تشغيل التقرير المتعثر للفترة نفسها (بدون تكرار الرسائل المرسلة)", step = "report_run" };
        if (r.Status == "failed" && r.Kind is "statement" or "report_now") return new { can = false, what = "قراءة فورية — يعيدها العميل بضغطة من المحادثة؛ لا يوجد إجراء معلق", step = r.ErrorStep };
        return new { can = false, what = "لا توجد خطوة تحتاج إعادة محاولة", step = (string?)null };
    }

    public async Task<object> RetryAsync(StaffCtx s, Guid id, string reason, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new AppError(422, "reason_required", "اكتب سبب إعادة المحاولة.");
        var r = await db.Requests.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new AppError(404, "not_found", "الطلب غير موجود");
        string result;
        if (r.Kind == "vehicles_import")
        {
            var b = await db.ImportBatches.FirstAsync(x => x.RequestId == id, ct);
            result = $"{await ImportService.RequeueFailedAsync(db, b, r, ct)} صف أعيد للطابور";
        }
        else if (r.Kind == "transfer")
        {
            var st = await db.Steps.FirstOrDefaultAsync(x => x.RequestId == id && x.Status == "unknown", ct) ?? throw new AppError(422, "nothing_to_retry", "لا توجد خطوة معلقة.");
            st.Status = "sending"; st.Attempts = 0; st.NextAttemptAt = null; r.Status = "running"; // «sending» = تحقق من النتيجة الأصلية أولًا
            await db.SaveChangesAsync(ct);
            await TransferService.ExecuteAsync(db, syarah, r, ct);
            result = Requests.StatusLabel(r.Status) + (r.SyarahRef is null ? "" : " · " + r.SyarahRef);
        }
        else if (r.Kind == "report_schedule")
        {
            var sched = await db.Schedules.FirstAsync(x => x.RequestId == id, ct);
            var failed = await db.ReportRuns.Where(x => x.ScheduleId == sched.Id && x.Status == "failed").ToListAsync(ct);
            if (failed.Count == 0) throw new AppError(422, "nothing_to_retry", "لا توجد تشغيلات متعثرة.");
            foreach (var x in failed) { x.Status = "pending"; x.Attempts = 0; }
            await db.SaveChangesAsync(ct);
            await ReportService.TickAsync(sf, TimeProvider.System, ct);
            result = $"{failed.Count} تشغيل أعيد";
        }
        else throw new AppError(422, "not_retryable", "هذا الطلب لا يحتوي خطوة قابلة لإعادة المحاولة من الدعم.");
        await audit.WriteAsync(s.Id, s.Role, "request.retry", r.Ref, r.CompanyId, reason, detail: result, ct: ct);
        return new { ok = true, result };
    }

    // ---------------- التكاملات ----------------
    public async Task<object> IntegrationsAsync(CancellationToken ct)
    {
        var checks = await db.HealthChecks.AsNoTracking().OrderBy(h => h.Name).ToListAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var schedules = await db.Schedules.AsNoTracking().Where(x => x.Status != "stopped").ToListAsync(ct);
        var names = await db.Companies.ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var runs = await db.ReportRuns.AsNoTracking().OrderByDescending(x => x.Id).Take(30).ToListAsync(ct);
        return new
        {
            checks = checks.Select(h => new { key = h.Name, name = HealthMonitor.Names.GetValueOrDefault(h.Name, h.Name), h.Ok, h.Detail, h.Ms, h.At, h.LastOkAt }),
            messaging = router.Status(),
            ai = ai.Select(p => new { p.Name, p.Configured }),
            schedules = new
            {
                active = schedules.Count(x => x.Status == "active"), paused = schedules.Count(x => x.Status == "paused"),
                overdue = schedules.Count(x => x.Status == "active" && x.NextRunAt < now.AddMinutes(-5)),
                list = schedules.OrderBy(x => x.NextRunAt).Select(x => new { x.Id, x.Ref, company = names.GetValueOrDefault(x.CompanyId), x.Status, x.PausedReason, freq = ReportService.FreqNames[x.Frequency], x.TimeOfDay, x.Channel, next = Riyadh.Fmt(x.NextRunAt), last = x.LastRunAt })
            },
            recentRuns = runs.Select(x => new { x.Id, company = names.GetValueOrDefault(x.CompanyId), x.PeriodKey, x.Status, x.Attempts, x.Error, x.DoneAt })
        };
    }

    // ---------------- الطوارئ ----------------
    public async Task<object> ControlsAsync(CancellationToken ct)
    {
        var all = await db.Controls.AsNoTracking().ToListAsync(ct);
        var s = await controls.AiAsync(cfg, ct);
        return new
        {
            features = Controls.Features.Select(f => { var c = all.FirstOrDefault(x => x.Key == "feature." + f); return new { key = f, name = Controls.FeatureNames[f], on = c?.Value != "off", c?.Reason, c?.UpdatedBy, c?.UpdatedAt }; }),
            maintenance = all.FirstOrDefault(x => x.Key == "maintenance" && x.Value != "off")?.Value,
            ai = s, providers = ai.Select(p => new { p.Name, p.Configured })
        };
    }
    public async Task<object> ImpactAsync(string key, CancellationToken ct)
    {
        var inFlight = await db.Requests.CountAsync(r => r.Status == "queued" || r.Status == "running", ct);
        return key switch
        {
            "vehicles" => new { text = $"{await db.ImportRows.CountAsync(r => r.Status == "queued" || r.Status == "sending", ct)} صف مركبة في الطابور سيتوقف ويُستكمل عند الإعادة. العملاء لن يتمكنوا من رفع ملفات جديدة." },
            "scheduler" => new { text = $"{await db.Schedules.CountAsync(x => x.Status == "active", ct)} جدول فعال. التشغيلات المستحقة أثناء الإيقاف تُستكمل عند الإعادة (تشغيل واحد لكل فترة)." },
            "sending" => new { text = $"{await db.Outbox.CountAsync(o => o.Status == "pending", ct)} رسالة بانتظار الإرسال ستبقى محفوظة وتُرسل عند الإعادة." },
            "portal" => new { text = "قائمة خدمات البوابة الأخرى (المركبات، السائقين، حظر المحطات، الرحلات، الفواتير، التقارير، المستخدمين، الدعم…) تتوقف برسالة توجّه للبوابة. كشف الحساب والتقارير وإضافة المركبات لا تتأثر." },
            "vehicle_photo" => new { text = "زر «من صورة الاستمارة» يتوقف برسالة واضحة، والإضافة اليدوية وملف Excel تعمل كالمعتاد. لا يتأثر شيء محفوظ." },
            "ai" => new { text = "الرسائل الحرة ستُفهم بالقواعد فقط، وما لا تفهمه القواعد يُسأل العميل عنه بالأزرار. الأزرار تعمل كالمعتاد." },
            "transfers" => new { text = $"{await db.Steps.CountAsync(x => x.Status == "pending" || x.Status == "sending", ct)} عملية توزيع معلقة ستتوقف وتُستكمل عند الإعادة." },
            _ => new { text = $"الخدمة ستتوقف للعملاء برسالة واضحة. {inFlight} طلب قيد التنفيذ يبقى محفوظًا." }
        };
    }
    public async Task<object> SetControlAsync(StaffCtx s, ControlChange c, CancellationToken ct)
    {
        s.RequireAdmin();
        if (string.IsNullOrWhiteSpace(c.Reason)) throw new AppError(422, "reason_required", "اكتب سبب الإجراء.");
        string key, value;
        if (c.Key == "maintenance") { key = "maintenance"; value = string.IsNullOrWhiteSpace(c.Value) || c.Value == "off" ? "off" : c.Value!; }
        else if (c.Key == "ai.primary")
        {
            if (c.Value is not ("openai" or "anthropic")) throw new AppError(422, "bad_value", "مزود غير معروف");
            var cur = await controls.AiAsync(cfg, ct);
            await controls.SetAsync("ai.settings", Json.S(cur with { Primary = c.Value }), c.Reason, s.Id, ct);
            await audit.WriteAsync(s.Id, s.Role, "ai.switch_primary", c.Value, reason: c.Reason, ct: ct);
            return await ControlsAsync(ct);
        }
        else if (Controls.Features.Contains(c.Key)) { key = "feature." + c.Key; value = c.Value == "off" ? "off" : "on"; }
        else throw new AppError(422, "bad_key", "مفتاح غير معروف");
        await controls.SetAsync(key, value, c.Reason, s.Id, ct);
        await audit.WriteAsync(s.Id, s.Role, "control." + key, value, reason: c.Reason, ct: ct);
        return await ControlsAsync(ct);
    }
    public async Task<object> SetAiAsync(StaffCtx s, AiSettings a, string reason, CancellationToken ct)
    {
        s.RequireAdmin();
        if (string.IsNullOrWhiteSpace(reason)) throw new AppError(422, "reason_required", "اكتب سبب التعديل.");
        if (a.TimeoutSeconds is < 2 or > 60 || a.MaxCostPerRequestSar < 0 || a.GlobalMonthlyCapSar < 0 || a.Primary is not ("openai" or "anthropic")) throw new AppError(422, "bad_settings", "إعدادات غير صالحة");
        await controls.SetAsync("ai.settings", Json.S(a), reason, s.Id, ct);
        await audit.WriteAsync(s.Id, s.Role, "ai.settings", $"{a.Primary} {a.AnthropicModel}/{a.OpenAiModel} {a.TimeoutSeconds}s", reason: reason, ct: ct);
        return a;
    }

    // ---------------- الرسائل ----------------
    public async Task<object> OutboxAsync(StaffCtx s, CancellationToken ct) =>
        (await db.Outbox.AsNoTracking().OrderByDescending(o => o.Id).Take(100).ToListAsync(ct))
        .Select(o => new { o.Id, o.CompanyId, o.Channel, to = Ids.Mask(o.Channel, o.To), o.Subject, o.Status, o.Attempts, o.Error, o.CostSar, o.CreatedAt, o.SentAt, provider = o.ProviderRef });
    public async Task<object> ResolveOutboxAsync(StaffCtx s, long id, string action, string reason, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new AppError(422, "reason_required", "اكتب السبب.");
        var o = await db.Outbox.FindAsync([id], ct) ?? throw new AppError(404, "not_found", "الرسالة غير موجودة");
        if (o.Status is not ("unknown" or "failed")) throw new AppError(409, "bad_state", "الرسالة ليست معلقة.");
        if (action == "mark_sent") { o.Status = "sent"; o.SentAt ??= DateTimeOffset.UtcNow; }
        else if (action == "resend") { o.Status = "pending"; o.Attempts = 0; }
        else throw new AppError(400, "bad_action", "إجراء غير معروف");
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(s.Id, s.Role, "outbox." + action, o.Id.ToString(), o.CompanyId, reason, ct: ct);
        return new { ok = true };
    }

    public async Task<object> AuditAsync(StaffCtx s, CancellationToken ct) =>
        await db.Audit.AsNoTracking().OrderByDescending(a => a.Id).Take(300).Select(a => new { a.At, actor = a.Actor, a.Role, a.Action, a.Target, a.CompanyId, a.Reason, a.Result, a.Detail }).ToListAsync(ct);
}

public record CompanyPatch(bool? PilotEnabled, string[]? Services, decimal? CostCapSar, bool? AllowAi, bool? AllowAiFallback, string Reason);
public record ControlChange(string Key, string? Value, string Reason);

/// <summary>فحص دوري للتكاملات مع وقت آخر فحص ناجح</summary>
public class HealthMonitor(IServiceScopeFactory sf, IConfiguration cfg, ILogger<HealthMonitor> log) : BackgroundService
{
    public static readonly Dictionary<string, string> Names = new()
    {
        ["database"] = "قاعدة البيانات", ["syarah"] = "سيارة آب", ["openai"] = "OpenAI", ["anthropic"] = "Claude", ["email"] = "الإيميل", ["whatsapp"] = "واتساب", ["scheduler"] = "التقارير المجدولة"
    };
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await RunOnceAsync(sf, ct); } catch (Exception e) when (!ct.IsCancellationRequested) { log.LogWarning(e, "health"); }
            await Task.Delay(TimeSpan.FromSeconds(cfg.GetValue("Health:IntervalSeconds", 60)), ct).ContinueWith(_ => { });
        }
    }
    public static async Task RunOnceAsync(IServiceScopeFactory sf, CancellationToken ct)
    {
        using var scope = sf.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<MiftahDb>();
        async Task Rec(string name, Func<Task<(bool, string)>> probe)
        {
            var sw = Stopwatch.StartNew(); bool ok; string detail;
            try { (ok, detail) = await probe(); } catch (Exception e) { ok = false; detail = e.GetType().Name; }
            var h = await db.HealthChecks.FindAsync([name], ct);
            if (h is null) db.HealthChecks.Add(h = new HealthCheck { Name = name });
            h.Ok = ok; h.Detail = detail; h.Ms = (int)sw.ElapsedMilliseconds; h.At = DateTimeOffset.UtcNow; if (ok) h.LastOkAt = h.At;
            await db.SaveChangesAsync(ct);
        }
        await Rec("database", async () => (await db.Database.CanConnectAsync(ct), "PostgreSQL"));
        await Rec("syarah", async () => (await sp.GetRequiredService<ISyarahClient>().HealthAsync(ct), sp.GetRequiredService<IConfiguration>()["Syarah:BaseUrl"] ?? ""));
        foreach (var p in sp.GetRequiredService<IEnumerable<IAiProvider>>())
        {
            var last = await db.AiCalls.Where(a => a.Provider == p.Name).OrderByDescending(a => a.Id).FirstOrDefaultAsync(ct);
            await Rec(p.Name, () => Task.FromResult(p is FakeProvider ? (true, "محاكاة (Ai:Fake) — لا يُستدعى مزود حقيقي") : !p.Configured ? (false, "لا يوجد مفتاح في أسرار البيئة") : last is null ? (true, "مضبوط — لا استدعاءات بعد") : (last.Ok, $"آخر استدعاء {(last.Ok ? "ناجح" : "فشل: " + last.Error)} {Riyadh.Fmt(last.At)}")));
        }
        var router = sp.GetRequiredService<MessageRouter>();
        foreach (var ch in new[] { "email", "whatsapp" })
        {
            var since = DateTimeOffset.UtcNow.AddHours(-24);
            var failed = await db.Outbox.CountAsync(o => o.Channel == ch && (o.Status == "failed" || o.Status == "unknown") && o.CreatedAt > since, ct);
            var name = router.For(ch).Name;
            await Rec(ch, () => Task.FromResult((failed == 0, (name == "test_inbox" ? "صندوق مستلم الاختبار (لا مزود حقيقي مضبوط)" : name) + (failed > 0 ? $" · {failed} متعثرة خلال 24 ساعة" : ""))));
        }
        var overdue = await db.Schedules.CountAsync(x => x.Status == "active" && x.NextRunAt < DateTimeOffset.UtcNow.AddMinutes(-5), ct);
        var failedRuns = await db.ReportRuns.CountAsync(x => x.Status == "failed", ct);
        await Rec("scheduler", () => Task.FromResult((overdue == 0 && failedRuns == 0, $"{overdue} متأخر · {failedRuns} تشغيل متعثر")));
    }
}
