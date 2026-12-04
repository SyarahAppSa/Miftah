using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MiftahBiz.Api.Services;

namespace MiftahBiz.Tests;

/// <summary>
/// اختبار القبول 3 — إنجاز الإجراءات فعلًا:
/// مركبات Excel تظهر في سيارة آب (الواجهة البرمجية + صفحة البوابة)، التقرير يصل للمستلم التجريبي، والنتائج تظهر في الأدمن.
/// </summary>
public class A3_CompletionTests(Platform P) : IClassFixture<Platform>
{
    [Fact]
    public async Task Template_download_is_the_SyarahApp_vehicle_template_with_a_200_limit()
    {
        var c = await P.Employee("U-1001");
        var res = await c.GetAsync("/api/imports/template.xlsx");
        Assert.Equal(200, res.Code());
        var bytes = await res.Content.ReadAsByteArrayAsync();
        Assert.Equal(VehicleTemplate.TemplateBytes(), bytes);
        using var wb = new ClosedXML.Excel.XLWorkbook(new MemoryStream(bytes));
        Assert.Equal(VehicleTemplate.Columns.Select(x => x.Header), wb.Worksheet("Vehicles").Row(1).Cells(1, VehicleTemplate.Columns.Length).Select(x => x.GetString()));
        Assert.Equal("SAMPLE", wb.Worksheet("Vehicles").Cell(2, 1).GetString());
        Assert.Contains(wb.Worksheet("الدليل").CellsUsed(), x => x.GetString().Contains("الحد الأقصى 200 صف"));
        Assert.DoesNotContain(wb.Worksheet("الدليل").CellsUsed(), x => x.GetString().Contains("1000 صف"));
    }

