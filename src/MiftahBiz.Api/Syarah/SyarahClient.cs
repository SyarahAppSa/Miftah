using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MiftahBiz.Api.Infra;

namespace MiftahBiz.Api.Syarah;

/// <summary>انقطاع أو مهلة أو 5xx من سيارة آب: الطلب يبقى محفوظًا ويُستكمل لاحقًا</summary>
public class SyarahUnavailableException(string message) : Exception(message);
/// <summary>رفض من قواعد سيارة آب أو صلاحياتها (4xx) برسالتها</summary>
public class SyarahRuleException(int status, string code, string message, string[]? candidates = null) : Exception(message) { public int Status { get; } = status; public string Code { get; } = code; public string[]? Candidates { get; } = candidates; }

public record Branch(string Id, string Name, string City);
public record SyarahContext(SyarahUser User, SyarahCompany Company, string[] Permissions, string[]? BranchScope, List<Branch> Branches);
public record SyarahUser(string Id, string Name, string Role, string Email);
public record SyarahCompany(string Id, string Name);
public record StatementLine(string Ref, DateTimeOffset At, string Kind, string? BranchId, string? Vehicle, string Description, string? Station, decimal Liters, decimal Credit, decimal Debit, decimal Balance);
public record Statement(string StatementRef, string CompanyId, DateOnly From, DateOnly To, string[] Scope, string Currency, decimal OpeningBalance, decimal TotalCredits, decimal TotalDebits, decimal ClosingBalance, int Count, decimal Liters, List<StatementLine> Lines, DateTimeOffset GeneratedAt);
public record TopItem(string? BranchId, string? VehicleId, string? Name, string? Plate, decimal Amount, decimal Liters, int Count);
public record Consumption(string CompanyId, DateOnly From, DateOnly To, string[] Scope, decimal TotalAmount, decimal TotalLiters, int FillCount, TopItem? TopBranch, TopItem? TopVehicle, List<TopItem> ByBranch, DateTimeOffset GeneratedAt,
    List<TopItem>? ByVehicle = null, VehicleInfo? Vehicle = null, List<Fill>? Fills = null);
/// <summary>المركبة في تقرير مركبة واحدة</summary>
public record VehicleInfo(string Id, string BranchId, string? BranchName, string Plate, string PlateDisplay, string? Code, string FuelType, string? VehicleType, string Status);
public record Fill(string Ref, DateTimeOffset At, string? Station, decimal Liters, decimal Amount);
public record VehicleDto(string Id, string BranchId, string Plate, string PlateDisplay, string FuelType, string Status, string? Code = null, string? Vin = null, string? InternalNo = null, string? VehicleType = null);
/// <summary>إضافة مركبة — نفس حقول نموذج استيراد المركبات في سيارة آب (بلا بيانات السائق)</summary>
public record NewVehicle(string BranchId, string Code, string? NameAr, string? NameEn, string PlateNumber, string[] PlateLetters, string PlateDisplay,
    string VehicleType, string FuelType, int[] WorkDays, string ConsumptionMethod, int? ManufacturerId, string? Manufacturer, int? ModelId, string? Model,
    string? Color, string Vin, string? InternalNo, int? Year, decimal? TankCapacity, decimal? ConsumptionRate, long? Odometer, bool QrEnabled);
public record Recipient(int Id, string Name, string Channel, string Address, bool Verified, string? UserId);
public record RecipientList(Channels Channels, List<Recipient> Recipients);
public record Channels(bool Email, bool Whatsapp);
public record Wallet(string Id, string Name, decimal Balance);
public record NewTransfer(string From, string To, decimal Amount);
/// <summary>نتيجة عملية كتابة بمفتاح منع تكرار</summary>
public record WriteResult(int Status, string? OperationRef, JsonElement Result, bool Replay);
public record OperationLookup(bool Found, int Status, string? OperationRef, JsonElement Response);

