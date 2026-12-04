// بيئة سيارة آب التجريبية لمشروع «مفتاح للشركات»:
//  ١) واجهة الشركات البرمجية v1 (عقد docs/SYARAH_INTEGRATION.md) التي يستدعيها خادم مفتاح بمفتاح ربط.
//  ٢) نسخة مبسطة من بوابة الشركات (دخول، الرئيسية، كشف الحساب، المركبات) مركّب فيها مفتاح كما سيُركّب في البوابة الحقيقية.
// عند توفر بيئة سيارة آب الحقيقية يتغير في مفتاح Syarah__BaseUrl و Syarah__ApiKey فقط.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Syarah.Sandbox;

var builder = WebApplication.CreateBuilder(args);
SandboxDb.Schema = builder.Configuration["Sandbox:Schema"];
builder.Services.AddDbContext<SandboxDb>(o => o.UseNpgsql(builder.Configuration.GetConnectionString("Sandbox")
    ?? "Host=localhost;Database=syarah_sandbox;Username=miftah;Password=miftah"));
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(o => { o.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto; o.KnownIPNetworks.Clear(); o.KnownProxies.Clear(); });
var app = builder.Build();
app.UseForwardedHeaders();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<SandboxDb>();
    if (SandboxDb.Schema is { } schema)
    {
        await db.Database.ExecuteSqlRawAsync($"CREATE SCHEMA IF NOT EXISTS \"{schema}\"");
        var exists = await db.Database.SqlQueryRaw<int>($"SELECT count(*)::int AS \"Value\" FROM information_schema.tables WHERE table_schema = '{schema}'").SingleAsync();
        if (exists == 0) await Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Storage.IRelationalDatabaseCreator>(db.Database).CreateTablesAsync();
    }
    else
    {
        // قاعدة المحاكي بيانات اختبار فقط: إن كانت بمخطط أقدم (بلا حقول نموذج المركبات) تُعاد من الصفر
        // (أو بلا جداول خدمات البوابة الأخرى) تُعاد من الصفر
        if (await db.Database.CanConnectAsync() && await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM information_schema.tables WHERE table_name = 'Vehicles'").SingleAsync() > 0
            && (await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM information_schema.columns WHERE table_name = 'Vehicles' AND column_name = 'GroupId'").SingleAsync() == 0
                || await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM information_schema.tables WHERE table_name = 'Tickets'").SingleAsync() == 0))
            await db.Database.EnsureDeletedAsync();
        await db.Database.EnsureCreatedAsync();
    }
    await Seed.RunAsync(db);
    await PortalData.SeedAsync(db);
}

var cfg = app.Configuration;
var apiKey = cfg["Sandbox:ApiKey"] ?? "sandbox-test-key";
var allowDev = cfg.GetValue("Sandbox:DevEndpoints", true);
var secret = cfg["Sandbox:Secret"] ?? "sandbox-portal-secret";
var miftahUrl = (cfg["Sandbox:MiftahUrl"] ?? "http://localhost:5080").TrimEnd('/');

app.MapGet("/health", () => Results.Ok(new { ok = true, service = "syarah-sandbox" }));

// ======================= الواجهة البرمجية v1 =======================
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/v1"))
    {
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(ctx.Request.Headers["X-Api-Key"].ToString()), Encoding.UTF8.GetBytes(apiKey)))
        {
            ctx.Response.StatusCode = 401;
            await ctx.Response.WriteAsJsonAsync(new { code = "UNAUTHORIZED", message = "مفتاح الربط غير صحيح" });
            return;
        }
        if (allowDev && Faults.Consume(ctx.Request.Method + " " + ctx.Request.Path.Value, out var mode))
        {
            if (mode == "after_commit")
            {
                // «نُفّذ ثم ضاع الرد»: العملية تُحفظ فعلًا ثم نعيد 503 — لإثبات أن مفتاح يتحقق قبل الإعادة
                var original = ctx.Response.Body; using var sink = new MemoryStream(); ctx.Response.Body = sink;
                await next();
                ctx.Response.Body = original; ctx.Response.Clear(); ctx.Response.StatusCode = 503;
                await ctx.Response.WriteAsJsonAsync(new { code = "UNAVAILABLE", message = "انقطع الاتصال بعد التنفيذ (محاكاة)" });
                return;
            }
            if (mode == "slow") { await Task.Delay(TimeSpan.FromSeconds(20), ctx.RequestAborted); }
            ctx.Response.StatusCode = 503; await ctx.Response.WriteAsJsonAsync(new { code = "UNAVAILABLE", message = "الخدمة غير متاحة مؤقتًا (محاكاة)" }); return;
        }
    }
    await next();
});

var v1 = app.MapGroup("/v1");