    [Fact]
    public async Task Filled_SyarahApp_template_is_previewed_then_saved_in_SyarahApp_and_visible_in_the_portal()
    {
        var c = await P.Employee("U-1001");
        var start = await c.Chat("ابي اضيف سيارات من ملف اكسل");
        Assert.Equal("import_start", start.S("type"));
        Assert.Equal("preview", start.P("request.status").GetString());

        var vinA = Xlsx.NewVin();
        var file = Xlsx.Vehicles(
            new Veh("ك م ل 3301", "95", Code: "NK-01", Vin: vinA, Type: "نقل", Manufacturer: "165 - بي واي دي", Model: "1091 - تشين بلس", InternalNo: "INT-77"),
            new Veh("ك م ل 3302", "ديزل", Code: "NK-02", Type: "شاحنة", Days: "الكل", Consumption: "رحلة", DriverName: "محمد أحمد"),  // بيانات سائق: تُتجاهل
            new Veh("ك م ل 3301", "95", Code: "NK-03"),                                   // نفس اللوحة مرتين في الملف
            new Veh("ك م ل 3303", "91", Code: "NK-04", Vin: "BADVIN", Days: "الأحد والخميس"), // رقم هيكل وأيام غير صالحة
            new Veh("ك م ل 3304", "98", Code: "NK-05", Vin: vinA));                       // نفس رقم الهيكل
        var imp = await c.Upload(start.P("request.id").GetString()!, file, branchId: "B-12");
        var bid = imp.P("batch.id").GetString();
        Assert.Equal("draft", imp.P("batch.status").GetString());
        Assert.Equal(5, imp.GetProperty("total").GetInt32()); // الصف النموذجي SAMPLE لم يُحسب
        var rows = imp.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(["valid", "valid", "duplicate", "invalid", "duplicate"], rows.Select(r => r.S("status")).ToArray());
        Assert.Equal(3, rows[0].GetProperty("rowNo").GetInt32());
        Assert.Contains("رقم الهيكل", rows[3].S("issues")); Assert.Contains("أيام العمل", rows[3].S("issues"));
        Assert.Contains("رقم الهيكل", rows[4].S("issues"));
        Assert.True(rows[1].GetProperty("driverIgnored").GetBoolean());
        Assert.Equal(1, imp.GetProperty("driverRows").GetInt32());
        Assert.All(rows, r => Assert.Equal("B-12", r.S("branchId")));
        // بيانات السائق (وكلمة المرور) لا تُخزّن في مفتاح
        await using (var scope = P.Miftah.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MiftahBiz.Api.Data.MiftahDb>();
            var stored = await db.ImportRows.Where(x => x.BatchId == Guid.Parse(bid!)).Select(x => x.DataJson + x.RawJson).ToListAsync();
            Assert.DoesNotContain(stored, x => x.Contains("Secret#Pass123") || x.Contains("محمد أحمد") || x.Contains("example.com"));
        }
        Assert.Equal(0L, await P.SbxScalar("SELECT COUNT(*) FROM \"Vehicles\" WHERE \"Plate\" LIKE '%330%'"));

        // تغيير فرع الدفعة، ثم تصحيح الصف داخل المحادثة
        imp = await (await c.PutAsJsonAsync($"/api/imports/{bid}/branch", new { branchId = "B-13" })).Json();
        Assert.All(imp.GetProperty("rows").EnumerateArray(), r => Assert.Equal("B-13", r.S("branchId")));
        var input = imp.GetProperty("rows")[3].GetProperty("input");
        Assert.Equal("مجموعة", input.S("consumption") == "group" ? "مجموعة" : input.S("consumption"));
        imp = await (await c.PatchAsJsonAsync($"/api/imports/{bid}/rows/{rows[3].S("id")}", new { vin = Xlsx.NewVin(), workDays = "1,5" })).Json();
        Assert.Equal("valid", imp.GetProperty("rows")[3].S("status"));
        Assert.Equal(3, imp.P("counts.valid").GetInt32());

        // اعتماد ← «قيد التنفيذ» وليس «محفوظ» قبل رد سيارة آب
        imp = await (await c.Post($"/api/imports/{bid}/confirm")).Json();
        Assert.Equal("queued", imp.P("request.status").GetString());
        await P.RunWorkers();
        imp = await (await c.GetAsync($"/api/imports/{bid}")).Json();
        Assert.Equal("completed", imp.P("request.status").GetString());
        var saved = imp.GetProperty("rows").EnumerateArray().Where(r => r.S("status") == "saved").ToList();
        Assert.Equal(3, saved.Count);
        Assert.All(saved, r => { Assert.StartsWith("V-", r.S("syarahVehicleId")); Assert.StartsWith("OP-", r.S("operationRef")); });

        // في سيارة آب بحقول النموذج كما عبّاها العميل
        var a = (await P.SbxRow("SELECT \"Code\",\"Vin\",\"VehicleType\",\"FuelType\",\"WorkDays\",\"ConsumptionMethod\",\"ManufacturerId\",\"ModelId\",\"InternalNo\",\"BranchId\",\"PlateNumber\",\"PlateLetters\" FROM \"Vehicles\" WHERE \"Code\"='NK-01'"))!;
        Assert.Equal(["NK-01", vinA, "نقل", "gasoline95", "1,2,3,4,5", "group", "165", "1091", "INT-77", "B-13", "3301", "ك,م,ل"], a);
        var b = (await P.SbxRow("SELECT \"WorkDays\",\"ConsumptionMethod\",\"FuelType\" FROM \"Vehicles\" WHERE \"Code\"='NK-02'"))!;
        Assert.Equal(["1,2,3,4,5,6,7", "trip", "diesel"], b);
        Assert.Equal("1,5", (await P.SbxRow("SELECT \"WorkDays\" FROM \"Vehicles\" WHERE \"Code\"='NK-04'"))![0]);
        var html = await (await P.Portal("U-1001")).GetStringAsync("/vehicles");
        foreach (var p in new[] { "ك م ل 3301", "ك م ل 3302", "ك م ل 3303", "NK-01", vinA }) Assert.Contains(p, html);

        // الأدمن: الطلب بنتيجته ورقم العملية
        var admin = await P.Staff("ADM-1");
        var detail = await (await admin.GetAsync($"/api/admin/requests/{imp.P("request.id")}")).Json();
        Assert.Equal("completed", detail.P("request.status").GetString());
        Assert.Equal(3, detail.GetProperty("rows").EnumerateArray().Count(r => r.S("status") == "saved"));
    }