public interface ISyarahClient
{
    Task<SyarahContext> ExchangeAsync(string code, CancellationToken ct);
    Task<SyarahContext?> ContextAsync(string userId, CancellationToken ct);
    Task<Statement> StatementAsync(string uid, string cid, DateOnly from, DateOnly to, string? branchId, CancellationToken ct);
    Task<Consumption> ConsumptionAsync(string uid, string cid, DateOnly from, DateOnly to, string? branchId, CancellationToken ct, string? plate = null);
    Task<List<VehicleDto>> VehiclesAsync(string uid, string cid, CancellationToken ct);
    Task<WriteResult> CreateVehicleAsync(string uid, string cid, NewVehicle v, string idempotencyKey, CancellationToken ct);
    Task<OperationLookup> OperationAsync(string cid, string idempotencyKey, CancellationToken ct);
    Task<RecipientList> RecipientsAsync(string cid, CancellationToken ct);
    Task<List<Wallet>> WalletsAsync(string uid, string cid, CancellationToken ct);
    Task<WriteResult> TransferAsync(string uid, string cid, NewTransfer t, string idempotencyKey, CancellationToken ct);
    Task<bool> HealthAsync(CancellationToken ct);
    /// <summary>قراءة من خدمات البوابة الأخرى (مسار تحت /companies/{cid}/) بهوية المستخدم المنفّذ</summary>
    Task<JsonElement> GetJsonAsync(string uid, string cid, string path, IEnumerable<KeyValuePair<string, string?>> query, CancellationToken ct);
    /// <summary>كتابة على خدمات البوابة الأخرى بمفتاح منع تكرار</summary>
    Task<WriteResult> WriteJsonAsync(string uid, string cid, HttpMethod method, string path, object? body, string idempotencyKey, CancellationToken ct);
}

