using System.Text.Json;

namespace MiftahBiz.Tests;

/// <summary>
/// اختبار القبول 1 — عزل الشركة والفرع والصلاحيات.
/// كل قراءة وإجراء يُتحقق منه في خادم مفتاح من جلسة سيارة آب، وسيارة آب نفسها ترفض ما يخرج عن صلاحية المستخدم (دفاع ثانٍ).
/// </summary>
public class A1_IsolationTests(Platform P) : IClassFixture<Platform>
{
    [Fact]
    public async Task Branch_manager_sees_and_acts_only_within_his_branch()
    {
        var m = await P.Employee("U-1003"); // مدير فرع جدة B-12

        // بلا تحديد فرع: النطاق يصبح فرعه وحده، والأرقام تطابق ما يراه في بوابته
        var st = await (await m.Post("/api/statement", new { })).Json();
        Assert.Equal("B-12", st.P("scope.id").GetString());
        var portal = await (await (await P.Portal("U-1003")).GetAsync($"/portal/api/statement?from={st.P("period.from")}&to={st.P("period.to")}")).Json();
        Assert.Equal(portal.D("closingBalance"), st.P("totals").D("closingBalance"));
        Assert.All(st.GetProperty("branches").EnumerateArray(), b => Assert.Equal("B-12", b.S("id")));

        // فرع آخر أو كل الشركة أو المحفظة الرئيسية: مرفوض من الخادم
        foreach (var branch in new[] { "B-11", "B-13", "main" })
            Assert.Equal(403, (await m.Post("/api/statement", new { branch })).Code());
        // «كل الشركة» لمدير فرع = كل ما يملكه فقط (فرعه)
        Assert.Equal("B-12", (await (await m.Post("/api/statement", new { branch = "all" })).Json()).P("scope.id").GetString());
        Assert.Equal(403, (await m.Post("/api/reports/now", new { branch = "B-11" })).Code());
        // ولو طلبها باللهجة في المحادثة
        var other = await m.Chat("ابي كشف حساب فرع الرياض الشهر الماضي");
        Assert.Equal("text", other.S("type")); // لا كشف — فرع الرياض ليس ضمن فروعه أصلًا
        Assert.Contains("ضمن فروعك", other.S("message"));

        // نموذج الجدولة لا يعرض إلا فرعه
        var form = await (await m.GetAsync("/api/schedules/form")).Json();
        Assert.Equal(["B-12", "vehicle"], form.GetProperty("branches").EnumerateArray().Select(b => b.S("id")).ToArray());

        // ملف المركبات يُضاف لفرعه تلقائيًا، ولا يستطيع اختيار فرع الرياض عند الرفع أو في التصحيح أو للدفعة
        var start = await m.Chat(action: "vehicles");
        Assert.Equal(["B-12"], start.P("start.branches").EnumerateArray().Select(b => b.S("id")).ToArray());
        var file = Xlsx.Vehicles(new Veh("ط ي ب 1101"), new Veh("ط ي ب 1102"));
        await m.Upload(start.P("request.id").GetString()!, file, branchId: "B-11", expect: 403);
        var imp = await m.Upload(start.P("request.id").GetString()!, file);
        var rows = imp.GetProperty("rows").EnumerateArray().ToList();
        Assert.All(rows, r => { Assert.Equal("valid", r.S("status")); Assert.Equal("B-12", r.S("branchId")); });
        Assert.Equal(403, (await m.PatchAsJsonAsync($"/api/imports/{imp.P("batch.id")}/rows/{rows[1].S("id")}", new { branch = "B-11" })).Code());
        Assert.Equal(403, (await m.PutAsJsonAsync($"/api/imports/{imp.P("batch.id")}/branch", new { branchId = "B-11" })).Code());

        // دفاع ثانٍ: سيارة آب ترفض مباشرة نفس الطلب باسم المستخدم حتى لو تجاوز أحد مفتاح
        var direct = P.Sandbox.CreateClient();
        direct.DefaultRequestHeaders.Add("X-Api-Key", "sandbox-test-key");
        direct.DefaultRequestHeaders.Add("X-Acting-User", "U-1003");
        Assert.Equal(403, (await direct.GetAsync("/v1/companies/C-1001/statement?from=2026-11-01&to=2026-11-30&branchId=B-11")).Code());
        // وبلا فرع: سيارة آب تقصر النتيجة على فرعه ولا تعيد بيانات الشركة كلها
        var narrowed = await (await direct.GetAsync("/v1/companies/C-1001/statement?from=2026-11-01&to=2026-11-30")).Json();
        Assert.Equal(["B-12"], narrowed.GetProperty("scope").EnumerateArray().Select(x => x.GetString()).ToArray());
        direct.DefaultRequestHeaders.Remove("X-Acting-User"); direct.DefaultRequestHeaders.Add("X-Acting-User", "U-2001");
        Assert.Equal(403, (await direct.GetAsync("/v1/companies/C-1001/statement?from=2026-11-01&to=2026-11-30")).Code());
    }

