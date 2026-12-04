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
    public async Task Excel_vehicles_are_previewed_then_saved_in_SyarahApp_and_visible_in_the_portal()
    {
        var c = await P.Employee("U-1001");
        var start = await c.Chat("ابي اضيف سيارات من ملف اكسل");
        Assert.Equal("import_start", start.S("type"));
        Assert.Equal("preview", start.P("request.status").GetString());

        var file = Xlsx.Vehicles(
            ("ك م ل 3301", "الرياض", "95", "1200"),
            ("ك م ل 3302", "فرع جدة", "ديزل", ""),          // الحد من القيمة الافتراضية
            ("ك م ل 3301", "الرياض", "95", "1200"),         // مكرر في الملف
            ("3303", "الدمام", "91", "800"),                // لوحة ناقصة الحروف
            ("ك م ل 3304", "", "91", "600"));               // فرع ناقص ← من الافتراضي
        var imp = await c.Upload(start.P("request.id").GetString()!, file);
        var bid = imp.P("batch.id").GetString();
        Assert.Equal("draft", imp.P("batch.status").GetString());
        Assert.Equal(1, imp.P("counts.duplicate").GetInt32());

        // قيم افتراضية مختارة قبل الحفظ، والمعاينة تعرضها
        imp = await (await c.PutAsJsonAsync($"/api/imports/{bid}/mapping", new { mapping = new { }, defaults = new { fuelType = "gasoline91", limitPeriod = "monthly", limitAmount = 900, branchId = "B-13" } })).Json();
        var rows = imp.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal("invalid", rows[3].S("status"));
        Assert.Equal(900m, rows[1].D("limit"));
        Assert.Equal("B-13", rows[4].S("branchId"));
        // لا شيء في سيارة آب قبل الاعتماد
        Assert.Equal(0L, await P.SbxScalar("SELECT COUNT(*) FROM \"Vehicles\" WHERE \"Plate\" LIKE '%330%'"));

        // تصحيح الصف داخل المحادثة
        imp = await (await c.PatchAsJsonAsync($"/api/imports/{bid}/rows/{rows[3].S("id")}", new { plate = "ك م ل 3303" })).Json();
        Assert.Equal(4, imp.P("counts.valid").GetInt32());

        // اعتماد ← «قيد التنفيذ» وليس «محفوظ» قبل رد سيارة آب
        imp = await (await c.Post($"/api/imports/{bid}/confirm")).Json();
        Assert.Equal("queued", imp.P("request.status").GetString());
        Assert.Equal(4, imp.P("counts.queued").GetInt32());

        await P.RunWorkers();
        imp = await (await c.GetAsync($"/api/imports/{bid}")).Json();
        Assert.Equal("completed", imp.P("request.status").GetString());
        var saved = imp.GetProperty("rows").EnumerateArray().Where(r => r.S("status") == "saved").ToList();
        Assert.Equal(4, saved.Count);
        Assert.All(saved, r => { Assert.StartsWith("V-", r.S("syarahVehicleId")); Assert.StartsWith("OP-", r.S("operationRef")); });

        // ظاهرة في سيارة آب: الواجهة البرمجية كما يراها المستخدم + صفحة المركبات في البوابة
        var api = P.Sandbox.CreateClient();
        api.DefaultRequestHeaders.Add("X-Api-Key", "sandbox-test-key"); api.DefaultRequestHeaders.Add("X-Acting-User", "U-1001");
        var list = await (await api.GetAsync("/v1/companies/C-1001/vehicles")).Json();
        foreach (var r in saved)
        {
            var v = list.EnumerateArray().Single(x => x.S("id") == r.S("syarahVehicleId"));
            Assert.Equal(r.S("plate"), v.S("plateDisplay"));
        }
        var html = await (await P.Portal("U-1001")).GetStringAsync("/vehicles");
        foreach (var p in new[] { "ك م ل 3301", "ك م ل 3302", "ك م ل 3303", "ك م ل 3304" }) Assert.Contains(p, html);
        var diesel = list.EnumerateArray().Single(x => x.S("plateDisplay") == "ك م ل 3302");
        Assert.Equal("diesel", diesel.S("fuelType")); Assert.Equal(900m, diesel.D("limitAmount")); Assert.Equal("B-12", diesel.S("branchId"));

        // الأدمن: الطلب بنتيجته ورقم العملية
        var admin = await P.Staff("ADM-1");
        var detail = await (await admin.GetAsync($"/api/admin/requests/{imp.P("request.id")}")).Json();
        Assert.Equal("completed", detail.P("request.status").GetString());
        Assert.Equal(4, detail.GetProperty("rows").EnumerateArray().Count(r => r.S("status") == "saved"));
    }

    [Fact]
    public async Task Manual_vehicles_without_Excel_are_previewed_then_saved_in_SyarahApp()
    {
        var c = await P.Employee("U-1001");
        var start = await c.Chat("ابي اضيف سياره");
        Assert.Equal("import_start", start.S("type"));
        Assert.Equal(200, start.P("start.maxRows").GetInt32());
        var rid = start.P("request.id").GetString();

        var imp = await (await c.PostAsJsonAsync("/api/imports/manual", new
        {
            requestId = rid,
            vehicles = new object[]
            {
                new { plate = "ي د و 4401", branchId = "B-11", fuelType = "gasoline95", limitAmount = 1500, limitPeriod = "monthly", make = "تويوتا كامري" },
                new { plate = "ي د و 4402", branchId = "B-12", fuelType = "diesel", limitAmount = 300, limitPeriod = "weekly" },
                new { plate = "ي د و 4401", branchId = "B-11", fuelType = "gasoline95", limitAmount = 1500, limitPeriod = "monthly" }, // نفس المركبة مرتين
            }
        })).Json();
        var bid = imp.P("batch.id").GetString();
        Assert.Equal("preview", imp.P("request.status").GetString());
        Assert.Equal(2, imp.P("counts.valid").GetInt32());
        Assert.Equal(1, imp.P("counts.duplicate").GetInt32());
        Assert.Equal(0L, await P.SbxScalar("SELECT COUNT(*) FROM \"Vehicles\" WHERE \"Plate\" LIKE '%440%'"));

        imp = await (await c.Post($"/api/imports/{bid}/confirm")).Json();
        await P.RunWorkers();
        imp = await (await c.GetAsync($"/api/imports/{bid}")).Json();
        Assert.Equal("completed", imp.P("request.status").GetString());
        Assert.Equal(2, imp.GetProperty("rows").EnumerateArray().Count(r => r.S("status") == "saved"));

        var api = P.Sandbox.CreateClient();
        api.DefaultRequestHeaders.Add("X-Api-Key", "sandbox-test-key"); api.DefaultRequestHeaders.Add("X-Acting-User", "U-1001");
        var list = await (await api.GetAsync("/v1/companies/C-1001/vehicles")).Json();
        var w = list.EnumerateArray().Single(x => x.S("plateDisplay") == "ي د و 4402");
        Assert.Equal("diesel", w.S("fuelType")); Assert.Equal(300m, w.D("limitAmount")); Assert.Equal("weekly", w.S("limitPeriod")); Assert.Equal("B-12", w.S("branchId"));
        Assert.Contains("ي د و 4401", await (await P.Portal("U-1001")).GetStringAsync("/vehicles"));

        // مدير فرع جدة لا يضيف مركبة لفرع الرياض
        var m = await P.Employee("U-1003");
        var ms = await m.Chat("ابي اضيف سياره");
        var bad = await (await m.PostAsJsonAsync("/api/imports/manual", new { requestId = ms.P("request.id").GetString(), vehicles = new[] { new { plate = "ي د و 4409", branchId = "B-11", fuelType = "diesel", limitAmount = 300, limitPeriod = "weekly" } } })).Json();
        Assert.Equal(1, bad.P("counts.invalid").GetInt32());
        Assert.Contains("صلاحيتك", bad.GetProperty("rows")[0].S("issues"));
    }

    [Fact]
    public async Task Excel_file_over_200_vehicles_is_rejected_before_anything_is_saved()
    {
        var c = await P.Employee("U-1001");
        var start = await c.Chat("ابي اضيف سيارات من ملف اكسل");
        var file = Xlsx.Vehicles(Enumerable.Range(1, 201).Select(i => ($"ت ج ر {5000 + i}", "الرياض", "91", "500")).ToArray());
        using var content = new MultipartFormDataContent();
        content.Add(new ByteArrayContent(file), "file", "big.xlsx");
        content.Add(new StringContent(start.P("request.id").GetString()!), "requestId");
        var res = await c.PostAsync("/api/imports", content);
        Assert.Equal(422, (int)res.StatusCode);
        Assert.Contains("200", await res.Content.ReadAsStringAsync());
        Assert.Equal(0L, await P.SbxScalar("SELECT COUNT(*) FROM \"Vehicles\" WHERE \"Plate\" LIKE '%تجر%'"));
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
