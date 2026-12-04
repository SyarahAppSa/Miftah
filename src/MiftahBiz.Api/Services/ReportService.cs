using MiftahBiz.Api.Assist;
using Microsoft.EntityFrameworkCore;
using MiftahBiz.Api.Auth;
using MiftahBiz.Api.Data;
using MiftahBiz.Api.Infra;
using MiftahBiz.Api.Syarah;

namespace MiftahBiz.Api.Services;

public record ScheduleInput(string Frequency, string? Time, int? DayOfWeek, int? DayOfMonth, string Channel, int[] RecipientIds, string? Branch);

/// <summary>
/// تقارير الاستهلاك: فوري، أو مجدول يومي/أسبوعي/شهري بتوقيت الرياض على الإيميل أو واتساب للمستلمين المعتمدين في سيارة آب.
/// كل تشغيل لفترة يُسجّل مرة واحدة (ScheduleId+PeriodKey فريد)، وكل رسالة بمفتاح فريد، فلا يتكرر الإرسال.
/// </summary>
public class ReportService(MiftahDb db, ISyarahClient syarah, Requests requests, Controls controls, Outbox outbox, AuditLog audit, TimeProvider clock)
{
    public static readonly string[] DayNames = ["الأحد", "الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت"];
    public static readonly Dictionary<string, string> FreqNames = new() { ["daily"] = "يومي", ["weekly"] = "أسبوعي", ["monthly"] = "شهري", ["now"] = "فوري" };

    async Task GuardAsync(UserCtx u, CancellationToken ct)
    {
        u.RequireService("reports");
        if (!await controls.FeatureAsync("reports", ct)) throw new AppError(503, "feature_off", "خدمة التقارير متوقفة مؤقتًا. جرّب بعد قليل.");
        u.Require(Perm.ReportsView);
    }

    public async Task<object> NowAsync(UserCtx u, Request r, DateOnly? from, DateOnly? to, string? branch, string? label, CancellationToken ct)
    {
        await GuardAsync(u, ct);
        var b = u.BranchFor(branch);
        if (b == "main") b = null;
        var today = Riyadh.Today(clock);
        var f = from ?? new DateOnly(today.Year, today.Month, 1); var t = to ?? today;
        (f, t) = StatementService.Validate(f, t, today);
        r.ParamsJson = Json.S(new { from = f, to = t, branch = b });
        Consumption c;
        try { c = await syarah.ConsumptionAsync(u.UserId, u.CompanyId, f, t, b, ct); }
        catch (SyarahUnavailableException e) { requests.Fail(r, "fetch_consumption", e.Message); await db.SaveChangesAsync(ct); throw new AppError(503, "syarah_unavailable", e.Message + ". أعد المحاولة بعد قليل."); }
        catch (SyarahRuleException e) { requests.Fail(r, "fetch_consumption", e.Message); await db.SaveChangesAsync(ct); throw new AppError(e.Status == 403 ? 403 : 422, e.Code, e.Message); }
        requests.MarkUseful(r, r.CreatedAt);
        requests.Complete(r, null, Totals(c));
        await db.SaveChangesAsync(ct);
        return new
        {
            type = "report", request = Requests.View(r), period = new { from = f, to = t, label = label ?? $"من {Riyadh.D(f)} إلى {Riyadh.D(t)}" },
            scope = new { id = b ?? "all", label = u.ScopeLabel(b) }, totals = Totals(c), byBranch = c.ByBranch,
            canSchedule = u.Can(Perm.ReportsSchedule)
        };
    }
    static object Totals(Consumption c) => new { c.TotalAmount, c.TotalLiters, c.FillCount, topBranch = c.TopBranch, topVehicle = c.TopVehicle };