    [Fact]
    public async Task Companies_cannot_see_or_touch_each_other()
    {
        var a = await P.Employee("U-1001"); // النخبة
        var b = await P.Employee("U-2001"); // الرواد

        var start = await a.Chat(action: "vehicles");
        var reqId = start.P("request.id").GetString()!;
        var imp = await a.Upload(reqId, Xlsx.Vehicles(new Veh("ع ك ل 2201", "95")), branchId: "B-11");
        var batchId = imp.P("batch.id").GetString();

        var sched = await a.Chat(action: "report");
        var rcpt = sched.P("form.recipients").EnumerateArray().First(r => r.GetProperty("verified").GetBoolean() && r.S("channel") == "email").GetProperty("id").GetInt32();
        var prev = await (await a.Post("/api/schedules/preview", new { requestId = sched.P("request.id").GetString(), input = new { frequency = "daily", time = "07:00", channel = "email", recipientIds = new[] { rcpt }, branch = "all" } })).Json();
        var saved = await (await a.Post($"/api/requests/{prev.P("request.id")}/confirm")).Json();
        var schedId = saved.P("schedule.id").GetString();

        // الشركة الثانية: كل محاولات الوصول لموارد الأولى = غير موجود
        Assert.Equal(404, (await b.GetAsync($"/api/imports/{batchId}")).Code());
        Assert.Equal(404, (await b.Post($"/api/imports/{batchId}/confirm")).Code());
        Assert.Equal(404, (await b.GetAsync($"/api/requests/{reqId}")).Code());
        Assert.Equal(404, (await b.Post($"/api/requests/{reqId}/cancel")).Code());
        Assert.Equal(404, (await b.PatchAsJsonAsync($"/api/schedules/{schedId}", new { action = "pause" })).Code());
        var bList = await (await b.GetAsync("/api/schedules")).Json();
        Assert.Empty(bList.GetProperty("schedules").EnumerateArray());
        // ولا يستطيع طلب فرع شركة أخرى
        Assert.Equal(403, (await b.Post("/api/statement", new { branch = "B-11" })).Code());

        // كشف الثانية لشركتها هي، ومطابق لبوابتها
        var st = await (await b.Post("/api/statement", new { })).Json();
        Assert.StartsWith("ST-C-1002", st.P("request.syarahRef").GetString());
        var portal = await (await (await P.Portal("U-2001")).GetAsync($"/portal/api/statement?from={st.P("period.from")}&to={st.P("period.to")}")).Json();
        Assert.Equal(portal.D("closingBalance"), st.P("totals").D("closingBalance"));

        // اسم المساعد من الحساب المسجل
        Assert.Equal("مفتاح | مؤسسة الرواد للتوزيع", (await (await b.GetAsync("/api/me")).Json()).S("assistantName"));
    }

    [Fact]
    public async Task Sessions_come_only_from_SyarahApp_and_cannot_be_forged_or_reused()
    {
        var code = (await (await P.Sandbox.CreateClient().PostAsJsonAsync("/_test/launch", new { userId = "U-1001" })).Json()).S("code");
        var c = P.Miftah.CreateClient();
        Assert.Equal(200, (await c.PostAsJsonAsync("/api/session/exchange", new { code })).Code());
        Assert.Equal(401, (await c.PostAsJsonAsync("/api/session/exchange", new { code })).Code()); // رمز الفتح لمرة واحدة
        Assert.Equal(401, (await c.PostAsJsonAsync("/api/session/exchange", new { code = "forged-code" })).Code());

        var forged = P.Miftah.CreateClient();
        forged.DefaultRequestHeaders.Add("Authorization", "Bearer " + Convert.ToBase64String(Guid.NewGuid().ToByteArray()));
        Assert.Equal(401, (await forged.GetAsync("/api/me")).Code());
        Assert.Equal(401, (await P.Miftah.CreateClient().PostAsJsonAsync("/api/chat", new { action = "statement" })).Code());
    }