/// <summary>عميل واجهة سيارة آب v1 (docs/SYARAH_API_CONTRACT.md). مفتاح الربط في الترويسة، والمستخدم المنفّذ في X-Acting-User</summary>
public class HttpSyarahClient(HttpClient http) : ISyarahClient
{
    static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);

    async Task<HttpResponseMessage> SendAsync(HttpMethod m, string url, string? uid, object? body, string? idem, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(m, url);
        if (uid is not null) req.Headers.Add("X-Acting-User", uid);
        if (idem is not null) req.Headers.Add("Idempotency-Key", idem);
        if (body is not null) req.Content = JsonContent.Create(body, options: J);
        try
        {
            var res = await http.SendAsync(req, ct);
            if ((int)res.StatusCode >= 500 || res.StatusCode == HttpStatusCode.TooManyRequests)
                throw new SyarahUnavailableException("نظام سيارة آب غير متاح مؤقتًا");
            return res;
        }
        catch (HttpRequestException) { throw new SyarahUnavailableException("تعذر الاتصال بنظام سيارة آب"); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new SyarahUnavailableException("انتهت مهلة الاتصال بنظام سيارة آب"); }
    }
    static async Task<T> ReadAsync<T>(HttpResponseMessage res, CancellationToken ct)
    {
        if (!res.IsSuccessStatusCode) throw await RuleAsync(res, ct);
        return (await res.Content.ReadFromJsonAsync<T>(J, ct))!;
    }
    static async Task<SyarahRuleException> RuleAsync(HttpResponseMessage res, CancellationToken ct)
    {
        try
        {
            var e = await res.Content.ReadFromJsonAsync<JsonElement>(J, ct);
            return new SyarahRuleException((int)res.StatusCode, e.TryGetProperty("code", out var c) ? c.GetString() ?? "ERROR" : "ERROR", e.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "رفض من سيارة آب",
                e.TryGetProperty("candidates", out var cs) && cs.ValueKind == JsonValueKind.Array ? cs.EnumerateArray().Select(x => x.GetString() ?? "").Take(10).ToArray() : null);
        }
        catch { return new SyarahRuleException((int)res.StatusCode, "ERROR", "رفض من سيارة آب"); }
    }
    static string Q(DateOnly d) => Riyadh.D(d);

    public async Task<SyarahContext> ExchangeAsync(string code, CancellationToken ct) =>
        await ReadAsync<SyarahContext>(await SendAsync(HttpMethod.Post, "v1/sessions/exchange", null, new { code }, null, ct), ct);
    public async Task<SyarahContext?> ContextAsync(string userId, CancellationToken ct)
    {
        var res = await SendAsync(HttpMethod.Get, $"v1/users/{Uri.EscapeDataString(userId)}/context", null, null, null, ct);
        return res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound ? null : await ReadAsync<SyarahContext>(res, ct);
    }
    public async Task<Statement> StatementAsync(string uid, string cid, DateOnly from, DateOnly to, string? branchId, CancellationToken ct) =>
        await ReadAsync<Statement>(await SendAsync(HttpMethod.Get, $"v1/companies/{cid}/statement?from={Q(from)}&to={Q(to)}{(branchId is null ? "" : "&branchId=" + Uri.EscapeDataString(branchId))}", uid, null, null, ct), ct);
    public async Task<Consumption> ConsumptionAsync(string uid, string cid, DateOnly from, DateOnly to, string? branchId, CancellationToken ct, string? plate = null) =>
        await ReadAsync<Consumption>(await SendAsync(HttpMethod.Get, $"v1/companies/{cid}/consumption?from={Q(from)}&to={Q(to)}{(branchId is null ? "" : "&branchId=" + Uri.EscapeDataString(branchId))}{(plate is null ? "" : "&plate=" + Uri.EscapeDataString(plate))}", uid, null, null, ct), ct);
    public async Task<List<VehicleDto>> VehiclesAsync(string uid, string cid, CancellationToken ct) =>
        await ReadAsync<List<VehicleDto>>(await SendAsync(HttpMethod.Get, $"v1/companies/{cid}/vehicles", uid, null, null, ct), ct);
    public async Task<WriteResult> CreateVehicleAsync(string uid, string cid, NewVehicle v, string key, CancellationToken ct) =>
        await WriteAsync(await SendAsync(HttpMethod.Post, $"v1/companies/{cid}/vehicles", uid, v, key, ct), ct);
    public async Task<WriteResult> TransferAsync(string uid, string cid, NewTransfer t, string key, CancellationToken ct) =>
        await WriteAsync(await SendAsync(HttpMethod.Post, $"v1/companies/{cid}/transfers", uid, t, key, ct), ct);
    static async Task<WriteResult> WriteAsync(HttpResponseMessage res, CancellationToken ct)
    {
        var e = await res.Content.ReadFromJsonAsync<JsonElement>(J, ct);
        if (e.TryGetProperty("result", out var r))
            return new WriteResult((int)res.StatusCode, e.TryGetProperty("operationRef", out var o) ? o.GetString() : null, r, res.Headers.Contains("Idempotent-Replay"));
        return new WriteResult((int)res.StatusCode, null, e, false);
    }
    public async Task<OperationLookup> OperationAsync(string cid, string key, CancellationToken ct)
    {
        var e = await ReadAsync<JsonElement>(await SendAsync(HttpMethod.Get, $"v1/companies/{cid}/operations/{Uri.EscapeDataString(key)}", null, null, null, ct), ct);
        if (!e.GetProperty("found").GetBoolean()) return new OperationLookup(false, 0, null, default);
        var resp = e.GetProperty("response");
        return new OperationLookup(true, e.GetProperty("status").GetInt32(), e.GetProperty("operationRef").GetString(), resp.TryGetProperty("result", out var r) ? r : resp);
    }
    public async Task<RecipientList> RecipientsAsync(string cid, CancellationToken ct) =>
        await ReadAsync<RecipientList>(await SendAsync(HttpMethod.Get, $"v1/companies/{cid}/recipients", null, null, null, ct), ct);
    public async Task<List<Wallet>> WalletsAsync(string uid, string cid, CancellationToken ct) =>
        await ReadAsync<List<Wallet>>(await SendAsync(HttpMethod.Get, $"v1/companies/{cid}/wallets", uid, null, null, ct), ct);
    public async Task<JsonElement> GetJsonAsync(string uid, string cid, string path, IEnumerable<KeyValuePair<string, string?>> query, CancellationToken ct)
    {
        var qs = string.Join("&", query.Where(x => !string.IsNullOrEmpty(x.Value)).Select(x => x.Key + "=" + Uri.EscapeDataString(x.Value!)));
        return await ReadAsync<JsonElement>(await SendAsync(HttpMethod.Get, $"v1/companies/{cid}/{path}{(qs.Length > 0 ? "?" + qs : "")}", uid, null, null, ct), ct);
    }
    public async Task<WriteResult> WriteJsonAsync(string uid, string cid, HttpMethod method, string path, object? body, string key, CancellationToken ct) =>
        await WriteAsync(await SendAsync(method, $"v1/companies/{cid}/{path}", uid, body, key, ct), ct);
    public async Task<bool> HealthAsync(CancellationToken ct)
    {
        try { return (await http.GetAsync("health", ct)).IsSuccessStatusCode; } catch { return false; }
    }
}