// ---------- الجلسة: رمز فتح لمرة واحدة تصدره البوابة، يستبدله خادم مفتاح بهوية المستخدم وصلاحياته ----------
v1.MapPost("/sessions/exchange", async (ExchangeBody body, SandboxDb db) =>
{
    var lc = await db.LaunchCodes.FirstOrDefaultAsync(x => x.Code == body.Code);
    if (lc is null || lc.Used || lc.ExpiresAt < DateTimeOffset.UtcNow) return Results.Json(new { code = "INVALID_CODE", message = "رمز الدخول غير صالح أو منتهي" }, statusCode: 401);
    lc.Used = true; await db.SaveChangesAsync();
    return Results.Ok(await Ctx.OfAsync(db, lc.UserId));
});
v1.MapGet("/users/{uid}/context", async (string uid, SandboxDb db) =>
{
    var c = await Ctx.OfAsync(db, uid);
    return c is null ? Results.Json(new { code = "USER_INACTIVE", message = "المستخدم غير نشط" }, statusCode: 403) : Results.Ok(c);
});

v1.MapGet("/companies/{cid}/branches", async (string cid, SandboxDb db) =>
    Results.Ok(await db.Branches.Where(b => b.CompanyId == cid).OrderBy(b => b.Id).Select(b => new { b.Id, b.Name, b.City }).ToListAsync()));

// ---------- كشف الحساب ----------
v1.MapGet("/companies/{cid}/statement", async (string cid, DateOnly from, DateOnly to, string? branchId, HttpRequest req, SandboxDb db) =>
{
    var (err, scope) = await Guard.CheckAsync(db, req, cid, Perm.StatementView, branchId);
    if (err is not null) return err;
    if (to < from || to.DayNumber - from.DayNumber > 366) return Rule("INVALID_PERIOD", "الفترة غير صالحة (حد أقصى سنة)");
    return Results.Ok(await Statements.BuildAsync(db, cid, from, to, scope));
});

// ---------- الاستهلاك ----------
v1.MapGet("/companies/{cid}/consumption", async (string cid, DateOnly from, DateOnly to, string? branchId, string? vehicleId, string? plate, HttpRequest req, SandboxDb db) =>
{
    Vehicle? veh = null;
    if (!string.IsNullOrEmpty(vehicleId) || !string.IsNullOrWhiteSpace(plate))
    {
        var (e0, userScope) = await Guard.CheckAsync(db, req, cid, Perm.ReportsView, null); // الشركة والصلاحية أولًا
        if (e0 is not null) return e0;
        var all = await db.Vehicles.Where(v => v.CompanyId == cid).ToListAsync();
        if (!string.IsNullOrEmpty(vehicleId)) veh = all.FirstOrDefault(v => v.Id == vehicleId);
        else
        {
            // اللوحة كما يكتبها العميل: بالحروف والأرقام، أو الأرقام فقط. البحث ضمن فروع المستخدم فقط
            var key = Plates.Fold(plate!); var digits = new string(key.Where(char.IsDigit).ToArray());
            var mine = all.Where(v => userScope is null || userScope.Contains(v.BranchId)).ToList();
            var hits = mine.Where(v => Plates.Fold(v.PlateDisplay) == key).ToList();
            if (hits.Count == 0 && digits.Length > 0 && digits.Length == key.Length) hits = mine.Where(v => v.PlateNumber == digits).ToList();
            if (hits.Count > 1) return Results.Json(new { code = "VEHICLE_AMBIGUOUS", message = $"أكثر من مركبة بالرقم {digits}", candidates = hits.Select(v => v.PlateDisplay) }, statusCode: 409);
            veh = hits.FirstOrDefault();
        }
        if (veh is null) return Results.Json(new { code = "VEHICLE_NOT_FOUND", message = "ما فيه مركبة بهذه اللوحة ضمن فروعك" }, statusCode: 404);
        branchId = veh.BranchId; // صلاحية تقرير المركبة = صلاحية فرعها
    }
    var (err, scope) = await Guard.CheckAsync(db, req, cid, Perm.ReportsView, branchId);
    if (err is not null) return err;
    if (to < from) return Rule("INVALID_PERIOD", "الفترة غير صالحة");
    return Results.Ok(await Statements.ConsumptionAsync(db, cid, from, to, scope, veh));
});

