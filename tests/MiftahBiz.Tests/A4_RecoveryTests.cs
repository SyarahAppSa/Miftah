using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MiftahBiz.Api.Services;

namespace MiftahBiz.Tests;

/// <summary>
/// اختبار القبول 4 — التعافي من الانقطاع والطلبات المكررة دون حفظ أو إرسال مكرر.
/// الأعطال تُحقن في سيارة آب: «before» = رفض قبل التنفيذ، «after_commit» = نُفّذ فعلًا ثم ضاع الرد.
/// </summary>
public class A4_RecoveryTests(Platform P) : IClassFixture<Platform>
{
    async Task<long> SbxCount(string table, string where) => (long)(await P.SbxScalar($"SELECT COUNT(*) FROM \"{table}\" WHERE {where}"))!;

    async Task<(HttpClient c, string bid)> Confirmed(params Veh[] rows)
    {
        var c = await P.Employee("U-1001");
        var start = await c.Chat(action: "vehicles");
        var imp = await c.Upload(start.P("request.id").GetString()!, Xlsx.Vehicles(rows), branchId: "B-11");
        var bid = imp.P("batch.id").GetString()!;
        await (await c.Post($"/api/imports/{bid}/confirm")).Json();
        return (c, bid);
    }

    [Fact]
    public async Task Vehicle_saved_once_when_SyarahApp_reply_is_lost_after_commit()
    {
        await P.Fault("POST /v1/companies/C-1001/vehicles", "after_commit", 1);
        var (c, bid) = await Confirmed(new Veh("ر د د 4401", "95"), new Veh("ر د د 4402", "95"));

        await P.RunWorkers(); // الصف الأول نُفّذ في سيارة آب وضاع الرد
        var mid = await (await c.GetAsync($"/api/imports/{bid}")).Json();
        Assert.Equal("sending", mid.GetProperty("rows")[0].S("status")); // «قيد التنفيذ» — ليس محفوظًا ولا فاشلًا
        Assert.Equal(1L, await SbxCount("Vehicles", "\"Plate\" = 'ردد4401'"));

        await P.SkipBackoff(); await P.RunWorkers(); // يتحقق من العملية الأصلية بدل الإرسال من جديد
        var done = await (await c.GetAsync($"/api/imports/{bid}")).Json();
        Assert.Equal("completed", done.P("request.status").GetString());
        Assert.All(done.GetProperty("rows").EnumerateArray(), r => Assert.Equal("saved", r.S("status")));
        Assert.Equal(1L, await SbxCount("Vehicles", "\"Plate\" = 'ردد4401'"));
        var vid = (string)(await P.SbxScalar("SELECT \"Id\" FROM \"Vehicles\" WHERE \"Plate\" = 'ردد4401'"))!;
        Assert.Equal(vid, done.GetProperty("rows")[0].S("syarahVehicleId"));
    }

    [Fact]
    public async Task Outage_before_execution_is_retried_until_saved_and_duplicate_confirms_are_rejected()
    {
        await P.Fault("POST /v1/companies/C-1001/vehicles", "before", 3);
        var vin4501 = Xlsx.NewVin();
        var (c, bid) = await Confirmed(new Veh("ق ط ع 4501", Vin: vin4501));
        // نقرة ثانية على «اعتمد» (متتالية ومتزامنة) لا تضيف شيئًا
        Assert.Equal(409, (await c.Post($"/api/imports/{bid}/confirm")).Code());
        var both = await Task.WhenAll(c.Post($"/api/imports/{bid}/confirm"), c.Post($"/api/imports/{bid}/confirm"));
        Assert.All(both, r => Assert.Equal(409, r.Code()));

        for (var i = 0; i < 4; i++) { await P.RunWorkers(); await P.SkipBackoff(); }
        var done = await (await c.GetAsync($"/api/imports/{bid}")).Json();
        Assert.Equal("saved", done.GetProperty("rows")[0].S("status"));
        Assert.Equal(1L, await SbxCount("Vehicles", "\"Plate\" = 'قطع4501'"));

        // رفع نفس الملف مرة ثانية: الصف «موجود مسبقًا» في سيارة آب ولا يُرسل
        var start = await c.Chat(action: "vehicles");
        var again = await c.Upload(start.P("request.id").GetString()!, Xlsx.Vehicles(new Veh("ق ط ع 4501", Vin: vin4501)), branchId: "B-11");
        Assert.Equal("exists", again.GetProperty("rows")[0].S("status"));
    }