    /// <summary>بيانات نموذج الجدولة: المستلمون المعتمدون والقنوات المفعلة والفروع</summary>
    public async Task<object> FormAsync(UserCtx u, Intent? hint, CancellationToken ct)
    {
        await GuardAsync(u, ct);
        u.Require(Perm.ReportsSchedule);
        var rl = await syarah.RecipientsAsync(u.CompanyId, ct);
        return new
        {
            type = "schedule_form",
            channels = rl.Channels,
            recipients = rl.Recipients.Select(x => new { x.Id, x.Name, x.Channel, address = Ids.Mask(x.Channel, x.Address), x.Verified, mine = x.UserId == u.UserId }),
            branches = u.Scope is null ? u.Branches.Prepend(new Branch("all", "كل الشركة", "")) : u.Branches,
            defaults = new
            {
                frequency = hint?.Frequency is "daily" or "weekly" or "monthly" ? hint.Frequency : "weekly",
                time = hint?.Time ?? "08:00", dayOfWeek = hint?.DayOfWeek ?? 0, dayOfMonth = 1,
                channel = hint?.Channel ?? "email", branch = hint?.Branch ?? (u.Scope?.Length == 1 ? u.Scope[0] : "all")
            },
            days = DayNames
        };
    }

    record Resolved(string Frequency, TimeOnly Time, int DayOfWeek, int DayOfMonth, string Channel, List<Recipient> Recipients, string? Branch);
    async Task<Resolved> ResolveAsync(UserCtx u, ScheduleInput i, CancellationToken ct)
    {
        await GuardAsync(u, ct);
        u.Require(Perm.ReportsSchedule);
        if (i.Frequency is not ("daily" or "weekly" or "monthly")) throw new AppError(422, "invalid_frequency", "اختر يومي أو أسبوعي أو شهري.");
        if (!TimeOnly.TryParseExact(i.Time ?? "08:00", "HH:mm", out var time)) throw new AppError(422, "invalid_time", "وقت الإرسال غير صالح (مثال 08:00).");
        var dow = i.DayOfWeek ?? 0; var dom = i.DayOfMonth ?? 1;
        if (dow is < 0 or > 6) throw new AppError(422, "invalid_day", "يوم الأسبوع غير صالح.");
        if (dom is < 1 or > 28) throw new AppError(422, "invalid_day", "يوم الشهر من 1 إلى 28.");
        if (i.Channel is not ("email" or "whatsapp")) throw new AppError(422, "invalid_channel", "اختر الإيميل أو واتساب.");
        var b = u.BranchFor(i.Branch);
        if (b == "main") b = null;
        var rl = await syarah.RecipientsAsync(u.CompanyId, ct);
        if (i.Channel == "whatsapp" && !rl.Channels.Whatsapp) throw new AppError(422, "channel_off", "قناة واتساب غير مفعلة لشركتك في سيارة آب.");
        if (i.Channel == "email" && !rl.Channels.Email) throw new AppError(422, "channel_off", "قناة الإيميل غير مفعلة لشركتك.");
        if (i.RecipientIds.Length == 0) throw new AppError(422, "no_recipients", "اختر مستلمًا واحدًا على الأقل.");
        var chosen = new List<Recipient>();
        foreach (var id in i.RecipientIds.Distinct())
        {
            var rc = rl.Recipients.FirstOrDefault(x => x.Id == id) ?? throw new AppError(422, "recipient_unknown", "المستلم غير موجود في قائمة سيارة آب المعتمدة.");
            if (!rc.Verified) throw new AppError(422, "recipient_unverified", $"المستلم «{rc.Name}» غير مؤكد في سيارة آب. أكّده من البوابة أولًا.");
            if (rc.Channel != i.Channel) throw new AppError(422, "recipient_channel", $"المستلم «{rc.Name}» مسجل على قناة أخرى.");
            chosen.Add(rc);
        }
        if (chosen.Count > 10) throw new AppError(422, "too_many", "الحد الأقصى 10 مستلمين.");
        return new(i.Frequency, time, dow, dom, i.Channel, chosen, b);
    }