// ---------- المركبات ----------
v1.MapGet("/companies/{cid}/vehicles", async (string cid, string? branchId, HttpRequest req, SandboxDb db) =>
{
    var (err, scope) = await Guard.CheckAsync(db, req, cid, Perm.VehiclesView, branchId, allowAllForScoped: true);
    if (err is not null) return err;
    var q = db.Vehicles.Where(v => v.CompanyId == cid);
    if (scope is not null) q = q.Where(v => scope.Contains(v.BranchId));
    return Results.Ok(await q.OrderBy(v => v.BranchId).ThenBy(v => v.Id).Select(v => new { v.Id, v.BranchId, v.Plate, v.PlateDisplay, v.FuelType, v.Status, v.Code, v.Vin, v.InternalNo, v.VehicleType, v.CreatedAt }).ToListAsync());
});
v1.MapPost("/companies/{cid}/vehicles", async (string cid, CreateVehicle body, HttpRequest req, SandboxDb db) =>
{
    var (err, _) = await Guard.CheckAsync(db, req, cid, Perm.VehiclesCreate, body.BranchId);
    if (err is not null) return err;
    return await Idem.RunAsync(db, req, cid, "create_vehicle", body, async () =>
    {
        // نفس قواعد «الدليل» في نموذج استيراد المركبات
        var letters = body.PlateLetters ?? [];
        if (string.IsNullOrWhiteSpace(body.Code)) return (422, new { code = "INVALID_CODE", message = "رمز المركبة مطلوب" });
        if (!System.Text.RegularExpressions.Regex.IsMatch(body.PlateNumber ?? "", @"^\d{1,4}$") || letters.Length != 3 || letters.All(l => l == "-")) return (422, new { code = "INVALID_PLATE", message = "رقم اللوحة غير صالح" });
        if (!new[] { "gasoline91", "gasoline95", "gasoline98", "diesel" }.Contains(body.FuelType)) return (422, new { code = "INVALID_FUEL", message = "نوع الوقود غير معروف" });
        if (!new[] { "group", "trip", "custom_group" }.Contains(body.ConsumptionMethod)) return (422, new { code = "INVALID_CONSUMPTION", message = "طريقة الاستهلاك غير معروفة" });
        if (body.WorkDays is not { Length: > 0 } || body.WorkDays.Any(d => d is < 1 or > 7)) return (422, new { code = "INVALID_DAYS", message = "أيام العمل غير صالحة" });
        if (!System.Text.RegularExpressions.Regex.IsMatch(body.Vin ?? "", "^[A-HJ-NPR-Z0-9]{17}$")) return (422, new { code = "INVALID_VIN", message = "رقم الهيكل غير صالح" });
        if (!await db.Branches.AnyAsync(b => b.Id == body.BranchId && b.CompanyId == cid)) return (422, new { code = "INVALID_BRANCH", message = "الفرع غير موجود" });
        var plate = Plates.Normalize(string.Concat(letters.Where(l => l != "-")) + body.PlateNumber);
        var dup = await db.Vehicles.FirstOrDefaultAsync(v => v.CompanyId == cid && v.Plate == plate);
        if (dup is not null) return (409, new { code = "VEHICLE_EXISTS", message = "اللوحة مستخدمة لمركبة أخرى", vehicleId = dup.Id });
        if (await db.Vehicles.AnyAsync(v => v.Vin == body.Vin)) return (409, new { code = "VIN_EXISTS", message = "رقم الهيكل مستخدم مسبقًا" });
        if (await db.Vehicles.AnyAsync(v => v.CompanyId == cid && v.BranchId == body.BranchId && v.Code == body.Code)) return (409, new { code = "CODE_EXISTS", message = "رمز المركبة مستخدم في هذا الفرع" });
        if (body.InternalNo is { Length: > 0 } && await db.Vehicles.AnyAsync(v => v.CompanyId == cid && v.InternalNo == body.InternalNo)) return (409, new { code = "INTERNAL_NO_EXISTS", message = "الرقم الداخلي مستخدم مسبقًا" });
        var v = new Vehicle
        {
            Id = "V-" + (6000 + await db.Vehicles.CountAsync() + 1) + RandomNumberGenerator.GetInt32(10, 99), CompanyId = cid, BranchId = body.BranchId, Plate = plate, PlateDisplay = body.PlateDisplay.Trim(),
            FuelType = body.FuelType, Make = string.Join(" ", new[] { body.Manufacturer, body.Model }.Where(x => !string.IsNullOrEmpty(x))) is { Length: > 0 } mk ? mk : null,
            CreatedAt = DateTimeOffset.UtcNow, CreatedBy = req.Headers["X-Acting-User"], Source = "miftah",
            Code = body.Code.Trim(), NameAr = body.NameAr, NameEn = body.NameEn, PlateNumber = body.PlateNumber!, PlateLetters = string.Join(",", letters), VehicleType = body.VehicleType,
            WorkDays = string.Join(",", body.WorkDays), ConsumptionMethod = body.ConsumptionMethod, ManufacturerId = body.ManufacturerId, ModelId = body.ModelId, Color = body.Color,
            Vin = body.Vin!, InternalNo = body.InternalNo, Year = body.Year, TankCapacity = body.TankCapacity, ConsumptionRate = body.ConsumptionRate, Odometer = body.Odometer, QrEnabled = body.QrEnabled
        };
        db.Vehicles.Add(v);
        await db.SaveChangesAsync();
        return (201, new { vehicleId = v.Id, plate = v.Plate, branchId = v.BranchId, status = v.Status });
    });
});