    [Fact]
    public async Task A_file_that_is_not_the_SyarahApp_template_is_rejected_with_the_missing_columns()
    {
        var c = await P.Employee("U-1001");
        var start = await c.Chat("ابي اضيف سيارات من ملف اكسل");
        using var wb = new ClosedXML.Excel.XLWorkbook();
        var ws = wb.AddWorksheet("مركبات"); ws.Cell(1, 1).Value = "رقم اللوحة"; ws.Cell(1, 2).Value = "الفرع"; ws.Cell(2, 1).Value = "أ ب ج 1234"; ws.Cell(2, 2).Value = "الرياض";
        using var ms = new MemoryStream(); wb.SaveAs(ms);
        var err = await c.Upload(start.P("request.id").GetString()!, ms.ToArray(), branchId: "B-11", expect: 422);
        Assert.Equal("not_template", err.P("error.code").GetString());
        Assert.Contains("رقم الهيكل", err.P("error.message").GetString());
    }

    [Fact]
    public async Task Manual_vehicles_without_Excel_are_previewed_then_saved_in_SyarahApp()
    {
        var c = await P.Employee("U-1001");
        var start = await c.Chat("ابي اضيف سياره");
        Assert.Equal("import_start", start.S("type"));
        Assert.Equal(200, start.P("start.maxRows").GetInt32());
        Assert.Contains("نقل", start.P("start.form.vehicleTypes").EnumerateArray().Select(x => x.GetString()));
        var rid = start.P("request.id").GetString();
        var vin1 = Xlsx.NewVin();

        object V(string num, string code, string vin, string branch, string fuel = "gasoline95", string days = "1,2,3,4,5") =>
            new Dictionary<string, string> { ["branch"] = branch, ["code"] = code, ["plateNumber"] = num, ["l1"] = "ي", ["l2"] = "د", ["l3"] = "و", ["vehicleType"] = "خصوصي", ["fuel"] = fuel, ["workDays"] = days, ["consumption"] = "group", ["vin"] = vin };
        var imp = await (await c.PostAsJsonAsync("/api/imports/manual", new
        {
            requestId = rid,
            vehicles = new[] { V("4401", "MAN-1", vin1, "B-11"), V("4402", "MAN-2", Xlsx.NewVin(), "B-12", "diesel", "1,2,3,4,5,6,7"), V("4401", "MAN-3", Xlsx.NewVin(), "B-11") }
        })).Json();
        var bid = imp.P("batch.id").GetString();
        Assert.True(imp.P("batch.manual").GetBoolean());
        Assert.Equal("preview", imp.P("request.status").GetString());
        Assert.Equal(2, imp.P("counts.valid").GetInt32());
        Assert.Equal(1, imp.P("counts.duplicate").GetInt32());
        Assert.Equal(0L, await P.SbxScalar("SELECT COUNT(*) FROM \"Vehicles\" WHERE \"Plate\" LIKE '%440%'"));

        await (await c.Post($"/api/imports/{bid}/confirm")).Json();
        await P.RunWorkers();
        imp = await (await c.GetAsync($"/api/imports/{bid}")).Json();
        Assert.Equal("completed", imp.P("request.status").GetString());
        Assert.Equal(2, imp.GetProperty("rows").EnumerateArray().Count(r => r.S("status") == "saved"));
        var w = (await P.SbxRow("SELECT \"BranchId\",\"FuelType\",\"WorkDays\",\"Vin\" FROM \"Vehicles\" WHERE \"Code\"='MAN-1'"))!;
        Assert.Equal(["B-11", "gasoline95", "1,2,3,4,5", vin1], w);
        Assert.Contains("ي د و 4402", await (await P.Portal("U-1001")).GetStringAsync("/vehicles"));

        // مدير فرع جدة لا يضيف مركبة لفرع الرياض
        var m = await P.Employee("U-1003");
        var ms = await m.Chat("ابي اضيف سياره");
        var bad = await (await m.PostAsJsonAsync("/api/imports/manual", new { requestId = ms.P("request.id").GetString(), vehicles = new[] { V("4409", "MAN-9", Xlsx.NewVin(), "B-11") } })).Json();
        Assert.Equal(1, bad.P("counts.invalid").GetInt32());
        Assert.Contains("صلاحيتك", bad.GetProperty("rows")[0].S("issues"));
    }