    public static DateTimeOffset NextRun(string freq, TimeOnly time, int dow, int dom, DateTimeOffset nowUtc)
    {
        var local = nowUtc.ToOffset(Riyadh.Offset);
        var d = DateOnly.FromDateTime(local.DateTime);
        for (var i = 0; i < 400; i++, d = d.AddDays(1))
        {
            var ok = freq switch { "daily" => true, "weekly" => (int)d.DayOfWeek == dow, "monthly" => d.Day == dom, _ => false };
            if (!ok) continue;
            var at = Riyadh.At(d, time);
            if (at > nowUtc) return at;
        }
        throw new InvalidOperationException("no next run");
    }
    /// <summary>الفترة التي يغطيها تشغيل في تاريخ معين: اليومي = أمس، الأسبوعي = الأسبوع السابق (أحد-سبت)، الشهري = الشهر السابق</summary>
    public static (DateOnly From, DateOnly To) PeriodFor(string freq, DateOnly runDay) => freq switch
    {
        "daily" => (runDay.AddDays(-1), runDay.AddDays(-1)),
        "weekly" => (runDay.AddDays(-(int)runDay.DayOfWeek - 7), runDay.AddDays(-(int)runDay.DayOfWeek - 1)),
        _ => (new DateOnly(runDay.Year, runDay.Month, 1).AddMonths(-1), new DateOnly(runDay.Year, runDay.Month, 1).AddDays(-1))
    };

    public async Task<object> PreviewAsync(UserCtx u, Request r, ScheduleInput i, CancellationToken ct)
    {
        var x = await ResolveAsync(u, i, ct);
        var next = NextRun(x.Frequency, x.Time, x.DayOfWeek, x.DayOfMonth, clock.GetUtcNow());
        var (pf, pt) = PeriodFor(x.Frequency, DateOnly.FromDateTime(next.ToOffset(Riyadh.Offset).DateTime));
        var (sf, st) = PeriodFor(x.Frequency, Riyadh.Today(clock));
        Consumption? sample = null;
        try { sample = await syarah.ConsumptionAsync(u.UserId, u.CompanyId, sf, st, x.Branch, ct); } catch (SyarahUnavailableException) { }
        r.Status = "preview";
        r.ParamsJson = Json.S(i);
        requests.MarkUseful(r, r.CreatedAt);
        await db.SaveChangesAsync(ct);
        return new
        {
            type = "schedule_preview", request = Requests.View(r),
            schedule = Describe(x.Frequency, x.Time.ToString("HH:mm"), x.DayOfWeek, x.DayOfMonth, x.Channel, x.Branch, u),
            recipients = x.Recipients.Select(c => new { c.Name, address = Ids.Mask(c.Channel, c.Address) }),
            nextRunAt = next, nextRunLocal = Riyadh.Fmt(next), nextCovers = new { from = pf, to = pt },
            sample = sample is null ? null : new { from = sf, to = st, totals = Totals(sample) }
        };
    }

    public async Task<object> ConfirmAsync(UserCtx u, Request r, CancellationToken ct)
    {
        if (r.Status != "preview") throw new AppError(409, "not_preview", "هذا الطلب ليس بانتظار الاعتماد.");
        var i = Json.D<ScheduleInput>(r.ParamsJson)!;
        var x = await ResolveAsync(u, i, ct); // تحقق ثانٍ عند الاعتماد: الصلاحية والمستلمون والقناة الآن
        await requests.ClaimAsync(r, "preview", "running", ct);
        var s = new ReportSchedule
        {
            Id = Guid.NewGuid(), Ref = Ids.Short("SC-"), RequestId = r.Id, CompanyId = u.CompanyId, CreatedBy = u.UserId, CreatedByName = u.S.UserName,
            Frequency = x.Frequency, TimeOfDay = x.Time.ToString("HH:mm"), DayOfWeek = x.DayOfWeek, DayOfMonth = x.DayOfMonth, Channel = x.Channel,
            RecipientsJson = Json.S(x.Recipients), BranchId = x.Branch, Status = "active",
            NextRunAt = NextRun(x.Frequency, x.Time, x.DayOfWeek, x.DayOfMonth, clock.GetUtcNow()), CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
        };
        db.Schedules.Add(s);
        requests.Complete(r, s.Ref, new { scheduleId = s.Id, s.Ref });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(u.UserId, "customer", "schedule.create", s.Ref, u.CompanyId, detail: $"{FreqNames[s.Frequency]} {s.TimeOfDay} {s.Channel}", ct: ct);
        return new { type = "schedule_saved", request = Requests.View(r), schedule = View(s, u) };
    }

