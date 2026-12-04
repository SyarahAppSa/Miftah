using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MiftahBiz.Api.Data;
using MiftahBiz.Api.Syarah;
using Npgsql;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace MiftahBiz.Tests;

/// <summary>
/// مفتاح للشركات + محاكي سيارة آب (البوابة + الواجهة البرمجية) داخل الاختبار، كل واحد بقاعدة PostgreSQL حقيقية جديدة.
/// الاتصال بينهما HTTP فعلي عبر خادم الاختبار؛ العمال الخلفيون موقوفون ويُشغَّلون صراحة لتكون النتائج حتمية.
/// </summary>
public sealed class Platform : IAsyncLifetime
{
    public static readonly string PgBase = Environment.GetEnvironmentVariable("TEST_PG") ?? "Host=localhost;Username=miftah;Password=miftah";
    readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    public WebApplicationFactory<Syarah.Sandbox.SandboxDb> Sandbox = null!;
    public WebApplicationFactory<MiftahDb> Miftah = null!;
    public string SandboxCs => $"{PgBase};Database=sbx_t_{suffix}";
    string MiftahCs => $"{PgBase};Database=mfb_t_{suffix}";

    public async Task InitializeAsync()
    {
        await using (var c = new NpgsqlConnection(PgBase + ";Database=postgres"))
        {
            await c.OpenAsync();
            foreach (var n in new[] { "sbx_t_" + suffix, "mfb_t_" + suffix }) await new NpgsqlCommand($"CREATE DATABASE {n}", c).ExecuteNonQueryAsync();
        }
        Sandbox = new WebApplicationFactory<Syarah.Sandbox.SandboxDb>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Sandbox", SandboxCs);
            b.UseSetting("Sandbox:DevEndpoints", "true");
            b.UseSetting("Sandbox:MiftahUrl", "http://miftah");
        });
        _ = Sandbox.Server;
        Miftah = new WebApplicationFactory<MiftahDb>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Miftah", MiftahCs);
            b.UseSetting("Syarah:BaseUrl", "http://sandbox/");
            b.UseSetting("Workers:Enabled", "false");
            b.UseSetting("Ai:Fake", "true");
            b.UseSetting("Auth:ReverifySeconds", "0");
            b.UseSetting("Miftah:DevEndpoints", "true");
            b.ConfigureServices(s => s.AddHttpClient<ISyarahClient, HttpSyarahClient>().ConfigurePrimaryHttpMessageHandler(() => Sandbox.Server.CreateHandler()));
        });
        _ = Miftah.Server;
    }

    public async Task DisposeAsync()
    {
        await Miftah.DisposeAsync(); await Sandbox.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        await using var c = new NpgsqlConnection(PgBase + ";Database=postgres"); await c.OpenAsync();
        foreach (var n in new[] { "sbx_t_" + suffix, "mfb_t_" + suffix }) await new NpgsqlCommand($"DROP DATABASE IF EXISTS {n} WITH (FORCE)", c).ExecuteNonQueryAsync();
    }

    /// <summary>موظف يفتح مفتاح من بوابته: رمز فتح لمرة واحدة من البوابة ← تبادل ← رمز جلسة مفتاح</summary>
    public async Task<HttpClient> Employee(string userId)
    {
        var code = (await (await Sandbox.CreateClient().PostAsJsonAsync("/_test/launch", new { userId })).Json()).S("code");
        var c = Miftah.CreateClient();
        var r = await (await c.PostAsJsonAsync("/api/session/exchange", new { code })).Json();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", r.S("token"));
        c.DefaultRequestHeaders.Add("X-Miftah", "1");
        return c;
    }

    /// <summary>جلسة البوابة الحقيقية (كوكي) لقراءة الأرقام كما يراها الموظف في البوابة</summary>
    public async Task<HttpClient> Portal(string userId)
    {
        var c = Sandbox.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        var r = await c.PostAsync("/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["user"] = userId, ["password"] = "Syarah@2026" }));
        if (r.StatusCode != HttpStatusCode.Redirect) throw new Exception("portal login failed " + r.StatusCode);
        return c;
    }

    public async Task<HttpClient> Staff(string id)
    {
        var c = Miftah.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        c.DefaultRequestHeaders.Add("X-Miftah", "1");
        await (await c.PostAsJsonAsync("/api/admin/test-login", new { id })).Json();
        return c;
    }

    public Task Fault(string route, string mode, int count = 1) => Sandbox.CreateClient().PostAsJsonAsync("/_test/faults", new { route, mode, count });
    public Task ClearFaults() => Sandbox.CreateClient().PostAsJsonAsync("/_test/faults", new { route = "", mode = "", count = 0, clear = true });

    public async Task<JsonElement> RunWorkers() => await (await Miftah.CreateClient().PostAsync("/api/test/run-workers", null)).Json();

    /// <summary>يتجاوز مهلة إعادة المحاولة (بدل الانتظار الفعلي) ثم يشغّل العمال</summary>
    public async Task SkipBackoff()
    {
        await Mft(db => db.Database.ExecuteSqlRawAsync("UPDATE \"ImportRows\" SET \"NextAttemptAt\" = NULL; UPDATE \"Steps\" SET \"NextAttemptAt\" = NULL;"));
    }

    public async Task<T> Mft<T>(Func<MiftahDb, Task<T>> f) { using var s = Miftah.Services.CreateScope(); return await f(s.ServiceProvider.GetRequiredService<MiftahDb>()); }
    public async Task Mft(Func<MiftahDb, Task> f) { using var s = Miftah.Services.CreateScope(); await f(s.ServiceProvider.GetRequiredService<MiftahDb>()); }

    /// <summary>قراءة مباشرة من قاعدة سيارة آب (مسار مستقل عن الواجهتين)</summary>
    public async Task<object?> SbxScalar(string sql, params object[] args)
    {
        await using var c = new NpgsqlConnection(SandboxCs); await c.OpenAsync();
        var cmd = new NpgsqlCommand(sql, c);
        for (var i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue("p" + i, args[i]);
        return await cmd.ExecuteScalarAsync();
    }
    /// <summary>صف واحد من قاعدة سيارة آب كنصوص (null إن لم يوجد)</summary>
    public async Task<string?[]?> SbxRow(string sql)
    {
        await using var c = new NpgsqlConnection(SandboxCs); await c.OpenAsync();
        await using var rd = await new NpgsqlCommand(sql, c).ExecuteReaderAsync();
        if (!await rd.ReadAsync()) return null;
        return Enumerable.Range(0, rd.FieldCount).Select(i => rd.IsDBNull(i) ? null : Convert.ToString(rd.GetValue(i), System.Globalization.CultureInfo.InvariantCulture)).ToArray();
    }
    public async Task SbxExec(string sql, params object[] args) => await SbxScalar(sql, args);

    public IConfiguration Config => Miftah.Services.GetRequiredService<IConfiguration>();
}

public static class Http
{
    public static async Task<JsonElement> Json(this HttpResponseMessage r, int? expect = 200)
    {
        var t = await r.Content.ReadAsStringAsync();
        if (expect is not null && (int)r.StatusCode != expect) throw new Exception($"{r.RequestMessage?.Method} {r.RequestMessage?.RequestUri} → {(int)r.StatusCode}: {t}");
        return string.IsNullOrEmpty(t) ? default : JsonSerializer.Deserialize<JsonElement>(t);
    }
    public static Task<HttpResponseMessage> Post(this HttpClient c, string url, object? body = null) => c.PostAsJsonAsync(url, body ?? new { });
    public static async Task<JsonElement> Chat(this HttpClient c, string? text = null, string? action = null) => await (await c.Post("/api/chat", new { text, action })).Json();
    public static async Task<JsonElement> Upload(this HttpClient c, string requestId, byte[] xlsx, string? branchId = null, string name = "vehicles.xlsx", int expect = 200)
    {
        using var content = new MultipartFormDataContent();
        content.Add(new ByteArrayContent(xlsx), "file", name);
        content.Add(new StringContent(requestId), "requestId");
        if (branchId is not null) content.Add(new StringContent(branchId), "branchId");
        return await (await c.PostAsync("/api/imports", content)).Json(expect);
    }
    public static string S(this JsonElement e, string p) => e.GetProperty(p).ToString();
    public static decimal D(this JsonElement e, string p) => e.GetProperty(p).GetDecimal();
    public static JsonElement P(this JsonElement e, string path) { foreach (var k in path.Split('.')) e = e.GetProperty(k); return e; }
    public static int Code(this HttpResponseMessage r) => (int)r.StatusCode;
}

public record Veh(string Plate, string Fuel = "91", string? Code = null, string? Vin = null, string Type = "خصوصي",
    string Days = "الأحد, الإثنين, الثلاثاء, الأربعاء, الخميس", string Consumption = "مجموعة", string? Manufacturer = null, string? Model = null, string? DriverName = null, string? InternalNo = null);

public static class Xlsx
{
    static int seq;
    /// <summary>رقم هيكل فريد بصيغة صحيحة (17 حرفًا بلا I/O/Q)</summary>
    public static string NewVin() => ("MFT" + Guid.NewGuid().ToString("N").ToUpperInvariant())[..17];

    /// <summary>
    /// ملف مركبات كما يعبّيه العميل: نموذج سيارة آب الرسمي نفسه (Assets/vehicles-import-template.xlsx) مع الصف النموذجي SAMPLE،
    /// والمركبات من الصف 3. اللوحة تُكتب «أ ب د 1234» وتُوزّع على خانات الرقم والحروف.
    /// </summary>
    public static byte[] Vehicles(params Veh[] rows)
    {
        using var wb = new ClosedXML.Excel.XLWorkbook(MiftahBiz.Api.Services.VehicleTemplate.TemplatePath);
        var ws = wb.Worksheet("Vehicles");
        var col = MiftahBiz.Api.Services.VehicleTemplate.Columns.Select((c, i) => (c.Key, i + 1)).ToDictionary(x => x.Key, x => x.Item2);
        for (var i = 0; i < rows.Length; i++)
        {
            var r = rows[i]; var row = i + 3;
            var parts = r.Plate.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var letters = parts.Where(p => !p.All(char.IsDigit)).Concat(Enumerable.Repeat("-", 3)).Take(3).ToArray();
            void Set(string k, string? v) { if (v is not null) ws.Cell(row, col[k]).Value = v; }
            Set("code", r.Code ?? $"T-{Interlocked.Increment(ref seq):0000}");
            Set("plateNumber", parts.FirstOrDefault(p => p.All(char.IsDigit)) ?? "");
            Set("l1", letters[0]); Set("l2", letters[1]); Set("l3", letters[2]);
            Set("vehicleType", r.Type); Set("fuel", r.Fuel); Set("workDays", r.Days); Set("consumption", r.Consumption);
            Set("vin", r.Vin ?? NewVin()); Set("manufacturer", r.Manufacturer); Set("model", r.Model); Set("internalNo", r.InternalNo);
            if (r.DriverName is not null)
            {
                Set("driverName", r.DriverName); Set("driverLicense", "1234567890"); Set("driverUser", "driver_" + i); Set("driverEmail", $"d{i}@example.com");
                Set("driverPassword", "Secret#Pass123"); Set("driverCc", "+966"); Set("driverPhone", "512345678");
            }
        }
        using var ms = new MemoryStream(); wb.SaveAs(ms); return ms.ToArray();
    }
}

/// <summary>ساعة اختبار لتشغيل الجداول عند موعدها بدل الانتظار</summary>
public sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now = now;
    public override DateTimeOffset GetUtcNow() => Now;
}
