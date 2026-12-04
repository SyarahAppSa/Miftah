using ClosedXML.Excel;
using MiftahBiz.Api.Auth;
using MiftahBiz.Api.Data;
using MiftahBiz.Api.Infra;
using MiftahBiz.Api.Syarah;

namespace MiftahBiz.Api.Services;

/// <summary>
/// كشف الحساب: يُجلب من سيارة آب بهوية الموظف ونطاقه، ثم يُطابق داخليًا (الافتتاحي + الدائن − المدين = الختامي، ومجموع الأسطر = الإجماليات)
/// قبل العرض. الأرقام لا تُحسب في مفتاح؛ مفتاح يعرض ما ترجعه سيارة آب ويتأكد من اتساقه.
/// </summary>
public class StatementService(MiftahDb db, ISyarahClient syarah, Requests requests, Controls controls)
{
    public static (DateOnly From, DateOnly To) Validate(DateOnly? from, DateOnly? to, DateOnly today)
    {
        var f = from ?? new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
        var t = to ?? new DateOnly(today.Year, today.Month, 1).AddDays(-1);
        if (t > today) t = today;
        if (f > t) throw new AppError(422, "invalid_period", "بداية الفترة بعد نهايتها. راجع التواريخ.");
        if (t.DayNumber - f.DayNumber > 366) throw new AppError(422, "invalid_period", "أقصى فترة للكشف سنة واحدة.");
        if (f < today.AddYears(-3)) throw new AppError(422, "invalid_period", "الكشف متاح لآخر ثلاث سنوات.");
        return (f, t);
    }

    public async Task<object> RunAsync(UserCtx u, Request r, DateOnly? from, DateOnly? to, string? branch, string? label, CancellationToken ct)
    {
        var started = r.CreatedAt;
        u.RequireService("statement");
        if (!await controls.FeatureAsync("statement", ct)) throw new AppError(503, "feature_off", "خدمة كشف الحساب متوقفة مؤقتًا. جرّب بعد قليل.");
        u.Require(Perm.StatementView);
        var b = u.BranchFor(branch);
        var (f, t) = Validate(from, to, Riyadh.Today());
        r.ParamsJson = Json.S(new { from = f, to = t, branch = b, label });
        Statement s;
        try { s = await syarah.StatementAsync(u.UserId, u.CompanyId, f, t, b, ct); }
        catch (SyarahUnavailableException e) { requests.Fail(r, "fetch_statement", e.Message); await db.SaveChangesAsync(ct); throw new AppError(503, "syarah_unavailable", e.Message + ". طلبك محفوظ برقم " + r.Ref + "، أعد المحاولة بعد قليل."); }
        catch (SyarahRuleException e) { requests.Fail(r, "fetch_statement", e.Message); await db.SaveChangesAsync(ct); throw new AppError(e.Status == 403 ? 403 : 422, e.Code, e.Message); }
        var checks = Reconcile(s);
        r.Reconciled = checks.All(c => c.Ok);
        requests.MarkUseful(r, started);
        var summary = new { s.StatementRef, s.OpeningBalance, s.TotalCredits, s.TotalDebits, s.ClosingBalance, s.Count, s.Liters };
        requests.Complete(r, s.StatementRef, summary);
        await db.SaveChangesAsync(ct);
        return new
        {
            type = "statement", request = Requests.View(r),
            period = new { from = f, to = t, label = label ?? $"من {Riyadh.D(f)} إلى {Riyadh.D(t)}" },
            scope = new { id = b ?? "all", label = u.ScopeLabel(b) },
            totals = summary, currency = "SAR",
            lines = s.Lines.Take(100), lineCount = s.Lines.Count,
            reconciled = r.Reconciled, checks, canDownload = u.Can(Perm.StatementDownload), generatedAt = s.GeneratedAt,
            branches = u.Scope is null ? u.Branches.Prepend(new Branch("all", "كل الشركة", "")).Append(new Branch("main", "المحفظة الرئيسية", "")) : u.Branches
        };
    }

    public record Check(string Name, bool Ok, string Detail);
    public static List<Check> Reconcile(Statement s)
    {
        var cr = s.Lines.Sum(l => l.Credit); var dr = s.Lines.Sum(l => l.Debit);
        var last = s.Lines.Count == 0 ? s.OpeningBalance : s.Lines[^1].Balance;
        return
        [
            new("الافتتاحي + الدائن − المدين = الختامي", s.OpeningBalance + s.TotalCredits - s.TotalDebits == s.ClosingBalance, $"{Money.Sar(s.OpeningBalance)} + {Money.Sar(s.TotalCredits)} − {Money.Sar(s.TotalDebits)} = {Money.Sar(s.ClosingBalance)}"),
            new("مجموع الدائن في الأسطر = إجمالي الدائن", cr == s.TotalCredits, Money.Sar(cr)),
            new("مجموع المدين في الأسطر = إجمالي المدين", dr == s.TotalDebits, Money.Sar(dr)),
            new("عدد الأسطر = عدد الحركات", s.Lines.Count == s.Count, s.Count.ToString()),
            new("رصيد آخر سطر = الرصيد الختامي", last == s.ClosingBalance, Money.Sar(last)),
        ];
    }