// ---------- نتيجة عملية سابقة بمفتاح منع التكرار (للتحقق بعد انقطاع الرد) ----------
v1.MapGet("/companies/{cid}/operations/{key}", async (string cid, string key, SandboxDb db) =>
{
    var op = await db.Operations.FirstOrDefaultAsync(o => o.Key == cid + ":" + key);
    return op is null ? Results.Ok(new { found = false })
        : Results.Ok(new { found = true, status = op.Status, operationRef = op.OperationRef, kind = op.Kind, response = JsonSerializer.Deserialize<JsonElement>(op.ResponseJson), at = op.At });
});

// ---------- المستلمون المعتمدون والقنوات المفعلة ----------
v1.MapGet("/companies/{cid}/recipients", async (string cid, SandboxDb db) =>
{
    var co = await db.Companies.FindAsync(cid);
    if (co is null) return Results.NotFound();
    var list = await db.Recipients.Where(r => r.CompanyId == cid).OrderBy(r => r.Id).Select(r => new { r.Id, r.Name, r.Channel, r.Address, r.Verified, r.UserId }).ToListAsync();
    return Results.Ok(new { channels = new { email = co.EmailEnabled, whatsapp = co.WhatsappEnabled }, recipients = list });
});

// ---------- المحافظ وتوزيع الرصيد (مرحلة التوسع) ----------
v1.MapGet("/companies/{cid}/wallets", async (string cid, HttpRequest req, SandboxDb db) =>
{
    var (err, scope) = await Guard.CheckAsync(db, req, cid, Perm.WalletView, null, allowAllForScoped: true);
    if (err is not null) return err;
    return Results.Ok(await Statements.WalletsAsync(db, cid, scope));
});
v1.MapPost("/companies/{cid}/transfers", async (string cid, TransferBody body, HttpRequest req, SandboxDb db) =>
{
    var (err, scope) = await Guard.CheckAsync(db, req, cid, Perm.BalanceTransfer, null, allowAllForScoped: true);
    if (err is not null) return err;
    return await Idem.RunAsync(db, req, cid, "transfer", body, async () =>
    {
        if (body.Amount <= 0) return (422, new { code = "INVALID_AMOUNT", message = "المبلغ غير صالح" });
        if (body.From == body.To) return (422, new { code = "SAME_WALLET", message = "المصدر والوجهة متطابقان" });
        foreach (var w in new[] { body.From, body.To })
            if (w != "main" && !await db.Branches.AnyAsync(b => b.Id == w && b.CompanyId == cid)) return (422, new { code = "INVALID_WALLET", message = "المحفظة غير موجودة" });
        if (scope is not null && (!scope.Contains(body.From) || !scope.Contains(body.To))) return (403, new { code = "OUT_OF_SCOPE", message = "خارج نطاق صلاحيتك" });
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var bal = await Statements.BalanceAsync(db, cid, body.From);
        if (bal < body.Amount) return (422, new { code = "INSUFFICIENT_BALANCE", message = "الرصيد غير كافٍ", balance = bal });
        var r = "TR-" + RandomNumberGenerator.GetInt32(100000, 999999);
        var now = DateTimeOffset.UtcNow;
        db.Txns.Add(new Txn { CompanyId = cid, BranchId = body.From == "main" ? null : body.From, Kind = "transfer_out", At = now, Amount = body.Amount, Ref = r, Description = "توزيع رصيد إلى " + body.To });
        db.Txns.Add(new Txn { CompanyId = cid, BranchId = body.To == "main" ? null : body.To, Kind = "transfer_in", At = now, Amount = body.Amount, Ref = r, Description = "استلام رصيد من " + body.From });
        await db.SaveChangesAsync(); await tx.CommitAsync();
        return (201, new { transferId = r, fromBalanceAfter = await Statements.BalanceAsync(db, cid, body.From), toBalanceAfter = await Statements.BalanceAsync(db, cid, body.To) });
    });
});

PortalData.Map(v1);

// ---------- أدوات بيئة الاختبار فقط ----------
if (allowDev)
{
    app.MapPost("/_test/faults", (FaultBody b) => { if (b.Clear) Faults.Clear(); else Faults.Set(b.Route, b.Mode, b.Count); return Results.Ok(new { ok = true }); });
    app.MapPost("/_test/launch", async (LaunchBody b, SandboxDb db) => Results.Ok(new { code = await Portal.NewLaunchCodeAsync(db, b.UserId) }));
}

static IResult Rule(string code, string message) => Results.Json(new { code, message }, statusCode: 422);