    public object Describe(string freq, string time, int dow, int dom, string channel, string? branch, UserCtx u) => new
    {
        frequency = freq, frequencyName = FreqNames[freq], time, dayOfWeek = dow, dayName = DayNames[dow], dayOfMonth = dom,
        channel, channelName = channel == "whatsapp" ? "واتساب" : "الإيميل", branch = branch ?? "all", scopeLabel = u.ScopeLabel(branch),
        text = freq switch { "daily" => $"كل يوم الساعة {time}", "weekly" => $"كل يوم {DayNames[dow]} الساعة {time}", _ => $"يوم {dom} من كل شهر الساعة {time}" } + " بتوقيت الرياض"
    };
    public object View(ReportSchedule s, UserCtx u) => new
    {
        id = s.Id, @ref = s.Ref, status = s.Status, statusName = s.Status == "active" ? "فعّال" : s.Status == "paused" ? "موقوف" : "محذوف", pausedReason = s.PausedReason,
        createdBy = s.CreatedByName, nextRunAt = s.NextRunAt, nextRunLocal = s.Status == "active" ? Riyadh.Fmt(s.NextRunAt) : null, lastRunAt = s.LastRunAt,
        recipients = (Json.D<List<Recipient>>(s.RecipientsJson) ?? []).Select(c => new { c.Id, c.Name, address = Ids.Mask(c.Channel, c.Address) }),
        schedule = Describe(s.Frequency, s.TimeOfDay, s.DayOfWeek, s.DayOfMonth, s.Channel, s.BranchId, u)
    };

    IQueryable<ReportSchedule> Visible(UserCtx u) =>
        u.Scope is null ? db.Schedules.Where(s => s.CompanyId == u.CompanyId && s.Status != "stopped")
                        : db.Schedules.Where(s => s.CompanyId == u.CompanyId && s.Status != "stopped" && s.CreatedBy == u.UserId);

    public async Task<object> ListAsync(UserCtx u, CancellationToken ct)
    {
        await GuardAsync(u, ct);
        var list = await Visible(u).OrderBy(s => s.CreatedAt).ToListAsync(ct);
        return new { type = "schedules", schedules = list.Select(s => View(s, u)), canSchedule = u.Can(Perm.ReportsSchedule) };
    }

    public async Task<object> UpdateAsync(UserCtx u, Guid id, string action, ScheduleInput? input, CancellationToken ct)
    {
        await GuardAsync(u, ct);
        u.Require(Perm.ReportsSchedule);
        var s = await Visible(u).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new AppError(404, "not_found", "الجدول غير موجود");
        switch (action)
        {
            case "pause": s.Status = "paused"; s.PausedReason = "أوقفه " + u.S.UserName; break;
            case "resume":
                s.Status = "active"; s.PausedReason = null;
                s.NextRunAt = NextRun(s.Frequency, TimeOnly.Parse(s.TimeOfDay), s.DayOfWeek, s.DayOfMonth, clock.GetUtcNow()); break;
            case "delete": s.Status = "stopped"; break;
            case "edit":
                var x = await ResolveAsync(u, input ?? throw new AppError(400, "bad_request", "بيانات التعديل ناقصة"), ct);
                s.Frequency = x.Frequency; s.TimeOfDay = x.Time.ToString("HH:mm"); s.DayOfWeek = x.DayOfWeek; s.DayOfMonth = x.DayOfMonth; s.Channel = x.Channel;
                s.RecipientsJson = Json.S(x.Recipients); s.BranchId = x.Branch;
                if (s.Status == "active") s.NextRunAt = NextRun(x.Frequency, x.Time, x.DayOfWeek, x.DayOfMonth, clock.GetUtcNow());
                break;
            default: throw new AppError(400, "bad_request", "إجراء غير معروف");
        }
        s.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(u.UserId, "customer", "schedule." + action, s.Ref, u.CompanyId, ct: ct);
        return View(s, u);
    }

    public static string Message(string companyName, string scope, DateOnly from, DateOnly to, Consumption c, string scheduleRef) =>
        $"""
        تقرير استهلاك الوقود — {companyName}
        النطاق: {scope}
        الفترة: {Riyadh.D(from)} إلى {Riyadh.D(to)}

        إجمالي الصرف: {Money.Sar(c.TotalAmount)} ريال
        اللترات: {Money.N(c.TotalLiters)} لتر
        عدد التعبئات: {c.FillCount}
        أعلى فرع: {c.TopBranch?.Name ?? "—"} ({Money.Sar(c.TopBranch?.Amount ?? 0)} ريال)
        أعلى مركبة استهلاكًا: {c.TopVehicle?.Plate ?? "—"} ({Money.N(c.TopVehicle?.Liters ?? 0)} لتر)

        الأرقام من نظام سيارة آب. مرجع الجدول {scheduleRef}. لإيقاف التقرير أو تعديله افتح «مفتاح» في بوابة الشركات.
        """;