    public async Task<(byte[] Bytes, string Name)> ExcelAsync(UserCtx u, DateOnly from, DateOnly to, string? branch, CancellationToken ct)
    {
        u.RequireService("statement");
        u.Require(Perm.StatementView);
        u.Require(Perm.StatementDownload);
        var b = u.BranchFor(branch);
        var (f, t) = Validate(from, to, Riyadh.Today());
        var s = await syarah.StatementAsync(u.UserId, u.CompanyId, f, t, b, ct);
        var checks = Reconcile(s);
        var bn = u.Branches.ToDictionary(x => x.Id, x => x.Name);
        string Kind(string k) => k switch { "topup" => "شحن رصيد", "fuel" => "تعبئة وقود", "refund" => "مرتجع", "transfer_in" => "توزيع وارد", "transfer_out" => "توزيع صادر", _ => k };
        // ترتيب المركبات بالاستهلاك (لترات) من حركات التعبئة نفسها
        var veh = s.Lines.Where(l => l.Kind == "fuel" && l.Vehicle is not null).GroupBy(l => l.Vehicle!)
            .Select(g => new { Plate = g.Key, Branch = g.First().BranchId is { } b0 ? bn.GetValueOrDefault(b0, b0) : "", Count = g.Count(), Liters = g.Sum(x => x.Liters), Amount = g.Sum(x => x.Debit), Last = g.Max(x => x.At) })
            .OrderByDescending(x => x.Liters).ThenBy(x => x.Plate).ToList();
        var hotN = ExcelKit.HotCount(veh.Count);
        var hot = veh.Take(hotN).Select(x => x.Plate).ToHashSet();
        var title = $"كشف حساب — {u.ScopeLabel(b)}";
        var meta = $"{u.S.CompanyName}  ·  الفترة {Riyadh.D(f)} إلى {Riyadh.D(t)}  ·  مرجع سيارة آب {s.StatementRef}  ·  أُنشئ {Riyadh.Fmt(s.GeneratedAt)}";

        using var wb = new XLWorkbook();
        var ws = ExcelKit.Sheet(wb, "كشف الحساب");
        ExcelKit.Col[] cols = [new("المرجع", 13), new("التاريخ والوقت", 17, ExcelKit.When), new("النوع", 12), new("البيان", 30), new("الفرع", 13), new("المركبة", 13),
            new("المحطة", 28), new("اللترات", 10, ExcelKit.Money, true), new("دائن", 13, ExcelKit.Money, true), new("مدين", 13, ExcelKit.Money, true), new("الرصيد", 14, ExcelKit.Money)];
        var row = ExcelKit.Header(ws, cols.Length, title, meta);
        row = ExcelKit.Cards(ws, row, cols.Length, ("الرصيد الافتتاحي", s.OpeningBalance, ExcelKit.Money), ("إجمالي الدائن", s.TotalCredits, ExcelKit.Money),
            ("إجمالي المدين", s.TotalDebits, ExcelKit.Money), ("الرصيد الختامي", s.ClosingBalance, ExcelKit.Money), ("عدد الحركات", s.Count, ExcelKit.Int));
        if (hotN > 0) row = ExcelKit.Note(ws, row, cols.Length, $"باللون الأصفر: تعبئات أعلى {hotN} مركبات استهلاكًا في الفترة ({string.Join("، ", hot)}). الترتيب الكامل في ورقة «استهلاك المركبات».", ExcelKit.HotSoft) + 1;
        var lines = s.Lines;
        ExcelKit.Table(ws, row, cols, lines.Select(l => new object?[] { l.Ref, l.At, Kind(l.Kind), l.Description, l.BranchId is null ? "المحفظة الرئيسية" : bn.GetValueOrDefault(l.BranchId, l.BranchId), l.Vehicle,
            l.Station, l.Kind == "fuel" ? l.Liters : null, l.Credit == 0 ? null : l.Credit, l.Debit == 0 ? null : l.Debit, l.Balance }).ToList(),
            hot: i => lines[i].Kind == "fuel" && lines[i].Vehicle is not null && hot.Contains(lines[i].Vehicle!));
        var foot = ws.LastRowUsed()!.RowNumber() + 2;
        ExcelKit.Note(ws, foot, cols.Length, (checks.All(c => c.Ok) ? "✓ الأرقام متسقة (الافتتاحي + الدائن − المدين = الختامي، ومجموع الأسطر = الإجماليات). " : "✗ عدم اتساق في الأرقام — راجع الدعم. ")
            + "المصدر: نظام سيارة آب، عبر مفتاح.");

        var wv = ExcelKit.Sheet(wb, "استهلاك المركبات");
        ExcelKit.Col[] vc = [new("الترتيب", 8, ExcelKit.Int), new("المركبة", 14), new("الفرع", 14), new("عدد التعبئات", 11, ExcelKit.Int, true), new("اللترات", 12, ExcelKit.Money, true),
            new("المبلغ (ريال)", 14, ExcelKit.Money, true), new("متوسط التعبئة (لتر)", 14, ExcelKit.Money), new("نسبة من اللترات", 12, ExcelKit.Pct), new("آخر تعبئة", 17, ExcelKit.When)];
        var vr = ExcelKit.Header(wv, vc.Length, $"استهلاك المركبات — {u.ScopeLabel(b)}", meta);
        var totalL = veh.Sum(x => x.Liters);
        if (hotN > 0) vr = ExcelKit.Note(wv, vr, vc.Length, $"باللون الأصفر: أعلى {hotN} مركبات استهلاكًا (باللترات).", ExcelKit.HotSoft) + 1;
        ExcelKit.Table(wv, vr, vc, veh.Select((x, i) => new object?[] { i + 1, x.Plate, x.Branch, x.Count, x.Liters, x.Amount, x.Count == 0 ? 0 : Math.Round(x.Liters / x.Count, 2), totalL == 0 ? 0 : x.Liters / totalL, x.Last }).ToList(),
            hot: i => i < hotN);
        ws.SetTabActive();
        return (ExcelKit.Save(wb), $"statement-{Riyadh.D(f)}-{Riyadh.D(t)}.xlsx");
    }
}