// ======================= بوابة الشركات (نسخة الاختبار) =======================
app.UseStaticFiles();
string? CurrentUser(HttpContext ctx)
{
    var c = ctx.Request.Cookies["sbx"];
    if (c is null || !c.Contains('.')) return null;
    var (uid, sig) = (c[..c.LastIndexOf('.')], c[(c.LastIndexOf('.') + 1)..]);
    return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Portal.Sign(secret, uid)), Encoding.UTF8.GetBytes(sig)) ? uid : null;
}
app.MapGet("/login", async (SandboxDb db, string? next) => Results.Content(Portal.LoginPage(await db.Users.Where(u => u.Active).OrderBy(u => u.Id).ToListAsync(), await db.Companies.ToDictionaryAsync(c => c.Id, c => c.Name), next == "bot"), "text/html; charset=utf-8"));
app.MapPost("/login", async (HttpContext ctx, SandboxDb db, string? next) =>
{
    var f = await ctx.Request.ReadFormAsync();
    var u = await db.Users.FirstOrDefaultAsync(x => x.Id == f["user"].ToString() || x.Email == f["user"].ToString());
    if (u is null || !u.Active || u.PasswordHash != Pw.Hash(f["password"].ToString())) return Results.Redirect(next == "bot" ? "/login?next=bot&e=1" : "/login?e=1");
    ctx.Response.Cookies.Append("sbx", u.Id + "." + Portal.Sign(secret, u.Id), new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = ctx.Request.IsHttps });
    return Results.Redirect(next == "bot" ? "/bot" : "/");
});
app.MapPost("/logout", (HttpContext ctx) => { ctx.Response.Cookies.Delete("sbx"); return Results.Redirect("/login"); });
// البوت مباشرة: مفتاح بملء الشاشة بجلسة البوابة نفسها (الصلاحيات والشركة من الحساب المسجّل)
app.MapGet("/bot", async (HttpContext ctx, SandboxDb db) =>
{
    var uid = CurrentUser(ctx); var u = uid is null ? null : await db.Users.FindAsync(uid);
    if (u is null) return Results.Redirect("/login?next=bot");
    return Results.Content(Portal.BotPage((await db.Companies.FindAsync(u.CompanyId))!), "text/html; charset=utf-8");
});

async Task<IResult> Page(HttpContext ctx, SandboxDb db, string active, Func<PortalUser, Company, Task<string>> body)
{
    var uid = CurrentUser(ctx);
    var u = uid is null ? null : await db.Users.FindAsync(uid);
    if (u is null) return Results.Redirect("/login");
    var co = (await db.Companies.FindAsync(u.CompanyId))!;
    return Results.Content(Portal.Layout(u, co, active, await body(u, co), miftahUrl), "text/html; charset=utf-8");
}
app.MapGet("/", (HttpContext ctx, SandboxDb db) => Page(ctx, db, "home", async (u, co) => Portal.Home(u, co, await Statements.WalletsAsync(db, co.Id, u.Scope()))));
app.MapGet("/statement", (HttpContext ctx, SandboxDb db, DateOnly? from, DateOnly? to, string? branch) => Page(ctx, db, "statement", async (u, co) =>
{
    var t = to ?? Riyadh.Today(); var f = from ?? new DateOnly(t.Year, t.Month, 1);
    var scope = u.Scope();
    if (!u.Perms().Contains(Perm.StatementView)) return "<div class='card'><p>لا تملك صلاحية عرض كشف الحساب.</p></div>";
    if (!string.IsNullOrEmpty(branch) && scope is not null && !scope.Contains(branch)) branch = null;
    var s = await PortalLedger.StatementAsync(db, co.Id, f, t, string.IsNullOrEmpty(branch) ? scope : [branch]);
    var branches = await db.Branches.Where(b => b.CompanyId == co.Id && (scope == null || scope.Contains(b.Id))).ToListAsync();
    return Portal.StatementPage(f, t, branch, branches, s, scope is null);
}));
app.MapGet("/vehicles", (HttpContext ctx, SandboxDb db) => Page(ctx, db, "vehicles", async (u, co) =>
{
    var scope = u.Scope();
    var list = await db.Vehicles.Where(v => v.CompanyId == co.Id && (scope == null || scope.Contains(v.BranchId))).OrderByDescending(v => v.CreatedAt).ToListAsync();
    var names = await db.Branches.Where(b => b.CompanyId == co.Id).ToDictionaryAsync(b => b.Id, b => b.Name);
    return Portal.VehiclesPage(list, names);
}));
// حساب البوابة للكشف بصيغة JSON — مرجع المطابقة في الاختبارات (منطق منفصل عن واجهة v1)
app.MapGet("/portal/api/statement", async (HttpContext ctx, SandboxDb db, DateOnly from, DateOnly to, string? branch) =>
{
    var uid = CurrentUser(ctx); var u = uid is null ? null : await db.Users.FindAsync(uid);
    if (u is null) return Results.Unauthorized();
    var scope = u.Scope();
    if (!string.IsNullOrEmpty(branch) && scope is not null && !scope.Contains(branch)) return Results.Forbid();
    return Results.Ok(await PortalLedger.StatementAsync(db, u.CompanyId, from, to, string.IsNullOrEmpty(branch) ? scope : [branch]));
});
// زر «مفتاح» في البوابة: رمز فتح لمرة واحدة صالح دقيقتين للمستخدم الحالي
app.MapPost("/portal/miftah/launch", async (HttpContext ctx, SandboxDb db) =>
{
    var uid = CurrentUser(ctx);
    if (uid is null) return Results.Unauthorized();
    var code = await Portal.NewLaunchCodeAsync(db, uid);
    return Results.Ok(new { url = $"{miftahUrl}/app/?code={Uri.EscapeDataString(code)}" });
});