    [Fact]
    public async Task Long_outage_marks_rows_failed_and_retryable_then_customer_retry_saves_once()
    {
        await P.Fault("POST /v1/companies/C-1001/vehicles", "before", 50);
        var (c, bid) = await Confirmed(new Veh("ق ص ل 4601", "ديزل"));
        for (var i = 0; i < 6; i++) { await P.RunWorkers(); await P.SkipBackoff(); }
        var failed = await (await c.GetAsync($"/api/imports/{bid}")).Json();
        Assert.Equal("failed", failed.GetProperty("rows")[0].S("status"));
        Assert.True(failed.GetProperty("rows")[0].GetProperty("retryable").GetBoolean());
        Assert.Equal("failed", failed.P("request.status").GetString());

        await P.ClearFaults();
        await (await c.Post($"/api/imports/{bid}/retry")).Json();
        await P.RunWorkers();
        var done = await (await c.GetAsync($"/api/imports/{bid}")).Json();
        Assert.Equal("saved", done.GetProperty("rows")[0].S("status"));
        Assert.Equal(1L, await SbxCount("Vehicles", "\"Plate\" = 'قصل4601'"));
    }

    [Fact]
    public async Task Emergency_stop_pauses_in_flight_rows_and_resume_continues_where_it_stopped()
    {
        var admin = await P.Staff("ADM-1");
        var (c, bid) = await Confirmed(new Veh("و ق ع 4701"));
        await (await admin.Post("/api/admin/controls", new { key = "vehicles", value = "off", reason = "اختبار الطوارئ" })).Json();
        await P.RunWorkers();
        Assert.Equal("queued", (await (await c.GetAsync($"/api/imports/{bid}")).Json()).GetProperty("rows")[0].S("status"));
        Assert.Equal(0L, await SbxCount("Vehicles", "\"Plate\" = 'وقع4701'"));
        Assert.Equal(503, (await c.Post("/api/chat", new { action = "vehicles" })).Code()); // رسالة واضحة للعميل

        await (await admin.Post("/api/admin/controls", new { key = "vehicles", value = "on", reason = "انتهى الاختبار" })).Json();
        await P.RunWorkers();
        Assert.Equal("saved", (await (await c.GetAsync($"/api/imports/{bid}")).Json()).GetProperty("rows")[0].S("status"));
        Assert.Equal(1L, await SbxCount("Vehicles", "\"Plate\" = 'وقع4701'"));
        var audit = await (await admin.GetAsync("/api/admin/audit")).Json();
        Assert.Contains(audit.EnumerateArray(), a => a.S("action") == "control.feature.vehicles" && a.S("reason") == "اختبار الطوارئ");
    }