    /// <summary>
    /// تشغيل الجداول المستحقة: سطر تشغيل واحد لكل (جدول، فترة) ثم رسائل بمفاتيح فريدة. آمن لتكرار التشغيل ولإعادة الإقلاع.
    /// </summary>
    public static async Task<int> TickAsync(IServiceScopeFactory sf, TimeProvider clock, CancellationToken ct)
    {
        using var scope = sf.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MiftahDb>();
        var controls = scope.ServiceProvider.GetRequiredService<Controls>();
        if (!await controls.FeatureAsync("scheduler", ct)) return 0;
        var now = clock.GetUtcNow();
        var due = await db.Schedules.Where(s => s.Status == "active" && s.NextRunAt <= now).OrderBy(s => s.NextRunAt).Take(50).ToListAsync(ct);
        foreach (var s in due)
        {
            var runDay = DateOnly.FromDateTime(s.NextRunAt.ToOffset(Riyadh.Offset).DateTime);
            var (f, t) = PeriodFor(s.Frequency, runDay);
            var key = $"{Riyadh.D(f)}_{Riyadh.D(t)}";
            if (!await db.ReportRuns.AnyAsync(x => x.ScheduleId == s.Id && x.PeriodKey == key, ct))
                db.ReportRuns.Add(new ReportRun { ScheduleId = s.Id, CompanyId = s.CompanyId, PeriodKey = key, From = Riyadh.D(f), To = Riyadh.D(t), CreatedAt = now });
            s.LastRunAt = now;
            s.NextRunAt = NextRun(s.Frequency, TimeOnly.Parse(s.TimeOfDay), s.DayOfWeek, s.DayOfMonth, now);
            try { await db.SaveChangesAsync(ct); } catch (DbUpdateException) { db.ChangeTracker.Clear(); }
        }
        var runs = await db.ReportRuns.Where(x => (x.Status == "pending" || x.Status == "failed") && x.Attempts < 5).OrderBy(x => x.Id).Take(20).ToListAsync(ct);
        foreach (var run in runs) await ProcessRunAsync(scope.ServiceProvider, run, ct);
        return due.Count + runs.Count;
    }