app.Run();

public partial class Program;

public record ExchangeBody(string Code);
public record CreateVehicle(string BranchId, string Code, string? NameAr, string? NameEn, string? PlateNumber, string[]? PlateLetters, string PlateDisplay,
    string VehicleType, string FuelType, int[]? WorkDays, string ConsumptionMethod, int? ManufacturerId, string? Manufacturer, int? ModelId, string? Model,
    string? Color, string? Vin, string? InternalNo, int? Year, decimal? TankCapacity, decimal? ConsumptionRate, long? Odometer, bool QrEnabled);
public record TransferBody(string From, string To, decimal Amount);
public record FaultBody(string Route, string Mode, int Count, bool Clear = false);
public record LaunchBody(string UserId);

public static class Ctx
{
    public static async Task<object?> OfAsync(SandboxDb db, string uid)
    {
        var u = await db.Users.FindAsync(uid);
        if (u is null || !u.Active) return null;
        var co = await db.Companies.FindAsync(u.CompanyId);
        var branches = await db.Branches.Where(b => b.CompanyId == u.CompanyId).OrderBy(b => b.Id).Select(b => new { b.Id, b.Name, b.City }).ToListAsync();
        var scope = u.Scope();
        return new
        {
            user = new { id = u.Id, name = u.Name, role = u.Role, email = u.Email },
            company = new { id = co!.Id, name = co.Name },
            permissions = u.Perms(),
            branchScope = scope,
            branches = scope is null ? branches : branches.Where(b => scope.Contains(b.Id)).ToList()
        };
    }
}

/// <summary>تحقق سيارة آب نفسها من نطاق المستخدم المنفّذ (X-Acting-User) — طبقة ثانية بعد تحقق مفتاح</summary>
public static class Guard
{
    public static async Task<(IResult? err, string[]? scope)> CheckAsync(SandboxDb db, HttpRequest req, string cid, string? perm, string? branchId, bool allowAllForScoped = false)
    {
        var uid = req.Headers["X-Acting-User"].ToString();
        var u = string.IsNullOrEmpty(uid) ? null : await db.Users.FindAsync(uid);
        if (u is null || !u.Active) return (Results.Json(new { code = "NO_ACTING_USER", message = "المستخدم المنفّذ غير معروف" }, statusCode: 403), null);
        if (u.CompanyId != cid) return (Results.Json(new { code = "OUT_OF_SCOPE", message = "خارج نطاق شركتك" }, statusCode: 403), null);
        if (perm is not null && !u.Perms().Contains(perm)) return (Results.Json(new { code = "FORBIDDEN", message = "لا تملك الصلاحية" }, statusCode: 403), null);
        var scope = u.Scope();
        if (!string.IsNullOrEmpty(branchId) && branchId != "main")
        {
            if (scope is not null && !scope.Contains(branchId)) return (Results.Json(new { code = "OUT_OF_SCOPE", message = "الفرع خارج نطاق صلاحيتك" }, statusCode: 403), null);
            return (null, [branchId]);
        }
        if (branchId == "main") return scope is null ? (null, ["main"]) : (Results.Json(new { code = "OUT_OF_SCOPE", message = "المحفظة الرئيسية خارج نطاقك" }, statusCode: 403), null);
        return (null, scope);
    }
}

public static class Idem
{
    public static async Task<IResult> RunAsync(SandboxDb db, HttpRequest req, string cid, string kind, object body, Func<Task<(int status, object response)>> run)
    {
        var key = req.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(key) || key.Length > 120) return Results.Json(new { code = "IDEMPOTENCY_KEY_REQUIRED", message = "مفتاح منع التكرار مطلوب" }, statusCode: 400);
        var full = cid + ":" + key;
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(body)));
        var prev = await db.Operations.FirstOrDefaultAsync(o => o.Key == full);
        if (prev is not null)
        {
            if (prev.RequestHash != hash) return Results.Json(new { code = "IDEMPOTENCY_CONFLICT", message = "المفتاح استُخدم لطلب مختلف" }, statusCode: 409);
            req.HttpContext.Response.Headers["Idempotent-Replay"] = "true";
            return Results.Text(prev.ResponseJson, "application/json", statusCode: prev.Status);
        }
        var (status, response) = await run();
        var opRef = "OP-" + RandomNumberGenerator.GetInt32(10000000, 99999999);
        var json = JsonSerializer.Serialize(new Dictionary<string, object> { ["operationRef"] = opRef, ["result"] = response }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        if (status < 500)
        {
            db.ChangeTracker.Clear();
            db.Operations.Add(new Operation { Key = full, CompanyId = cid, Kind = kind, RequestHash = hash, Status = status, ResponseJson = json, OperationRef = opRef, At = DateTimeOffset.UtcNow });
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();
                var p = await db.Operations.FirstAsync(o => o.Key == full);
                return Results.Text(p.ResponseJson, "application/json", statusCode: p.Status);
            }
        }
        return Results.Text(json, "application/json", statusCode: status);
    }
}