    [Fact]
    public async Task Excel_file_over_200_vehicles_is_rejected_before_anything_is_saved()
    {
        var c = await P.Employee("U-1001");
        var start = await c.Chat("ابي اضيف سيارات من ملف اكسل");
        var file = Xlsx.Vehicles(Enumerable.Range(1, 201).Select(i => new Veh($"ب ح ر {5000 + i}")).ToArray());
        var err = await c.Upload(start.P("request.id").GetString()!, file, branchId: "B-11", expect: 422);
        Assert.Contains("200", err.P("error.message").GetString());
        Assert.Equal(0L, await P.SbxScalar("SELECT COUNT(*) FROM \"Vehicles\" WHERE \"Plate\" LIKE '%بحر%'"));
    }

    [Fact]
    public async Task Scheduled_report_reaches_the_test_recipient_on_time_with_SyarahApp_numbers()
    {
        var c = await P.Employee("U-1001");
        var form = await c.Chat("جدول تقرير اسبوعي كل احد الساعة 8 الصبح على الايميل");
        Assert.Equal("schedule_form", form.S("type"));
        Assert.Equal("weekly", form.P("form.defaults.frequency").GetString());
        Assert.Equal("08:00", form.P("form.defaults.time").GetString());
        var recipients = form.P("form.recipients").EnumerateArray().ToList();
        var noura = recipients.First(r => r.S("name") == "نورة الشهري" && r.S("channel") == "email").GetProperty("id").GetInt32();
        var unverified = recipients.First(r => !r.GetProperty("verified").GetBoolean()).GetProperty("id").GetInt32();
        var rid = form.P("request.id").GetString();
        object Input(params int[] ids) => new { frequency = "weekly", time = "08:00", dayOfWeek = 0, channel = "email", recipientIds = ids, branch = "all" };

        // مستلم غير مؤكد في سيارة آب يُرفض، وواتساب غير مفعّل لشركة أخرى
        Assert.Equal(422, (await c.Post("/api/schedules/preview", new { requestId = rid, input = Input(noura, unverified) })).Code());

        var prev = await (await c.Post("/api/schedules/preview", new { requestId = rid, input = Input(noura) })).Json();
        Assert.Equal("preview", prev.P("request.status").GetString());
        var saved = await (await c.Post($"/api/requests/{rid}/confirm")).Json();
        Assert.Equal("schedule_saved", saved.S("type"));
        Assert.StartsWith("SC-", saved.P("request.syarahRef").GetString());
        var next = saved.P("schedule.nextRunAt").GetDateTimeOffset();
        Assert.Equal(DayOfWeek.Sunday, next.ToOffset(TimeSpan.FromHours(3)).DayOfWeek);
        Assert.Equal(8, next.ToOffset(TimeSpan.FromHours(3)).Hour);

        // عند الموعد (ساعة اختبار): تشغيل واحد ← رسالة ← صندوق المستلم
        var sf = P.Miftah.Services.GetRequiredService<IServiceScopeFactory>();
        await ReportService.TickAsync(sf, new FixedClock(next.AddMinutes(1)), default);
        Assert.Equal(1, await P.Mft(db => db.ReportRuns.CountAsync()));
        await OutboxWorker.RunOnceAsync(sf, default);
        var inbox = await (await P.Miftah.CreateClient().GetAsync("/api/test/inbox?to=noura@nukhba.test")).Json();
        var msg = inbox.EnumerateArray().Single(m => m.S("body").Contains(saved.P("request.syarahRef").GetString()!));

        // الأرقام في الرسالة = مجموع سيارة آب للأسبوع المكتمل السابق (الأحد–السبت بتوقيت الرياض)
        var local = next.ToOffset(TimeSpan.FromHours(3)).Date;
        var f = new DateTimeOffset(local.AddDays(-7), TimeSpan.FromHours(3)).ToUniversalTime(); var e = new DateTimeOffset(local, TimeSpan.FromHours(3)).ToUniversalTime();
        var amount = (decimal)(await P.SbxScalar("SELECT COALESCE(SUM(\"Amount\"),0) FROM \"Txns\" WHERE \"CompanyId\"='C-1001' AND \"Kind\"='fuel' AND \"At\" >= @p0 AND \"At\" < @p1", f, e))!;
        Assert.Contains($"إجمالي الصرف: {amount:#,##0.00} ريال", msg.S("body"));

        // الموعد التالي تقدّم أسبوعًا، والأدمن يرى التشغيل المرسل وتكلفة الرسالة
        var list = await (await c.GetAsync("/api/schedules")).Json();
        Assert.Equal(next.AddDays(7), list.GetProperty("schedules").EnumerateArray().Single().GetProperty("nextRunAt").GetDateTimeOffset());
        var admin = await P.Staff("ADM-1");
        var ov = await (await admin.GetAsync("/api/admin/overview")).Json();
        var nukhba = ov.GetProperty("companies").EnumerateArray().Single(x => x.S("id") == "C-1001");
        Assert.True(nukhba.P("stats.reportRunsSent").GetInt32() >= 1);
        Assert.True(nukhba.P("stats.msgCostSar").GetDecimal() > 0);
        var integ = await (await admin.GetAsync("/api/admin/integrations")).Json();
        Assert.Contains(integ.P("schedules.list").EnumerateArray(), s => s.S("ref") == saved.P("request.syarahRef").GetString());

        // إيقاف ثم تشغيل من المحادثة
        var sid = saved.P("schedule.id").GetString();
        Assert.Equal("paused", (await (await c.PatchAsJsonAsync($"/api/schedules/{sid}", new { action = "pause" })).Json()).S("status"));
        Assert.Equal(0, await ReportService.TickAsync(sf, new FixedClock(next.AddDays(7).AddMinutes(1)), default));
        Assert.Equal("active", (await (await c.PatchAsJsonAsync($"/api/schedules/{sid}", new { action = "resume" })).Json()).S("status"));
    }

