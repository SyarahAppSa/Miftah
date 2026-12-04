using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using MiftahBiz.Api.Data;
using MiftahBiz.Api.Services;

namespace MiftahBiz.Tests;

/// <summary>
/// إضافة مركبة من صورة رخصة السير (الاستمارة): مفتاح يقرأ الحقول ← تعبّي نموذج الإضافة اليدوية ← العميل يراجع ← تُحفظ في سيارة آب.
/// المزود الوهمي يعيد قيم استمارة حقيقية (بدون بيانات المالك)؛ الصورة نفسها اصطناعية ولا تُحفظ.
/// </summary>
public class A3_PhotoTests(Platform P) : IClassFixture<Platform>
{
    static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0, 0xFF, 0xD9];

    static async Task<HttpResponseMessage> Photo(HttpClient c, string? requestId, byte[] img, string type = "image/jpeg", string name = "istimara.jpg")
    {
        var f = new MultipartFormDataContent();
        var b = new ByteArrayContent(img); b.Headers.ContentType = new MediaTypeHeaderValue(type);
        f.Add(b, "image", name);
        if (requestId is not null) f.Add(new StringContent(requestId), "requestId");
        return await c.PostAsync("/api/imports/photo", f);
    }

    [Fact]
    public void Registration_reply_is_mapped_to_template_fields_and_owner_data_is_dropped()
    {
        var (f, notes, ok) = ImportService.MapRegistration("""
            هذه النتيجة:
            {"isRegistration":true,"ownerName":"اسم المالك","ownerId":"1000000000","vin":"jtmhx09j4f5059087","plateNumber":"١٧٥٥",
             "plateLettersArabic":["ح","ك","ص"],"plateLettersEnglish":"J K X","registrationType":"خصوصي","make":"تويوتا","model":"جي اكس ار",
             "year":"2015","color":"أبيض","confidence":"high","unreadable":[]}
            """);
        Assert.True(ok);
        Assert.Equal("JTMHX09J4F5059087", f["vin"]);
        Assert.Equal("1755", f["plateNumber"]);
        Assert.Equal(["ح", "ك", "ص"], new[] { f["l1"], f["l2"], f["l3"] });
        Assert.Equal("خصوصي", f["vehicleType"]);
        Assert.EndsWith("تويوتا", f["manufacturer"]);
        Assert.EndsWith("جي اكس ار", f["model"]);
        Assert.Equal("2015", f["year"]);
        Assert.Equal("أبيض", f["color"]);
        Assert.Empty(notes);
        Assert.DoesNotContain(f.Values, v => v.Contains("المالك") || v.Contains("1000000000"));
        Assert.All(f.Keys, k => Assert.Contains(k, VehicleTemplate.Editable));

        Assert.False(ImportService.MapRegistration("""{"isRegistration":false}""").Ok);
        Assert.False(ImportService.MapRegistration("لا أستطيع القراءة").Ok);
        var low = ImportService.MapRegistration("""{"isRegistration":true,"plateNumber":"12","plateLettersEnglish":"A B","confidence":"low","unreadable":["vin"]}""");
        Assert.True(low.Ok);
        Assert.Equal(["ب", "أ", "-"], new[] { low.Fields["l1"], low.Fields["l2"], low.Fields["l3"] });
        Assert.Contains(low.Notes, n => n.Contains("غير واضح"));
    }

    [Fact]
    public async Task Registration_photo_fills_the_form_and_the_reviewed_vehicle_is_saved_in_SyarahApp()
    {
        var c = await P.Employee("U-1001");
        var start = await c.Chat("ابي اضيف سياره");
        var rid = start.P("request.id").GetString()!;
        var read = await (await Photo(c, rid, Jpeg)).Json();
        Assert.Equal("vehicle_photo", read.S("type"));
        var f = read.GetProperty("fields");
        Assert.Equal("JTMHX09J4F5059087", f.S("vin"));
        Assert.Equal("1755", f.S("plateNumber"));
        Assert.Equal("ح ك ص", $"{f.S("l1")} {f.S("l2")} {f.S("l3")}");
        Assert.Equal("خصوصي", f.S("vehicleType"));
        Assert.EndsWith("تويوتا", f.S("manufacturer"));
        Assert.EndsWith("جي اكس ار", f.S("model"));
        Assert.Equal("2015", f.S("year"));
        Assert.Equal(0L, await P.SbxScalar("SELECT COUNT(*) FROM \"Vehicles\" WHERE \"Vin\"='JTMHX09J4F5059087'"));

        // العميل يكمل الحقول الناقصة (الفرع، الرمز، الوقود، الأيام، الاستهلاك) ثم يراجع ويعتمد
        var v = f.EnumerateObject().ToDictionary(x => x.Name, x => (string?)x.Value.GetString());
        v["branch"] = "B-11"; v["code"] = "PH-1"; v["fuel"] = "gasoline91"; v["workDays"] = "1,2,3,4,5"; v["consumption"] = "group";
        var imp = await (await c.PostAsJsonAsync("/api/imports/manual", new { requestId = rid, vehicles = new[] { v } })).Json();
        Assert.Equal(1, imp.P("counts.valid").GetInt32());
        var bid = imp.P("batch.id").GetString();
        await (await c.Post($"/api/imports/{bid}/confirm")).Json();
        await P.RunWorkers();
        imp = await (await c.GetAsync($"/api/imports/{bid}")).Json();
        Assert.Equal("completed", imp.P("request.status").GetString());
        var w = (await P.SbxRow("SELECT \"BranchId\",\"Code\",\"Year\"::text,\"Color\" FROM \"Vehicles\" WHERE \"Vin\"='JTMHX09J4F5059087'"))!;
        Assert.Equal(["B-11", "PH-1", "2015", "أبيض"], w);
        Assert.Contains("ح ك ص 1755", await (await P.Portal("U-1001")).GetStringAsync("/vehicles"));
        var calls = await P.Mft(db => db.AiCalls.CountAsync());
        Assert.True(calls >= 1);
    }

    [Fact]
    public async Task Photo_reading_is_refused_cleanly_when_not_an_image_or_switched_off()
    {
        var c = await P.Employee("U-1001");
        var rid = (await c.Chat("ابي اضيف سياره")).P("request.id").GetString()!;
        var bad = await (await Photo(c, rid, "%PDF-1.4 not an image"u8.ToArray(), "image/jpeg")).Json(415);
        Assert.Equal("file_type", bad.P("error.code").GetString());

        // إيقاف الخدمة من لوحة الطوارئ
        await P.Mft(async db => { db.Controls.Add(new ControlFlag { Key = "feature.vehicle_photo", Value = "off", UpdatedAt = DateTimeOffset.UtcNow }); await db.SaveChangesAsync(); });
        var off = await (await Photo(c, rid, Jpeg)).Json(503);
        Assert.Contains("يدويًا", off.P("error.message").GetString());
        await P.Mft(db => db.Controls.Where(x => x.Key == "feature.vehicle_photo").ExecuteDeleteAsync());

        // الشركة لا تسمح بالذكاء الاصطناعي
        var company = (await (await c.GetAsync("/api/me")).Json()).P("company.id").GetString();
        await P.Mft(db => db.Companies.Where(x => x.Id == company).ExecuteUpdateAsync(s => s.SetProperty(x => x.AllowAi, false)));
        try
        {
            var noAi = await (await Photo(c, rid, Jpeg)).Json(503);
            Assert.Equal("ai_unavailable", noAi.P("error.code").GetString());
            Assert.Contains("غير مفعّلة لشركتك", noAi.P("error.message").GetString());
        }
        finally { await P.Mft(db => db.Companies.Where(x => x.Id == company).ExecuteUpdateAsync(s => s.SetProperty(x => x.AllowAi, true))); }
    }
}