    [Fact]
    public async Task Balance_transfer_executes_once_despite_lost_reply_and_double_confirm()
    {
        var admin = await P.Staff("ADM-1");
        await (await admin.PatchAsJsonAsync("/api/admin/companies/C-1001", new { services = new[] { "statement", "reports", "vehicles", "drivers", "transfers" }, reason = "تجربة التوسع" })).Json();
        var c = await P.Employee("U-1001");
        decimal Bal(System.Text.Json.JsonElement w, string id) => w.EnumerateArray().Single(x => x.S("id") == id).D("balance");
        var before = (await c.Chat(action: "wallets")).GetProperty("wallets");

        var form = await c.Chat("وزع رصيد");
        Assert.Equal("transfer_form", form.S("type"));
        var prev = await (await c.Post("/api/transfers/preview", new { requestId = form.P("request.id").GetString(), from = "main", to = "B-11", amount = 1250.50m })).Json();
        Assert.Equal(Bal(before, "main") - 1250.50m, prev.P("from.after").GetDecimal());
        Assert.Equal(Bal(before, "B-11") + 1250.50m, prev.P("to.after").GetDecimal());
        Assert.Equal(0L, await SbxCount("Operations", "\"Kind\" = 'transfer'")); // المعاينة لا تنفذ شيئًا

        await P.Fault("POST /v1/companies/C-1001/transfers", "after_commit", 1);
        var rid = prev.P("request.id").GetString();
        var tries = await Task.WhenAll(c.Post($"/api/requests/{rid}/confirm"), c.Post($"/api/requests/{rid}/confirm"));
        Assert.Single(tries, r => r.Code() == 200);
        Assert.Single(tries, r => r.Code() == 409);
        var first = await tries.Single(r => r.Code() == 200).Json();
        Assert.NotEqual("completed", first.P("request.status").GetString()); // ضاع الرد: لا يُعلن النجاح

        await P.SkipBackoff(); await P.RunWorkers(); // يسأل سيارة آب عن العملية الأصلية
        var st = await (await c.GetAsync($"/api/requests/{rid}")).Json();
        Assert.Equal("completed", st.P("request.status").GetString());
        Assert.StartsWith("TR-", st.P("request.syarahRef").GetString());
        Assert.Equal(1L, await SbxCount("Txns", $"\"Kind\" = 'transfer_out' AND \"Ref\" LIKE '{st.P("request.syarahRef").GetString()}%'"));

        var after = (await c.Chat(action: "wallets")).GetProperty("wallets");
        Assert.Equal(Bal(before, "main") - 1250.50m, Bal(after, "main"));
        Assert.Equal(Bal(before, "B-11") + 1250.50m, Bal(after, "B-11"));

        // الرصيد يُعاد فحصه لحظة التنفيذ
        var big = await (await c.Post("/api/transfers/preview", new { from = "B-13", to = "B-11", amount = Bal(after, "B-13") })).Json();
        await P.SbxExec("INSERT INTO \"Txns\" (\"Ref\",\"CompanyId\",\"BranchId\",\"Kind\",\"Amount\",\"Liters\",\"Description\",\"At\") VALUES ('TST-1','C-1001','B-13','fuel',50,20,'تعبئة أثناء المعاينة',now())");
        Assert.Equal(422, (await c.Post($"/api/requests/{big.P("request.id")}/confirm")).Code());
    }