    [Fact]
    public async Task Instant_report_is_sent_to_an_approved_recipient_and_costed()
    {
        var c = await P.Employee("U-1002");
        var rep = await c.Chat("كم صرفنا هالشهر");
        Assert.Equal("report", rep.S("type"));
        var form = await (await c.GetAsync("/api/schedules/form")).Json();
        var wa = form.GetProperty("recipients").EnumerateArray().First(r => r.S("channel") == "whatsapp" && r.GetProperty("verified").GetBoolean()).GetProperty("id").GetInt32();
        var sent = await (await c.Post($"/api/reports/{rep.P("request.id")}/send", new { recipientIds = new[] { wa }, channel = "whatsapp" })).Json();
        Assert.Equal(1, sent.GetProperty("queued").GetInt32());
        await P.RunWorkers();
        var inbox = await (await P.Miftah.CreateClient().GetAsync("/api/test/inbox?to=%2B966500001002")).Json();
        Assert.Contains(rep.P("totals").D("totalAmount").ToString("#,##0.00"), inbox.EnumerateArray().First().S("body"));
        var req = await P.Mft(db => db.Requests.FindAsync(Guid.Parse(rep.P("request.id").GetString()!)).AsTask());
        Assert.True(req!.MsgCostSar > 0);
    }
}