    static async Task ProcessRunAsync(IServiceProvider sp, ReportRun run, CancellationToken ct)
    {
        var db = sp.GetRequiredService<MiftahDb>();
        var syarah = sp.GetRequiredService<ISyarahClient>();
        var outbox = sp.GetRequiredService<Outbox>();
        var s = await db.Schedules.FirstAsync(x => x.Id == run.ScheduleId, ct);
        var company = await db.Companies.FirstAsync(c => c.Id == s.CompanyId, ct);
        run.Attempts++;
        try
        {
            if (!company.PilotEnabled || !company.Has("reports")) { run.Status = "skipped"; run.Error = "الخدمة غير مفعلة للشركة"; await db.SaveChangesAsync(ct); return; }
            // صلاحية منشئ الجدول تُعاد مطابقتها مع سيارة آب قبل كل إرسال
            var ctx = await syarah.ContextAsync(s.CreatedBy, ct);
            if (ctx is null || !ctx.Permissions.Contains(Perm.ReportsSchedule) || (s.BranchId is not null && ctx.BranchScope is not null && !ctx.BranchScope.Contains(s.BranchId)) || (s.BranchId is null && ctx.BranchScope is not null))
            {
                run.Status = "skipped"; run.Error = "تغيّرت صلاحية منشئ الجدول في سيارة آب";
                s.Status = "paused"; s.PausedReason = run.Error;
                await db.SaveChangesAsync(ct); return;
            }
            var rl = await syarah.RecipientsAsync(s.CompanyId, ct);
            var c = await syarah.ConsumptionAsync(s.CreatedBy, s.CompanyId, DateOnly.Parse(run.From), DateOnly.Parse(run.To), s.BranchId, ct);
            run.TotalsJson = Json.S(Totals(c));
            var scopeLabel = s.BranchId is null ? "كل الشركة" : ctx.Branches.FirstOrDefault(b => b.Id == s.BranchId)?.Name ?? s.BranchId;
            var body = Message(company.Name, scopeLabel, DateOnly.Parse(run.From), DateOnly.Parse(run.To), c, s.Ref);
            foreach (var rc in Json.D<List<Recipient>>(s.RecipientsJson) ?? [])
            {
                var current = rl.Recipients.FirstOrDefault(x => x.Id == rc.Id);
                if (current is null || !current.Verified || (s.Channel == "whatsapp" && !rl.Channels.Whatsapp)) continue; // المستلم لم يعد معتمدًا
                await outbox.EnqueueAsync($"run:{run.Id}:r{rc.Id}", s.CompanyId, s.RequestId, run.Id, s.Channel, current.Address, $"تقرير استهلاك الوقود {run.From} — {run.To}", body, ct);
            }
            run.Status = "sent"; run.DoneAt = DateTimeOffset.UtcNow; run.Error = null;
        }
        catch (SyarahUnavailableException e) { run.Status = "failed"; run.Error = e.Message; }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>إرسال تقرير فوري للمستلمين (من بطاقة التقرير)</summary>
    public async Task<object> SendNowAsync(UserCtx u, Request r, int[] recipientIds, string channel, CancellationToken ct)
    {
        await GuardAsync(u, ct);
        u.Require(Perm.ReportsSchedule);
        if (r.Kind != "report_now" || r.Status != "completed") throw new AppError(409, "bad_state", "أنشئ التقرير أولًا.");
        var p = Json.E(r.ParamsJson) ?? throw new AppError(409, "bad_state", "أنشئ التقرير أولًا.");
        var x = await ResolveAsync(u, new ScheduleInput("daily", "08:00", 0, 1, channel, recipientIds, p.GetProperty("branch").GetString()), ct);
        var f = DateOnly.Parse(p.GetProperty("from").GetString()!); var t = DateOnly.Parse(p.GetProperty("to").GetString()!);
        var c = await syarah.ConsumptionAsync(u.UserId, u.CompanyId, f, t, x.Branch, ct);
        var run = await db.ReportRuns.FirstOrDefaultAsync(z => z.RequestId == r.Id, ct);
        if (run is null)
        {
            run = new ReportRun { RequestId = r.Id, CompanyId = u.CompanyId, PeriodKey = "adhoc:" + r.Id, From = Riyadh.D(f), To = Riyadh.D(t), Status = "sent", Attempts = 1, TotalsJson = Json.S(Totals(c)), CreatedAt = DateTimeOffset.UtcNow, DoneAt = DateTimeOffset.UtcNow };
            db.ReportRuns.Add(run); await db.SaveChangesAsync(ct);
        }
        var body = Message(u.S.CompanyName, u.ScopeLabel(x.Branch), f, t, c, r.Ref);
        var queued = 0;
        foreach (var rc in x.Recipients)
            if (await outbox.EnqueueAsync($"now:{r.Id}:r{rc.Id}", u.CompanyId, r.Id, run.Id, channel, rc.Address, $"تقرير استهلاك الوقود {Riyadh.D(f)} — {Riyadh.D(t)}", body, ct)) queued++;
        await audit.WriteAsync(u.UserId, "customer", "report.send_now", r.Ref, u.CompanyId, detail: $"{queued} رسالة {channel}", ct: ct);
        return new { type = "report_sent", queued, recipients = x.Recipients.Select(z => new { z.Name, address = Ids.Mask(z.Channel, z.Address) }), request = Requests.View(r) };
    }
}

public class ReportScheduler(IServiceScopeFactory sf, TimeProvider clock, ILogger<ReportScheduler> log, IConfiguration cfg) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var every = TimeSpan.FromSeconds(cfg.GetValue("Reports:TickSeconds", 30.0));
        while (!ct.IsCancellationRequested)
        {
            try { await ReportService.TickAsync(sf, clock, ct); } catch (Exception e) when (!ct.IsCancellationRequested) { log.LogWarning(e, "scheduler"); }
            await Task.Delay(every, ct).ContinueWith(_ => { });
        }
    }
}