    [Fact]
    public async Task Scheduled_report_is_sent_once_per_period_across_restarts_outages_and_stuck_sends()
    {
        var c = await P.Employee("U-1001");
        var form = await c.Chat(action: "report");
        var noura = form.P("form.recipients").EnumerateArray().First(r => r.S("name") == "نورة الشهري" && r.S("channel") == "email").GetProperty("id").GetInt32();
        await (await c.Post("/api/schedules/preview", new { requestId = form.P("request.id").GetString(), input = new { frequency = "daily", time = "06:30", channel = "email", recipientIds = new[] { noura }, branch = "B-11" } })).Json();
        var saved = await (await c.Post($"/api/requests/{form.P("request.id")}/confirm")).Json();
        var sref = saved.P("request.syarahRef").GetString()!;
        var next = saved.P("schedule.nextRunAt").GetDateTimeOffset();
        var sf = P.Miftah.Services.GetRequiredService<IServiceScopeFactory>();
        var at = new FixedClock(next.AddMinutes(2));

        // سيارة آب متوقفة وقت التشغيل: لا رسالة، ولا يضيع التشغيل
        await P.Fault("GET /v1/companies/C-1001/consumption", "before", 1);
        await ReportService.TickAsync(sf, at, default);
        Assert.Equal(0L, await P.Mft(db => db.Outbox.LongCountAsync(o => o.DedupeKey.Contains(saved.P("schedule.id").GetString()!.Replace("-", "")) || o.Body.Contains(sref))));

        // إعادة التشغيل (نفس اللحظة، كأن الخادم أُعيد تشغيله مرتين) ← تشغيل واحد للفترة ورسالة واحدة
        await ReportService.TickAsync(sf, at, default);
        await ReportService.TickAsync(sf, at, default);
        Assert.Equal(1, await P.Mft(db => db.ReportRuns.CountAsync()));
        Assert.Equal(1, await P.Mft(db => db.Outbox.CountAsync(o => o.Body.Contains(sref))));

        // انقطاع أثناء الإرسال: الرسالة عالقة «جاري الإرسال» ← العامل يتحقق ولا يكرر
        await OutboxWorker.RunOnceAsync(sf, default);
        await P.Mft(db => db.Database.ExecuteSqlRawAsync("UPDATE \"Outbox\" SET \"Status\" = 'sending', \"SendingAt\" = now() - interval '10 minutes'"));
        await OutboxWorker.RunOnceAsync(sf, default);
        await OutboxWorker.RunOnceAsync(sf, default);
        var inbox = await (await P.Miftah.CreateClient().GetAsync("/api/test/inbox?to=noura@nukhba.test")).Json();
        Assert.Single(inbox.EnumerateArray(), m => m.S("body").Contains(sref));
        Assert.Equal("sent", await P.Mft(db => db.Outbox.Where(o => o.Body.Contains(sref)).Select(o => o.Status).SingleAsync()));
    }

    [Fact]
    public async Task AI_provider_outage_falls_back_to_the_other_provider_then_degrades_to_buttons()
    {
        var c = await P.Employee("U-1001");
        P.Config["Ai:Fake:Fail"] = "anthropic";
        try
        {
            var st = await c.Chat("بغيت كشف حساب للربع اللي فات لو سمحت");
            Assert.Equal("statement", st.S("type"));
            Assert.Equal("ai", st.P("request.resolvedBy").GetString());
            var calls = await P.Mft(db => db.AiCalls.OrderBy(a => a.Id).Select(a => new { a.Provider, a.Ok, a.Fallback }).ToListAsync());
            Assert.Equal(("anthropic", false), (calls[^2].Provider, calls[^2].Ok));
            Assert.Equal(("openai", true, true), (calls[^1].Provider, calls[^1].Ok, calls[^1].Fallback));
            var portal = await (await (await P.Portal("U-1001")).GetAsync($"/portal/api/statement?from={st.P("period.from")}&to={st.P("period.to")}")).Json();
            Assert.Equal(portal.D("closingBalance"), st.P("totals").D("closingBalance")); // الأرقام من سيارة آب وليس من النموذج

            P.Config["Ai:Fake:Fail"] = "anthropic,openai";
            var down = await c.Chat("بغيت كشف حساب للربع اللي فات لو سمحت");
            Assert.Equal("text", down.S("type"));
            Assert.NotEmpty(down.GetProperty("chips").EnumerateArray());
            // الأزرار تعمل بلا نموذج
            Assert.Equal("statement", (await c.Chat(action: "statement")).S("type"));
        }
        finally { P.Config["Ai:Fake:Fail"] = null; }
    }

    [Fact]
    public async Task SyarahApp_outage_on_a_read_shows_a_clear_error_and_records_the_failed_step()
    {
        var c = await P.Employee("U-1001");
        await P.Fault("GET /v1/companies/C-1001/statement", "before", 1);
        var r = await c.Post("/api/statement", new { });
        Assert.Equal(503, r.Code());
        var err = await r.Json(503);
        Assert.Contains("سيارة آب", err.P("error.message").GetString());
        var failed = await P.Mft(db => db.Requests.Where(x => x.Kind == "statement" && x.Status == "failed").OrderByDescending(x => x.CreatedAt).FirstAsync());
        Assert.Equal("fetch_statement", failed.ErrorStep);
        Assert.Equal(200, (await c.Post("/api/statement", new { })).Code());
    }
}