    [Fact]
    public async Task Permissions_are_checked_on_every_read_and_action()
    {
        // اطلاع فقط (reports.view)
        var v = await P.Employee("U-1004");
        Assert.Equal(403, (await v.Post("/api/statement", new { })).Code());
        Assert.Equal(403, (await v.GetAsync("/api/statement.xlsx?from=2026-11-01&to=2026-11-30")).Code());
        Assert.Equal(403, (await v.Post("/api/chat", new { action = "vehicles" })).Code());
        Assert.Equal(403, (await v.GetAsync("/api/schedules/form")).Code());
        Assert.Equal(200, (await v.Post("/api/reports/now", new { })).Code());

        // المالية: تقرأ وتنزّل، لكن لا تضيف مركبات
        var f = await P.Employee("U-1002");
        Assert.Equal(200, (await f.GetAsync("/api/statement.xlsx?from=2026-11-01&to=2026-11-30")).Code());
        Assert.Equal(403, (await f.Post("/api/chat", new { action = "vehicles" })).Code());

        // مدير الفرع: يعرض الكشف ولا ينزّله
        var m = await P.Employee("U-1003");
        var st = await (await m.Post("/api/statement", new { })).Json();
        Assert.False(st.GetProperty("canDownload").GetBoolean());
        Assert.Equal(403, (await m.GetAsync($"/api/statement.xlsx?from={st.P("period.from")}&to={st.P("period.to")}")).Code());

        // سحب صلاحية في سيارة آب يسري على الجلسة المفتوحة (إعادة تحقق دورية من سيارة آب)
        Assert.Equal(200, (await m.Post("/api/chat", new { action = "vehicles" })).Code());
        await P.SbxExec("UPDATE \"Users\" SET \"Permissions\" = replace(\"Permissions\", ',vehicles.create', '') WHERE \"Id\" = 'U-1003'");
        Assert.Equal(403, (await m.Post("/api/chat", new { action = "vehicles" })).Code());
        await P.SbxExec("UPDATE \"Users\" SET \"Permissions\" = \"Permissions\" || ',vehicles.create' WHERE \"Id\" = 'U-1003'");

        // شركة غير مفعّلة في التجربة
        var off = await P.Employee("U-3001");
        var chat = await off.Chat(action: "statement");
        Assert.Contains("غير مفعّل", chat.S("message"));
        Assert.Equal(403, (await off.Post("/api/statement", new { })).Code());
    }

    [Fact]
    public async Task Support_staff_see_minimal_data_and_cannot_change_settings()
    {
        var a = await P.Employee("U-1001");
        await a.Chat("كشف حساب الشهر الماضي ارسله على noura.personal@example.com");
        var support = await P.Staff("SUP-1");
        var list = await (await support.GetAsync("/api/admin/requests")).Json();
        var row = list.EnumerateArray().First(r => r.S("companyId") == "C-1001");
        Assert.Equal("نورة ا.", row.S("user")); // اسم مختصر
        var detail = await (await support.GetAsync($"/api/admin/requests/{row.S("id")}")).Json();
        Assert.DoesNotContain("noura.personal@example.com", detail.GetRawText());
        Assert.Equal(JsonValueKind.Null, detail.P("request.userId").ValueKind);
        Assert.Equal(403, (await support.PatchAsJsonAsync("/api/admin/companies/C-1001", new { pilotEnabled = false, reason = "x" })).Code());
        Assert.Equal(403, (await support.Post("/api/admin/controls", new { key = "vehicles", value = "off", reason = "x" })).Code());

        var admin = await P.Staff("ADM-1");
        var full = await (await admin.GetAsync($"/api/admin/requests/{row.S("id")}")).Json();
        Assert.Equal("U-1001", full.P("request.userId").GetString());
    }
}
