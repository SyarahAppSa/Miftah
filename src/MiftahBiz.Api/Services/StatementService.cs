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
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("كشف الحساب");
        ws.RightToLeft = true;
        ws.Cell(1, 1).Value = u.S.CompanyName; ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(2, 1).Value = $"كشف حساب {u.ScopeLabel(b)} من {Riyadh.D(f)} إلى {Riyadh.D(t)} — مرجع سيارة آب {s.StatementRef}";
        ws.Cell(3, 1).Value = "الرصيد الافتتاحي"; ws.Cell(3, 2).Value = s.OpeningBalance;
        ws.Cell(4, 1).Value = "إجمالي الدائن"; ws.Cell(4, 2).Value = s.TotalCredits;
        ws.Cell(5, 1).Value = "إجمالي المدين"; ws.Cell(5, 2).Value = s.TotalDebits;
        ws.Cell(6, 1).Value = "الرصيد الختامي"; ws.Cell(6, 2).Value = s.ClosingBalance;
        string[] head = ["المرجع", "التاريخ", "البيان", "المركبة", "المحطة", "اللترات", "دائن", "مدين", "الرصيد"];
        for (var i = 0; i < head.Length; i++) { ws.Cell(8, i + 1).Value = head[i]; ws.Cell(8, i + 1).Style.Font.Bold = true; }
        var row = 9;
        foreach (var l in s.Lines)
        {
            ws.Cell(row, 1).Value = l.Ref; ws.Cell(row, 2).Value = Riyadh.Fmt(l.At); ws.Cell(row, 3).Value = l.Description; ws.Cell(row, 4).Value = l.Vehicle ?? "";
            ws.Cell(row, 5).Value = l.Station ?? ""; ws.Cell(row, 6).Value = l.Liters; ws.Cell(row, 7).Value = l.Credit; ws.Cell(row, 8).Value = l.Debit; ws.Cell(row, 9).Value = l.Balance;
            row++;
        }
        ws.Range(3, 2, 6, 2).Style.NumberFormat.Format = "#,##0.00";
        ws.Range(9, 6, Math.Max(9, row - 1), 9).Style.NumberFormat.Format = "#,##0.00";
        ws.Columns().AdjustToContents();
        using var ms = new MemoryStream(); wb.SaveAs(ms);
        return (ms.ToArray(), $"statement-{Riyadh.D(f)}-{Riyadh.D(t)}.xlsx");
    }
}