public static class Statements
{
    static IQueryable<Txn> Scoped(SandboxDb db, string cid, string[]? scope)
    {
        var q = db.Txns.Where(t => t.CompanyId == cid);
        if (scope is null) return q.Where(t => t.Kind != "transfer_in" && t.Kind != "transfer_out"); // مستوى الشركة: التوزيع الداخلي لا يغيّر الرصيد
        var main = scope.Contains("main");
        var brs = scope.Where(s => s != "main").ToArray();
        return q.Where(t => (t.BranchId == null && main) || (t.BranchId != null && brs.Contains(t.BranchId)));
    }
    static decimal Signed(Txn t) => Txn.CreditKinds.Contains(t.Kind) ? t.Amount : -t.Amount;

    public static async Task<object> BuildAsync(SandboxDb db, string cid, DateOnly from, DateOnly to, string[]? scope)
    {
        var f = Riyadh.StartOf(from); var tEnd = Riyadh.StartOf(to.AddDays(1));
        var q = Scoped(db, cid, scope);
        var before = await q.Where(t => t.At < f).Select(t => new { t.Kind, t.Amount }).ToListAsync();
        var opening = before.Sum(t => Txn.CreditKinds.Contains(t.Kind) ? t.Amount : -t.Amount);
        var lines = await q.Where(t => t.At >= f && t.At < tEnd).OrderBy(t => t.At).ThenBy(t => t.Id).ToListAsync();
        var vehicles = await db.Vehicles.Where(v => v.CompanyId == cid).ToDictionaryAsync(v => v.Id, v => v.PlateDisplay);
        var credits = lines.Where(t => Txn.CreditKinds.Contains(t.Kind)).Sum(t => t.Amount);
        var debits = lines.Where(t => !Txn.CreditKinds.Contains(t.Kind)).Sum(t => t.Amount);
        var running = opening;
        var outLines = lines.Select(t => { running += Signed(t); return new { t.Ref, at = t.At, t.Kind, t.BranchId, vehicle = t.VehicleId is null ? null : vehicles.GetValueOrDefault(t.VehicleId), t.Description, t.Station, liters = t.Liters, credit = Txn.CreditKinds.Contains(t.Kind) ? t.Amount : 0, debit = Txn.CreditKinds.Contains(t.Kind) ? 0 : t.Amount, balance = running }; }).ToList();
        return new
        {
            statementRef = $"ST-{cid}-{from:yyyyMMdd}-{to:yyyyMMdd}-{(scope is null ? "ALL" : string.Join("_", scope))}",
            companyId = cid, from, to, scope = scope ?? Array.Empty<string>(), currency = "SAR",
            openingBalance = opening, totalCredits = credits, totalDebits = debits, closingBalance = opening + credits - debits,
            count = lines.Count, liters = lines.Where(t => t.Kind == "fuel").Sum(t => t.Liters), lines = outLines, generatedAt = DateTimeOffset.UtcNow
        };
    }

    public static async Task<object> ConsumptionAsync(SandboxDb db, string cid, DateOnly from, DateOnly to, string[]? scope, Vehicle? veh = null)
    {
        var f = Riyadh.StartOf(from); var tEnd = Riyadh.StartOf(to.AddDays(1));
        var q = db.Txns.Where(t => t.CompanyId == cid && t.Kind == "fuel" && t.At >= f && t.At < tEnd);
        if (scope is not null) q = q.Where(t => t.BranchId != null && scope.Contains(t.BranchId));
        if (veh is not null) q = q.Where(t => t.VehicleId == veh.Id);
        var rows = await q.OrderBy(t => t.At).ThenBy(t => t.Id).Select(t => new { t.Ref, t.At, t.BranchId, t.VehicleId, t.Station, t.Amount, t.Liters }).ToListAsync();
        var branches = await db.Branches.Where(b => b.CompanyId == cid).ToDictionaryAsync(b => b.Id, b => b.Name);
        var vehicles = await db.Vehicles.Where(v => v.CompanyId == cid).ToDictionaryAsync(v => v.Id);
        var byBranch = rows.GroupBy(r => r.BranchId!).Select(g => new { branchId = g.Key, name = branches.GetValueOrDefault(g.Key), amount = g.Sum(x => x.Amount), liters = g.Sum(x => x.Liters), count = g.Count() }).OrderByDescending(x => x.amount).ToList();
        var byVehicle = rows.GroupBy(r => r.VehicleId!).Select(g => { var v = vehicles.GetValueOrDefault(g.Key); return new { branchId = v?.BranchId, vehicleId = g.Key, name = v?.Code, plate = v?.PlateDisplay, amount = g.Sum(x => x.Amount), liters = g.Sum(x => x.Liters), count = g.Count() }; })
            .OrderByDescending(x => x.liters).ThenBy(x => x.vehicleId).ToList();
        return new
        {
            companyId = cid, from, to, scope = scope ?? Array.Empty<string>(), currency = "SAR",
            totalAmount = rows.Sum(r => r.Amount), totalLiters = rows.Sum(r => r.Liters), fillCount = rows.Count,
            topBranch = byBranch.FirstOrDefault(), topVehicle = byVehicle.FirstOrDefault(), byBranch, byVehicle,
            vehicle = veh is null ? null : new { veh.Id, veh.BranchId, branchName = branches.GetValueOrDefault(veh.BranchId), veh.Plate, veh.PlateDisplay, veh.Code, veh.FuelType, veh.VehicleType, veh.Status },
            fills = veh is null ? null : rows.Select(r => new { r.Ref, at = r.At, r.Station, r.Liters, r.Amount }).ToList(),
            generatedAt = DateTimeOffset.UtcNow
        };
    }

