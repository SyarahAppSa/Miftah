using ClosedXML.Excel;

namespace MiftahBiz.Tests;

/// <summary>
/// اختبار القبول 2 — دقة الأرقام مقابل البوابة.
/// المرجع مستقل عن مسار مفتاح: صفحة البوابة تحسب الكشف بـ SQL مباشر، والتقرير يُقارن بمجاميع SQL على جدول الحركات.
/// </summary>
public class A2_AccuracyTests(Platform P) : IClassFixture<Platform>
{
    static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3));

    public static TheoryData<string, string?, string, string> Cases()
    {
        var t = Today; var m0 = new DateOnly(t.Year, t.Month, 1); var lm = m0.AddMonths(-1);
        string d(DateOnly x) => x.ToString("yyyy-MM-dd");
        return new()
        {
            { "U-1001", null, d(lm), d(m0.AddDays(-1)) },          // كل الشركة — الشهر الماضي
            { "U-1001", "B-11", d(lm), d(m0.AddDays(-1)) },        // فرع الرياض
            { "U-1001", "main", d(lm), d(m0.AddDays(-1)) },        // المحفظة الرئيسية
            { "U-1001", null, "2026-07-01", d(t.AddDays(-1)) },    // من بداية البيانات حتى أمس
            { "U-1001", "B-13", d(m0), d(t) },                     // هذا الشهر حتى اليوم
            { "U-1002", null, "2026-09-15", "2026-10-14" },         // فترة عابرة للأشهر — المالية
            { "U-1003", null, d(lm), d(m0.AddDays(-1)) },          // مدير فرع جدة (نطاقه تلقائيًا)
            { "U-2001", "B-22", "2026-08-01", "2026-11-30" },       // شركة ثانية
        };
    }

    [Theory, MemberData(nameof(Cases))]
    public async Task Statement_matches_the_portal_exactly(string user, string? branch, string from, string to)
    {
        var c = await P.Employee(user);
        var st = await (await c.Post("/api/statement", new { from, to, branch })).Json();
        var q = $"/portal/api/statement?from={from}&to={to}" + (branch is null ? "" : $"&branch={branch}");
        var portal = await (await (await P.Portal(user)).GetAsync(q)).Json();

        var t = st.GetProperty("totals");
        Assert.Equal(portal.D("openingBalance"), t.D("openingBalance"));
        Assert.Equal(portal.D("totalCredits"), t.D("totalCredits"));
        Assert.Equal(portal.D("totalDebits"), t.D("totalDebits"));
        Assert.Equal(portal.D("closingBalance"), t.D("closingBalance"));
        Assert.Equal(portal.GetProperty("count").GetInt32(), t.GetProperty("count").GetInt32());
        Assert.Equal(portal.D("liters"), t.D("liters"));
        Assert.True(st.GetProperty("reconciled").GetBoolean());
        Assert.Equal("completed", st.P("request.status").GetString());
        Assert.False(string.IsNullOrEmpty(st.P("request.syarahRef").GetString()));

        // نفس الحركات بنفس الترتيب (أول 100 سطر يعرضها مفتاح)
        var mine = st.GetProperty("lines").EnumerateArray().Select(l => (l.S("ref"), l.D("credit"), l.D("debit"))).ToList();
        var theirs = portal.GetProperty("lines").EnumerateArray().Take(mine.Count).Select(l => (l.S("ref"), l.D("credit"), l.D("debit"))).ToList();
        Assert.Equal(theirs, mine);

        // ملف Excel المنزّل يحمل نفس الأرقام
        if (user is "U-1001" or "U-1002")
        {
            var res = await c.GetAsync($"/api/statement.xlsx?from={from}&to={to}" + (branch is null ? "" : $"&branch={branch}"));
            Assert.Equal(200, res.Code());
            using var wb = new XLWorkbook(await res.Content.ReadAsStreamAsync());
            var ws = wb.Worksheet(1);
            Assert.Contains("SyarahApp", ws.Cell(1, 1).GetString()); // هوية سيارة آب في رأس الملف
            // البطاقات: الصف 6 (الافتتاحي، الدائن، المدين، الختامي، العدد)
            Assert.Equal(portal.D("openingBalance"), ws.Cell(6, 1).GetValue<decimal>());
            Assert.Equal(portal.D("totalCredits"), ws.Cell(6, 3).GetValue<decimal>());
            Assert.Equal(portal.D("totalDebits"), ws.Cell(6, 5).GetValue<decimal>());
            Assert.Equal(portal.D("closingBalance"), ws.Cell(6, 7).GetValue<decimal>());
            Assert.Equal(portal.GetProperty("count").GetInt32(), ws.Cell(6, 9).GetValue<int>());
            // جدول الحركات: من صف العناوين «المرجع» إلى صف «المجموع»
            var head = ws.Column(1).CellsUsed().First(x => x.GetString() == "المرجع").Address.RowNumber;
            var rows = 0; var credit = 0m; var debit = 0m;
            for (var r = head + 1; ws.Cell(r, 1).GetString() is { Length: > 0 } v && v != "المجموع"; r++)
            { rows++; credit += ws.Cell(r, 9).IsEmpty() ? 0 : ws.Cell(r, 9).GetValue<decimal>(); debit += ws.Cell(r, 10).IsEmpty() ? 0 : ws.Cell(r, 10).GetValue<decimal>(); }
            Assert.Equal(portal.GetProperty("count").GetInt32(), rows);
            Assert.Equal(portal.D("totalCredits"), credit);
            Assert.Equal(portal.D("totalDebits"), debit);
        }
    }

    [Fact]
    public async Task Saudi_dialect_requests_resolve_to_the_right_period_and_branch_without_a_model()
    {
        var c = await P.Employee("U-1001");
        var t = Today; var m0 = new DateOnly(t.Year, t.Month, 1);
        var cases = new (string text, string from, string to, string scope)[]
        {
            ("طلع لي كشف حساب فرع جدة من 1/11 الى 15/11", "2026-11-01", "2026-11-15", "B-12"),
            ("ابي كشف الشهر اللي فات", m0.AddMonths(-1).ToString("yyyy-MM-dd"), m0.AddDays(-1).ToString("yyyy-MM-dd"), "all"),
            ("كشف حساب الدمام من بداية الشهر لين امس", m0.ToString("yyyy-MM-dd"), t.AddDays(-1).ToString("yyyy-MM-dd"), "B-13"),
            ("عطني كشف المحفظة الرئيسية لشهر اكتوبر", "2026-10-01", "2026-10-31", "main"),
        };
        foreach (var (text, from, to, scope) in cases)
        {
            if (from.CompareTo(to) > 0) continue; // أول يوم في الشهر: «لين أمس» قبل بدايته
            var st = await c.Chat(text);
            Assert.Equal("statement", st.S("type"));
            Assert.Equal(from, st.P("period.from").GetString());
            Assert.Equal(to, st.P("period.to").GetString());
            Assert.Equal(scope, st.P("scope.id").GetString());
            Assert.Equal("rules", st.P("request.resolvedBy").GetString());
            var portal = await (await (await P.Portal("U-1001")).GetAsync($"/portal/api/statement?from={from}&to={to}" + (scope == "all" ? "" : "&branch=" + scope))).Json();
            Assert.Equal(portal.D("closingBalance"), st.P("totals").D("closingBalance"));
        }
    }

    [Theory]
    [InlineData("U-1001", null)]
    [InlineData("U-1001", "B-12")]
    [InlineData("U-1003", null)]
    public async Task Consumption_report_matches_independent_ledger_totals(string user, string? branch)
    {
        var c = await P.Employee(user);
        var from = "2026-10-01"; var to = "2026-11-30";
        var rep = await (await c.Post("/api/reports/now", new { from, to, branch })).Json();
        var scope = branch ?? (user == "U-1003" ? "B-12" : null);
        var f = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.FromHours(3)).ToUniversalTime(); var e = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.FromHours(3)).ToUniversalTime();
        var cond = "\"CompanyId\"='C-1001' AND \"Kind\"='fuel' AND \"At\" >= @p0 AND \"At\" < @p1" + (scope is null ? "" : $" AND \"BranchId\"='{scope}'");
        var amount = (decimal)(await P.SbxScalar($"SELECT COALESCE(SUM(\"Amount\"),0) FROM \"Txns\" WHERE {cond}", f, e))!;
        var liters = (decimal)(await P.SbxScalar($"SELECT COALESCE(SUM(\"Liters\"),0) FROM \"Txns\" WHERE {cond}", f, e))!;
        var fills = (long)(await P.SbxScalar($"SELECT COUNT(*) FROM \"Txns\" WHERE {cond}", f, e))!;
        var topBranch = (string?)await P.SbxScalar($"SELECT \"BranchId\" FROM \"Txns\" WHERE {cond} GROUP BY \"BranchId\" ORDER BY SUM(\"Amount\") DESC LIMIT 1", f, e);

        var t = rep.GetProperty("totals");
        Assert.Equal(amount, t.D("totalAmount"));
        Assert.Equal(liters, t.D("totalLiters"));
        Assert.Equal(fills, t.GetProperty("fillCount").GetInt64());
        Assert.Equal(topBranch, t.P("topBranch.branchId").GetString());
        Assert.False(string.IsNullOrEmpty(t.P("topVehicle.plate").GetString()));
    }
}
