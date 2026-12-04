using ClosedXML.Excel;
using MiftahBiz.Api.Assist;

namespace MiftahBiz.Tests;

/// <summary>
/// خدمات مفتاح الخمس: كشف الحساب، تقرير الاستهلاك (ومنه تقرير مركبة برقم اللوحة)، إضافة المركبات، إضافة سائق، تعديل الرصيد.
/// وملفات Excel مرتبة بهوية سيارة آب والأعلى استهلاكًا بالأصفر.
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
    public void Plates_and_the_five_services_are_understood_from_free_text()
    {
        var a = Parse("كم استهلاك السيارة ن ه و 2268 الشهر الماضي");
        Assert.Equal("report", a.Service);
        Assert.Equal("ن ه و 2268", a.Plate);
        Assert.Equal("2268", Parse("ابي تقرير عن سيارة رقم 2268").Plate);
        Assert.True(Parse("ابي تقرير عن سيارة").AskVehicle);

        Assert.Equal("driver", Parse("ابي اضيف سواق جديد").Service);
        Assert.Equal("transfer", Parse("عدل الرصيد").Service);
        Assert.Equal("transfer", Parse("حول رصيد من الرئيسية لفرع جدة").Service);
        Assert.Equal("vehicles", Parse("ابي اضيف سياره").Service);
        Assert.Null(Parse("ابغى احظر محطة").Service); // خارج خدمات مفتاح الخمس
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
    public async Task Miftah_offers_exactly_five_services_and_points_everything_else_to_the_portal()
    {
        var c = await P.Employee("U-1001");
        var me = await (await c.GetAsync("/api/me")).Json();
        Assert.Equal(["statement", "report", "vehicles", "driver", "transfer"], me.GetProperty("menu").EnumerateArray().Select(x => x.S("key")).ToArray());
        Assert.All(me.GetProperty("menu").EnumerateArray(), x => Assert.True(x.GetProperty("ok").GetBoolean()));

        // تعديل الرصيد مفعّل بلا تدخل من الأدمن
        Assert.Equal("transfer_form", (await c.Chat("ابي اعدل الرصيد")).S("type"));
        Assert.Equal("transfer_form", (await c.Chat(action: "transfer")).S("type"));
        Assert.Equal("driver_form", (await c.Chat("ابي اضيف سائق")).S("type"));

        // ما هو خارج الخدمات الخمس لا يُنفّذ — يوضح الخدمات المتاحة
        foreach (var t in new[] { "ابغى احظر محطة", "فواتير الزكاة" })
        {
            var r = await c.Chat(t);
            Assert.Equal("text", r.S("type"));
            Assert.Contains("البوابة", r.S("message"));
        }
        Assert.Equal(404, (await c.Post("/api/portal/drivers", new { })).Code());

        // الموظف بلا صلاحية «إدارة السائقين» يرى الزر غير متاح، ولا يفتح النموذج
        var fin = await P.Employee("U-1002");
        var fm = await (await fin.GetAsync("/api/me")).Json();
        Assert.False(fm.GetProperty("menu").EnumerateArray().First(x => x.S("key") == "driver").GetProperty("ok").GetBoolean());
        Assert.Equal(403, (await fin.Post("/api/chat", new { action = "driver" })).Code());
    }

    [Fact]
    public async Task Adding_a_driver_needs_preview_then_confirm_and_never_runs_twice()
    {
        var c = await P.Employee("U-1001");
        var form = await c.Chat(action: "driver");
        Assert.Equal("driver_form", form.S("type"));
        var rid = form.P("request.id").GetString();

        // تحقق الحقول قبل المعاينة
        Assert.Equal(422, (await c.Post("/api/drivers/preview", new { requestId = rid, name = "سائق تجربة", phone = "123", branchId = "B-12" })).Code());
        Assert.Equal(422, (await c.Post("/api/drivers/preview", new { requestId = rid, name = "سائق تجربة", phone = "0551234567", branchId = "B-12", plate = "0001" })).Code());

        // مركبة في الفرع بلا سائق نشط
        var car = await P.SbxRow("""
            select v."PlateDisplay", v."Id" from "Vehicles" v where v."BranchId"='B-12' and v."CompanyId"='C-1001'
              and not exists (select 1 from "Drivers" d where d."VehicleId"=v."Id" and d."Status"='active') order by v."Id" limit 1
            """);
        Assert.NotNull(car);
        var phone = "05" + Random.Shared.Next(10000000, 99999999);
        var pv = await (await c.Post("/api/drivers/preview", new { requestId = rid, name = "سائق تجربة", phone, branchId = "B-12", plate = car[0] })).Json();
        Assert.Equal("driver_preview", pv.S("type"));
        Assert.Equal(rid, pv.P("request.id").GetString());
        Assert.Contains(pv.GetProperty("lines").EnumerateArray(), l => l[1].GetString() == car[0]);
        Assert.Equal(0L, Convert.ToInt64(await P.SbxScalar("""select count(*) from "Drivers" where "Phone" = @p0""", "+966" + phone[1..])));

        var done = await (await c.Post($"/api/requests/{rid}/confirm")).Json();
        Assert.Equal("driver_done", done.S("type"));
        Assert.StartsWith("D-", done.S("refNo"));
        Assert.Equal(409, (await c.Post($"/api/requests/{rid}/confirm")).Code());
        var row = await P.SbxRow($"""select "BranchId", "VehicleId", "Source" from "Drivers" where "Phone" = '+966{phone[1..]}'""");
        Assert.Equal(["B-12", car[1], "miftah"], row);

        // انقطاع بعد التنفيذ في سيارة آب: الإعادة تسأل عن النتيجة ولا تضيف مرتين
        var phone2 = "05" + Random.Shared.Next(10000000, 99999999);
        var f2 = await c.Chat(action: "driver");
        var p2 = await (await c.Post("/api/drivers/preview", new { requestId = f2.P("request.id").GetString(), name = "سائق ثان", phone = phone2, branchId = "B-11" })).Json();
        await P.Fault("POST /v1/companies/C-1001/drivers", "after_commit", 1);
        var lost = await (await c.Post($"/api/requests/{p2.P("request.id").GetString()}/confirm")).Json();
        Assert.True(lost.GetProperty("retry").GetBoolean());
        var again = await (await c.Post($"/api/requests/{p2.P("request.id").GetString()}/confirm")).Json();
        Assert.StartsWith("D-", again.S("refNo"));
        Assert.Equal(1L, Convert.ToInt64(await P.SbxScalar("""select count(*) from "Drivers" where "Phone" = @p0""", "+966" + phone2[1..])));

        // مدير فرع جدة لا يضيف سائقًا لفرع آخر، والاطلاع فقط لا يضيف
        var m = await P.Employee("U-1003");
        Assert.Equal(403, (await m.Post("/api/drivers/preview", new { name = "سائق آخر", phone = "0551234567", branchId = "B-11" })).Code());
        var ro = await P.Employee("U-1004");
        Assert.Equal(403, (await ro.Post("/api/drivers/preview", new { name = "سائق آخر", phone = "0551234567", branchId = "B-11" })).Code());
    }
}