    public static async Task<decimal> BalanceAsync(SandboxDb db, string cid, string wallet)
    {
        var q = db.Txns.Where(t => t.CompanyId == cid);
        q = wallet == "main" ? q.Where(t => t.BranchId == null) : q.Where(t => t.BranchId == wallet);
        var rows = await q.Select(t => new { t.Kind, t.Amount }).ToListAsync();
        return rows.Sum(t => Txn.CreditKinds.Contains(t.Kind) ? t.Amount : -t.Amount);
    }
    public static async Task<object> WalletsAsync(SandboxDb db, string cid, string[]? scope)
    {
        var branches = await db.Branches.Where(b => b.CompanyId == cid && (scope == null || scope.Contains(b.Id))).OrderBy(b => b.Id).ToListAsync();
        var list = new List<object>();
        if (scope is null) list.Add(new { id = "main", name = "المحفظة الرئيسية", balance = await BalanceAsync(db, cid, "main") });
        foreach (var b in branches) list.Add(new { id = b.Id, name = b.Name, balance = await BalanceAsync(db, cid, b.Id) });
        return list;
    }
}

/// <summary>حساب البوابة للكشف بالـ SQL مباشرة — مسار مستقل عن الواجهة البرمجية لاستخدامه كمرجع مطابقة</summary>
public static class PortalLedger
{
    public record Summary(decimal OpeningBalance, decimal TotalCredits, decimal TotalDebits, decimal ClosingBalance, int Count, decimal Liters, List<Line> Lines);
    public record Line(string Ref, DateTimeOffset At, string Description, decimal Credit, decimal Debit);
    public static async Task<Summary> StatementAsync(SandboxDb db, string cid, DateOnly from, DateOnly to, string[]? scope)
    {
        var f = Riyadh.StartOf(from); var tEnd = Riyadh.StartOf(to.AddDays(1));
        var schema = SandboxDb.Schema is null ? "" : $"\"{SandboxDb.Schema}\".";
        var cond = scope is null ? "\"Kind\" NOT IN ('transfer_in','transfer_out')" : "(\"BranchId\" = ANY({1}) OR (\"BranchId\" IS NULL AND 'main' = ANY({1})))";
        string sign = "CASE WHEN \"Kind\" IN ('topup','refund','transfer_in') THEN \"Amount\" ELSE -\"Amount\" END";
        var opening = await db.Database.SqlQueryRaw<decimal>($"SELECT COALESCE(SUM({sign}),0) AS \"Value\" FROM {schema}\"Txns\" WHERE \"CompanyId\" = {{0}} AND {cond} AND \"At\" < {{2}}", cid, scope ?? [], f).SingleAsync();
        var lines = await db.Database.SqlQueryRaw<Line>($"SELECT \"Ref\", \"At\", \"Description\", CASE WHEN \"Kind\" IN ('topup','refund','transfer_in') THEN \"Amount\" ELSE 0 END AS \"Credit\", CASE WHEN \"Kind\" IN ('topup','refund','transfer_in') THEN 0 ELSE \"Amount\" END AS \"Debit\" FROM {schema}\"Txns\" WHERE \"CompanyId\" = {{0}} AND {cond} AND \"At\" >= {{2}} AND \"At\" < {{3}} ORDER BY \"At\", \"Id\"", cid, scope ?? [], f, tEnd).ToListAsync();
        var liters = await db.Database.SqlQueryRaw<decimal>($"SELECT COALESCE(SUM(\"Liters\"),0) AS \"Value\" FROM {schema}\"Txns\" WHERE \"CompanyId\" = {{0}} AND {cond} AND \"Kind\"='fuel' AND \"At\" >= {{2}} AND \"At\" < {{3}}", cid, scope ?? [], f, tEnd).SingleAsync();
        var cr = lines.Sum(l => l.Credit); var dr = lines.Sum(l => l.Debit);
        return new Summary(opening, cr, dr, opening + cr - dr, lines.Count, liters, lines);
    }
}
