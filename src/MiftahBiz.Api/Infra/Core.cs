using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MiftahBiz.Api.Data;

namespace MiftahBiz.Api.Infra;

/// <summary>خطأ موجّه للعميل برمز ورسالة عربية</summary>
public class AppError(int status, string code, string message, object? details = null) : Exception(message)
{
    public int Status { get; } = status; public string Code { get; } = code; public object? Details { get; } = details;
}

public static class Ids
{
    const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    public static string Short(string prefix, int len = 6) => prefix + new string(RandomNumberGenerator.GetBytes(len).Select(b => Alphabet[b % Alphabet.Length]).ToArray());
    public static string Token() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    public static string Sha256(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
    public static string MaskEmail(string? e) => string.IsNullOrEmpty(e) || !e.Contains('@') ? "" : e[0] + "•••@" + e.Split('@')[1];
    public static string MaskPhone(string? p) => string.IsNullOrEmpty(p) || p.Length < 7 ? "" : p[..4] + new string('•', p.Length - 7) + p[^3..];
    public static string Mask(string channel, string address) => channel == "email" ? MaskEmail(address) : MaskPhone(address);
}

/// <summary>توقيت الرياض ثابت UTC+3 (لا توقيت صيفي)</summary>
public static class Riyadh
{
    public static readonly TimeSpan Offset = TimeSpan.FromHours(3);
    public static DateTimeOffset Now(TimeProvider? tp = null) => (tp ?? TimeProvider.System).GetUtcNow().ToOffset(Offset);
    public static DateOnly Today(TimeProvider? tp = null) => DateOnly.FromDateTime(Now(tp).DateTime);
    public static DateTimeOffset At(DateOnly d, TimeOnly t) => new DateTimeOffset(d.ToDateTime(t), Offset).ToUniversalTime();
    public static string Fmt(DateTimeOffset t) => t.ToOffset(Offset).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    public static string D(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

public static class Json
{
    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    public static string S(object? o) => JsonSerializer.Serialize(o, Web);
    public static T? D<T>(string? s) => string.IsNullOrEmpty(s) ? default : JsonSerializer.Deserialize<T>(s, Web);
    public static JsonElement? E(string? s) => string.IsNullOrEmpty(s) ? null : JsonSerializer.Deserialize<JsonElement>(s);
}

public static class Money
{
    public static string Sar(decimal v) => v.ToString("#,0.00", CultureInfo.InvariantCulture);
    public static string N(decimal v) => v.ToString("#,0.##", CultureInfo.InvariantCulture);
}

/// <summary>مفاتيح التشغيل ولوحة الطوارئ: إيقاف ميزة، الصيانة، مزود الذكاء الأساسي، سقف التكلفة العام، إعدادات النماذج</summary>
public class Controls(MiftahDb db)
{
    public static readonly string[] Features = ["statement", "reports", "vehicles", "vehicle_photo", "drivers", "transfers", "ai", "sending", "scheduler"];
    public static readonly Dictionary<string, string> FeatureNames = new()
    {
        ["statement"] = "كشف الحساب", ["reports"] = "تقارير الاستهلاك", ["vehicles"] = "إضافة المركبات", ["vehicle_photo"] = "قراءة صور الاستمارات", ["drivers"] = "إضافة السائقين", ["transfers"] = "تعديل الرصيد (التوزيع بين الفروع)",
        ["ai"] = "فهم الرسائل بالذكاء الاصطناعي", ["sending"] = "إرسال الإيميل وواتساب", ["scheduler"] = "تشغيل التقارير المجدولة"
    };
    public async Task<bool> FeatureAsync(string f, CancellationToken ct = default) =>
        (await db.Controls.AsNoTracking().FirstOrDefaultAsync(x => x.Key == "feature." + f, ct))?.Value != "off";
    public async Task<string?> GetAsync(string key, CancellationToken ct = default) => (await db.Controls.AsNoTracking().FirstOrDefaultAsync(x => x.Key == key, ct))?.Value;
    public async Task SetAsync(string key, string value, string? reason, string by, CancellationToken ct = default)
    {
        var c = await db.Controls.FindAsync([key], ct);
        if (c is null) db.Controls.Add(c = new ControlFlag { Key = key });
        c.Value = value; c.Reason = reason; c.UpdatedBy = by; c.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
    }
    public async Task<(bool On, string Message)> MaintenanceAsync(CancellationToken ct = default)
    {
        var v = await GetAsync("maintenance", ct);
        return (v is not null && v != "off", v is not null && v != "off" ? v : "");
    }
    public async Task<AiSettings> AiAsync(IConfiguration cfg, CancellationToken ct = default) =>
        Json.D<AiSettings>(await GetAsync("ai.settings", ct)) ?? AiSettings.FromConfig(cfg);
}

/// <summary>إعدادات النماذج القابلة للتعديل من لوحة الأدمن. الأسعار بالدولار لكل مليون رمز، وتُحوّل للريال</summary>
public record AiSettings
{
    public string Primary { get; init; } = "anthropic";
    public string OpenAiModel { get; init; } = "gpt-5-mini";
    public string AnthropicModel { get; init; } = "claude-opus-5-5";
    public int TimeoutSeconds { get; init; } = 8;
    public bool AllowFallback { get; init; } = true;
    public decimal MaxCostPerRequestSar { get; init; } = 0.5m;
    public decimal GlobalMonthlyCapSar { get; init; } = 1500m;
    public decimal UsdToSar { get; init; } = 3.75m;
    public Dictionary<string, decimal[]> PricesUsdPerMTok { get; init; } = new()
    {
        ["claude-opus-5-5"] = [4m, 20m], ["claude-sonnet-5-5"] = [2m, 10m], ["claude-haiku-5-5"] = [0.10m, 0.50m],
        ["gpt-5-mini"] = [0.25m, 2.00m], ["gpt-5"] = [1.25m, 10m]
    };
    public static AiSettings FromConfig(IConfiguration cfg) => new()
    {
        Primary = cfg["Ai:Primary"] ?? "anthropic",
        OpenAiModel = cfg["Ai:OpenAI:Model"] ?? "gpt-5-mini",
        AnthropicModel = cfg["Ai:Anthropic:Model"] ?? "claude-opus-5-5",
        TimeoutSeconds = cfg.GetValue("Ai:TimeoutSeconds", 8),
    };
    public decimal CostSar(string model, int inTok, int outTok)
    {
        if (!PricesUsdPerMTok.TryGetValue(model, out var p) || p.Length < 2) return 0;
        return Math.Round((inTok * p[0] + outTok * p[1]) / 1_000_000m * UsdToSar, 6);
    }
}

public class AuditLog(MiftahDb db)
{
    public async Task WriteAsync(string actor, string? role, string action, string? target, string? companyId = null, string? reason = null, string result = "ok", string? detail = null, CancellationToken ct = default)
    {
        db.Audit.Add(new AuditEntry { At = DateTimeOffset.UtcNow, Actor = actor, Role = role, Action = action, Target = target, CompanyId = companyId, Reason = reason, Result = result, Detail = detail });
        await db.SaveChangesAsync(ct);
    }
}
