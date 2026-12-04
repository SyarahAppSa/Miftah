using ClosedXML.Excel;
using MiftahBiz.Api.Assist;

namespace MiftahBiz.Tests;

/// <summary>
/// الملاحظات الأربع: تقرير مركبة برقم اللوحة، Excel مرتب بهوية سيارة آب وأعلى المركبات استهلاكًا بالأصفر،
/// وقائمة خدمات بوابة الشركات (عرض + تنزيل + إجراءات بمعاينة ثم اعتماد) بصلاحيات الموظف ونطاقه.
/// </summary>
public class A5_ServicesTests(Platform P) : IClassFixture<Platform>
{
    static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3));
    static (string from, string to) LastMonth { get { var m = new DateOnly(Today.Year, Today.Month, 1).AddMonths(-1); return (m.ToString("yyyy-MM-dd"), m.AddMonths(1).AddDays(-1).ToString("yyyy-MM-dd")); } }

    // مركبة نشطة لها تعبئات الشهر الماضي ورقمها لا يتكرر
    async Task<(string display, string digits, string branch)> Car(string? branch = null, bool notBranch = false)
    {
        var (from, to) = LastMonth;
        var where = branch is null ? "" : notBranch ? $" and v.\"BranchId\" <> '{branch}'" : $" and v.\"BranchId\" = '{branch}'";
        var r = await P.SbxRow($"""
            select v."PlateDisplay", v."PlateNumber", v."BranchId" from "Vehicles" v
            where v."CompanyId"='C-1001'{where}
              and (select count(*) from "Vehicles" w where w."PlateNumber"=v."PlateNumber" and w."CompanyId"='C-1001') = 1
              and exists (select 1 from "Txns" l where l."VehicleId"=v."Id" and l."Kind"='fuel' and l."At" >= '{from}' and l."At" < '{to}')
            order by v."Id" limit 1
            """);
        Assert.NotNull(r);
        return (r[0]!, r[1]!, r[2]!);
    }

    static Intent Parse(string t) => IntentParser.Parse(t, [new MiftahBiz.Api.Syarah.Branch("B-11", "فرع الرياض", "الرياض"), new MiftahBiz.Api.Syarah.Branch("B-12", "فرع جدة", "جدة")], Today);

    [Fact]
    public void Plates_and_portal_services_are_understood_from_free_text()
    {
        var a = Parse("كم استهلاك السيارة ن ه و 2268 الشهر الماضي");
        Assert.Equal("report", a.Service);
        Assert.Equal("ن ه و 2268", a.Plate);
        Assert.Equal("2268", Parse("ابي تقرير عن سيارة رقم 2268").Plate);
        Assert.True(Parse("ابي تقرير عن سيارة").AskVehicle);

        Assert.Equal("drivers", Parse("ابي اشوف السائقين").PortalKey);
        Assert.Equal("stations_ban", Parse("ابغى احظر محطة").PortalKey);
        Assert.Equal("odometer", Parse("تقرير الكيلومتر الشهر الماضي").PortalKey);
        Assert.Equal("tax", Parse("فواتير الزكاة").PortalKey);
        Assert.Null(Parse("ابي اضيف سياره").PortalKey); // الإضافة تبقى في خدمة المركبات
    }

    [Fact]
    public async Task Vehicle_report_by_plate_respects_scope_and_explains_unknown_or_ambiguous_plates()
    {
        var c = await P.Employee("U-1001");
        var (from, to) = LastMonth;
        var car = await Car();

        // بالكتابة الحرة
        var r = await c.Chat($"ابي تقرير عن السيارة {car.display} الشهر الماضي");
        Assert.Equal("report", r.S("type"));
        Assert.Equal("vehicle", r.P("scope.id").GetString());
        Assert.Equal(car.display, r.P("vehicle.plateDisplay").GetString());
        Assert.True(r.GetProperty("fills").GetArrayLength() > 0);

        // بالأرقام فقط وبزر «مركبة محددة» — نفس الأرقام من سيارة آب
        var b = await (await c.Post("/api/reports/now", new { from, to, branch = "vehicle", plate = car.digits })).Json();
        Assert.Equal(car.display, b.P("vehicle.plateDisplay").GetString());
        Assert.Equal(r.P("totals").ToString(), b.P("totals").ToString());
        var x = await c.GetAsync($"/api/report.xlsx?from={from}&to={to}&plate={Uri.EscapeDataString(car.digits)}");
        Assert.Equal(200, x.Code());

        // رقم غير موجود
        var none = await c.Chat("ابي تقرير عن السيارة 0001 الشهر الماضي");
        Assert.Equal("text", none.S("type"));
        Assert.Contains("ما لقيت", none.S("message"));

        // مدير فرع جدة لا يرى مركبة خارج فرعه
        var outside = await Car("B-12", notBranch: true);
        var m = await P.Employee("U-1003");
        var o = await m.Chat($"ابي تقرير عن السيارة {outside.display} الشهر الماضي");
        Assert.Equal("text", o.S("type"));
        var mine = await Car("B-12");
        Assert.Equal("vehicle", (await m.Chat($"ابي تقرير عن السيارة {mine.display} الشهر الماضي")).P("scope.id").GetString());

        // رقمان متطابقان بحروف مختلفة → يسأل أي واحدة
        var cols = (string)(await P.SbxScalar("""select string_agg(quote_ident(column_name), ',' order by ordinal_position) from information_schema.columns where table_name='Vehicles' and table_schema=current_schema()"""))!;
        var sel = string.Join(",", cols.Split(',').Select(k => k switch
        {
            "\"Id\"" => "'V-DUP-1'", "\"Plate\"" => "\"Plate\" || 'X'", "\"Code\"" => "\"Code\" || 'X'",
            "\"PlateDisplay\"" => "'ق ق ق ' || \"PlateNumber\"", "\"PlateLetters\"" => "'ققق'", _ => k
        }));
        await P.SbxExec($"""insert into "Vehicles" ({cols}) select {sel} from "Vehicles" where "PlateDisplay" = '{car.display}'""");
        var amb = await c.Chat($"ابي تقرير عن السيارة {car.digits} الشهر الماضي");
        Assert.Equal("text", amb.S("type"));
        Assert.Contains(amb.GetProperty("chips").EnumerateArray(), x => x.ToString().Contains(car.display));
        await P.SbxExec("""delete from "Vehicles" where "Id" like 'V-DUP-%'""");
    }

    [Fact]
    public async Task Report_excel_carries_the_brand_and_marks_top_consumers_in_yellow()
    {
        var c = await P.Employee("U-1001");
        var (from, to) = LastMonth;
        var res = await c.GetAsync($"/api/report.xlsx?from={from}&to={to}");
        Assert.Equal(200, res.Code());
        using var wb = new XLWorkbook(await res.Content.ReadAsStreamAsync());
        Assert.All(wb.Worksheets, ws => Assert.Contains("SyarahApp", ws.Cell(1, 1).GetString()));
        var yellow = wb.Worksheets.SelectMany(ws => ws.RowsUsed()).Count(r => r.Cell(1).Style.Fill.BackgroundColor == XLColor.FromHtml("#FFE45C") || r.Cell(2).Style.Fill.BackgroundColor == XLColor.FromHtml("#FFE45C"));
        Assert.InRange(yellow, 1, 10);

        var st = await c.GetAsync($"/api/statement.xlsx?from={from}&to={to}");
        using var sw = new XLWorkbook(await st.Content.ReadAsStreamAsync());
        Assert.Equal(["كشف الحساب", "استهلاك المركبات"], sw.Worksheets.Select(w => w.Name).ToArray());
        Assert.True(sw.Worksheet(1).RightToLeft);
    }

    [Fact]
    public async Task Every_menu_service_opens_with_data_and_respects_permissions()
    {
        var c = await P.Employee("U-1001");
        var me = await (await c.GetAsync("/api/me")).Json();
        var keys = me.P("menu.groups").EnumerateArray()
            .SelectMany(g => g.TryGetProperty("items", out var it) ? it.EnumerateArray() : Enumerable.Empty<System.Text.Json.JsonElement>())
            .Select(i => i.S("key")).Where(k => MiftahBiz.Api.Services.PortalCatalog.Find(k) is not null).ToList();
        Assert.True(keys.Count >= 17, string.Join(",", keys));
        foreach (var k in keys)
        {
            var (from, to) = LastMonth;
            var v = await (await c.Post($"/api/portal/{k}", new { from, to })).Json();
            Assert.Equal("portal_table", v.S("type"));
            if (k != "support") Assert.True(v.GetProperty("rows").GetArrayLength() > 0, $"{k} is empty"); // التذاكر تبدأ فارغة
            var x = await c.GetAsync($"/api/portal/{k}.xlsx?from={from}&to={to}");
            Assert.Equal(200, x.Code());
            using var wb = new XLWorkbook(await x.Content.ReadAsStreamAsync());
            Assert.Contains("SyarahApp", wb.Worksheet(1).Cell(1, 1).GetString());
        }
        // بالكتابة الحرة
        var chat = await c.Chat("تقرير الكيلومتر الشهر الماضي");
        Assert.Equal("portal_table", chat.S("type"));
        Assert.True(chat.GetProperty("hotCount").GetInt32() > 0);

        // اطلاع فقط: لا يرى السائقين ولا الفواتير
        var ro = await P.Employee("U-1004");
        Assert.Equal(403, (await ro.Post("/api/portal/drivers", new { })).Code());
        Assert.Equal(403, (await ro.Post("/api/portal/tax", new { })).Code());

        // مدير فرع جدة: السائقين في فرعه فقط، والزكاة على مستوى الشركة ممنوعة
        var m = await P.Employee("U-1003");
        var d = await (await m.Post("/api/portal/drivers", new { })).Json();
        Assert.All(d.GetProperty("rows").EnumerateArray(), r => Assert.Contains(r.GetProperty("cells").EnumerateArray(), x => x.ToString().Contains("جدة")));
        Assert.Equal(403, (await m.Post("/api/portal/tax", new { })).Code());
        Assert.Equal(403, (await m.Post("/api/portal/drivers", new { branch = "B-11" })).Code());
    }

    [Fact]
    public async Task Portal_actions_need_preview_then_confirm_and_never_run_twice()
    {
        var c = await P.Employee("U-1001");
        // حظر محطة
        var sid = Convert.ToInt32(await P.SbxScalar("""select min("Id") from "Stations" s where not exists (select 1 from "Bans" b where b."StationId"=s."Id" and b."CompanyId"='C-1001')"""));
        var pv = await (await c.Post("/api/portal-actions/preview", new { service = "stations_ban", action = "ban", input = new Dictionary<string, string> { ["stationId"] = sid.ToString(), ["reason"] = "اختبار" } })).Json();
        Assert.Equal("portal_preview", pv.S("type"));
        Assert.Equal(0L, Convert.ToInt64(await P.SbxScalar($"""select count(*) from "Bans" where "StationId"={sid} and "CompanyId"='C-1001'""")));
        var id = pv.P("request.id").GetString();
        var done = await (await c.Post($"/api/requests/{id}/confirm")).Json();
        Assert.Equal("portal_done", done.S("type"));
        Assert.Equal(409, (await c.Post($"/api/requests/{id}/confirm")).Code());
        Assert.Equal(1L, Convert.ToInt64(await P.SbxScalar($"""select count(*) from "Bans" where "StationId"={sid} and "CompanyId"='C-1001'""")));
        Assert.Equal(409, (await c.Post("/api/portal-actions/preview", new { service = "stations_ban", action = "ban", input = new Dictionary<string, string> { ["stationId"] = sid.ToString() } })).Code());
        // إلغاء الحظر
        var un = await (await c.Post("/api/portal-actions/preview", new { service = "stations_ban", action = "unban", input = new Dictionary<string, string> { ["stationId"] = sid.ToString() } })).Json();
        await (await c.Post($"/api/requests/{un.P("request.id").GetString()}/confirm")).Json();
        Assert.Equal(0L, Convert.ToInt64(await P.SbxScalar($"""select count(*) from "Bans" where "StationId"={sid} and "CompanyId"='C-1001'""")));

        // إضافة سائق: يتحقق من الجوال، وبعد الاعتماد يظهر في سيارة آب
        Assert.Equal(422, (await c.Post("/api/portal-actions/preview", new { service = "drivers", action = "add_driver", input = new Dictionary<string, string> { ["name"] = "سائق تجربة", ["phone"] = "123", ["branchId"] = "B-12" } })).Code());
        var phone = "05" + Random.Shared.Next(10000000, 99999999);
        var dp = await (await c.Post("/api/portal-actions/preview", new { service = "drivers", action = "add_driver", input = new Dictionary<string, string> { ["name"] = "سائق تجربة", ["phone"] = phone, ["branchId"] = "B-12" } })).Json();
        var dd = await (await c.Post($"/api/requests/{dp.P("request.id").GetString()}/confirm")).Json();
        Assert.StartsWith("D-", dd.S("refNo"));
        Assert.Equal(1L, Convert.ToInt64(await P.SbxScalar("""select count(*) from "Drivers" where "Phone" = @p0""", "+966" + phone[1..])));

        // مدير الفرع لا يضيف سائقًا لفرع غيره، واطلاع فقط لا يحظر
        var m = await P.Employee("U-1003");
        Assert.Equal(403, (await m.Post("/api/portal-actions/preview", new { service = "drivers", action = "add_driver", input = new Dictionary<string, string> { ["name"] = "سائق آخر", ["phone"] = "0551234567", ["branchId"] = "B-11" } })).Code());
        var ro = await P.Employee("U-1004");
        Assert.Equal(403, (await ro.Post("/api/portal-actions/preview", new { service = "stations_ban", action = "ban", input = new Dictionary<string, string> { ["stationId"] = sid.ToString() } })).Code());

        // تذكرة دعم
        var tp = await (await c.Post("/api/portal-actions/preview", new { service = "support", action = "ticket", input = new Dictionary<string, string> { ["subject"] = "مشكلة تعبئة", ["body"] = "المحطة رفضت البطاقة اليوم" } })).Json();
        var td = await (await c.Post($"/api/requests/{tp.P("request.id").GetString()}/confirm")).Json();
        Assert.False(string.IsNullOrEmpty(td.S("refNo")));
    }
}
