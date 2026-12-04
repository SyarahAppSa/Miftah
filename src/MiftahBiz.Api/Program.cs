using Microsoft.AspNetCore.DataProtection;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using MiftahBiz.Api.Admin;
using MiftahBiz.Api.Assist;
using MiftahBiz.Api.Auth;
using MiftahBiz.Api.Data;
using MiftahBiz.Api.Infra;
using MiftahBiz.Api.Services;
using MiftahBiz.Api.Syarah;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;
var testEnv = cfg.GetValue("Miftah:TestEnvironment", true);
// أدوات المطور (دخول أدمن بلا مفتاح، /api/test/*) — للتشغيل المحلي والاختبارات فقط، مغلقة افتراضيًا حتى في خادم الاختبار المستضاف
var devEndpoints = testEnv && cfg.GetValue("Miftah:DevEndpoints", false);
if (!testEnv && (string.IsNullOrEmpty(cfg["Syarah:ApiKey"]) || string.IsNullOrEmpty(cfg["Admin:Keys:ADM-1"])))
    throw new InvalidOperationException("Production requires Syarah:ApiKey and Admin:Keys:* from the environment secrets");

var cs = cfg.GetConnectionString("Miftah") ?? "Host=localhost;Database=miftah_biz;Username=miftah;Password=miftah";
builder.Services.AddDbContext<MiftahDb>(o => o.UseNpgsql(cs));
builder.Services.AddDataProtection().SetApplicationName("miftah-biz").PersistKeysToDbContext<MiftahDb>();
builder.Services.AddHttpClient<ISyarahClient, HttpSyarahClient>(h =>
{
    h.BaseAddress = new Uri((cfg["Syarah:BaseUrl"] ?? "http://localhost:5081").TrimEnd('/') + "/");
    h.DefaultRequestHeaders.Add("X-Api-Key", cfg["Syarah:ApiKey"] ?? "sandbox-test-key");
    h.Timeout = TimeSpan.FromSeconds(cfg.GetValue("Syarah:TimeoutSeconds", 15));
});
builder.Services.AddHttpClient("whatsapp", h => h.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddSingleton(TimeProvider.System);
if (testEnv && cfg.GetValue("Ai:Fake", false))
{
    builder.Services.AddSingleton<IAiProvider>(sp => new FakeProvider("anthropic", cfg));
    builder.Services.AddSingleton<IAiProvider>(sp => new FakeProvider("openai", cfg));
}
else
{
    builder.Services.AddSingleton<IAiProvider, AnthropicProvider>();
    builder.Services.AddSingleton<IAiProvider, OpenAiProvider>();
}
builder.Services.AddSingleton<AiRouter>();
builder.Services.AddSingleton<TestInboxChannel>();
builder.Services.AddSingleton<SmtpChannel>();
builder.Services.AddSingleton<WhatsAppChannel>();
builder.Services.AddSingleton<MessageRouter>();
builder.Services.AddScoped<Outbox>();
builder.Services.AddScoped<Controls>();
builder.Services.AddScoped<AuditLog>();
builder.Services.AddScoped<SessionService>();
builder.Services.AddScoped<Requests>();
builder.Services.AddScoped<StatementService>();
builder.Services.AddScoped<ReportService>();
builder.Services.AddScoped<ImportService>();
builder.Services.AddScoped<TransferService>();
builder.Services.AddScoped<DriverService>();
builder.Services.AddScoped<ChatService>();
builder.Services.AddScoped<AdminService>();
if (cfg.GetValue("Workers:Enabled", true))
{
    builder.Services.AddHostedService<OutboxWorker>();
    builder.Services.AddHostedService<ReportScheduler>();
    builder.Services.AddHostedService<Executor>();
    builder.Services.AddHostedService<HealthMonitor>();
}

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.Name = "mfa"; o.Cookie.HttpOnly = true; o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = cfg.GetValue("Miftah:SecureCookies", false) ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
    o.ExpireTimeSpan = TimeSpan.FromHours(8); o.SlidingExpiration = false;
    o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
});
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("chat", c => RateLimitPartition.GetFixedWindowLimiter(c.Request.Headers.Authorization.ToString() is { Length: > 0 } a ? a : c.Connection.RemoteIpAddress?.ToString() ?? "x", _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("photo", c => RateLimitPartition.GetFixedWindowLimiter(c.Request.Headers.Authorization.ToString() is { Length: > 0 } a ? a : c.Connection.RemoteIpAddress?.ToString() ?? "x", _ => new FixedWindowRateLimiterOptions { PermitLimit = 40, Window = TimeSpan.FromMinutes(10) }));
    o.AddPolicy("login", c => RateLimitPartition.GetFixedWindowLimiter(c.Connection.RemoteIpAddress?.ToString() ?? "x", _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(10) }));
});
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
builder.Services.Configure<ForwardedHeadersOptions>(o => { o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto; o.KnownIPNetworks.Clear(); o.KnownProxies.Clear(); });

var app = builder.Build();

if (cfg.GetValue("Miftah:MigrateOnStart", true))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<MiftahDb>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<AdminService>().SeedAsync(default);
}

var portalOrigins = cfg["Miftah:PortalOrigins"] ?? "http://localhost:5081 http://127.0.0.1:5081";
app.UseForwardedHeaders();
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    var p = ctx.Request.Path;
    h["X-Content-Type-Options"] = "nosniff"; h["Referrer-Policy"] = "same-origin";
    var frame = p.StartsWithSegments("/app") ? portalOrigins : "'none'";
    h["Content-Security-Policy"] = $"default-src 'self'; img-src 'self' data: blob:; style-src 'self' 'unsafe-inline'; script-src 'self'; connect-src 'self'; frame-ancestors {frame}; base-uri 'self'; form-action 'self'";
    if (p.Value == "/embed.js" || p.StartsWithSegments("/fonts") || p.StartsWithSegments("/brand")) { h["Access-Control-Allow-Origin"] = "*"; h["Cache-Control"] = "public, max-age=300"; }
    if (p.StartsWithSegments("/api")) h["Cache-Control"] = "no-store";
    try { await next(); }
    catch (AppError e)
    {
        ctx.Response.StatusCode = e.Status;
        await ctx.Response.WriteAsJsonAsync(new { error = new { code = e.Code, message = e.Message, details = e.Details } });
    }
    catch (SyarahRuleException e)
    {
        ctx.Response.StatusCode = e.Status == 403 ? 403 : 422;
        await ctx.Response.WriteAsJsonAsync(new { error = new { code = e.Code, message = e.Message } });
    }
    catch (SyarahUnavailableException e)
    {
        ctx.Response.StatusCode = 503;
        await ctx.Response.WriteAsJsonAsync(new { error = new { code = "syarah_unavailable", message = e.Message + ". حاول بعد قليل." } });
    }
    catch (BadHttpRequestException)
    {
        ctx.Response.StatusCode = 400;
        await ctx.Response.WriteAsJsonAsync(new { error = new { code = "bad_request", message = "طلب غير صالح" } });
    }
});
// حماية CSRF لبوابة الأدمن (كوكي): ترويسة مخصصة على كل تعديل
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/api/admin") && !HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.Headers["X-Miftah"] != "1")
        throw new AppError(403, "csrf", "طلب غير مسموح");
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.Use(async (ctx, next) =>
{
    var p = ctx.Request.Path;
    if (p.StartsWithSegments("/api") && !p.StartsWithSegments("/api/admin") && !p.StartsWithSegments("/api/session") && !HttpMethods.IsGet(ctx.Request.Method))
    {
        var (on, msg) = await ctx.RequestServices.GetRequiredService<Controls>().MaintenanceAsync(ctx.RequestAborted);
        if (on) throw new AppError(503, "maintenance", msg);
    }
    await next();
});

app.MapGet("/health", async (MiftahDb db, CancellationToken ct) => Results.Ok(new { ok = await db.Database.CanConnectAsync(ct), service = "miftah-business" }));
app.MapGet("/app/", (IWebHostEnvironment env) => Results.File(Path.Combine(env.WebRootPath, "app", "index.html"), "text/html; charset=utf-8"));
app.MapGet("/admin", () => Results.Redirect("/admin.html"));
app.MapGet("/", () => Results.Redirect(cfg["Miftah:BotUrl"] is { Length: > 0 } bot ? bot : "/admin.html"));

// ======================= واجهة العميل (داخل البوابة) =======================
static async Task<UserCtx> U(HttpContext ctx)
{
    var auth = ctx.Request.Headers.Authorization.ToString();
    var token = auth.StartsWith("Bearer ") ? auth[7..] : null;
    return await ctx.RequestServices.GetRequiredService<SessionService>().ResolveAsync(token, ctx.RequestAborted)
        ?? throw new AppError(401, "session_expired", "انتهت الجلسة. أعد فتح مفتاح من البوابة.");
}
static object Me(UserCtx u) => new
{
    user = new { id = u.UserId, name = u.S.UserName, role = u.S.Role }, company = new { id = u.CompanyId, name = u.S.CompanyName },
    assistantName = $"مفتاح | {u.S.CompanyName}", permissions = u.Perms, branches = u.Branches, branchScope = u.Scope,
    pilot = u.Company.PilotEnabled, services = u.Company.Services.Split(','),
    // خدمات مفتاح الخمس: متاحة إن كانت مفعّلة للشركة وتشملها صلاحية الموظف في سيارة آب
    menu = new[]
    {
        new { key = "statement", ok = u.Company.Has("statement") && u.Can(Perm.StatementView) },
        new { key = "report", ok = u.Company.Has("reports") && u.Can(Perm.ReportsView) },
        new { key = "vehicles", ok = u.Company.Has("vehicles") && u.Can(Perm.VehiclesCreate) },
        new { key = "driver", ok = u.Company.Has("drivers") && u.Can(DriverService.Perm) },
        new { key = "transfer", ok = u.Company.Has("transfers") && u.Can(Perm.BalanceTransfer) },
    }
};

var api = app.MapGroup("/api");
api.MapPost("/session/exchange", async (ExchangeBody b, SessionService s, MiftahDb db, CancellationToken ct) =>
{
    var (token, sess, company) = await s.ExchangeAsync(b.Code ?? "", ct);
    var u = new UserCtx { S = sess, Company = company };
    return Results.Ok(new { token, expiresAt = sess.ExpiresAt, me = Me(u) });
}).RequireRateLimiting("login");
api.MapGet("/me", async (HttpContext ctx, CancellationToken ct) => Results.Ok(Me(await U(ctx))));

api.MapPost("/chat", async (HttpContext ctx, ChatInput body, ChatService chat, CancellationToken ct) =>
    Results.Ok(await chat.HandleAsync(await U(ctx), body, ct))).RequireRateLimiting("chat");

api.MapPost("/statement", async (HttpContext ctx, PeriodBody b, Requests rq, StatementService svc, CancellationToken ct) =>
{
    var u = await U(ctx);
    if (!u.Company.PilotEnabled) throw new AppError(403, "pilot_off", "مفتاح غير مفعّل لشركتك.");
    var r = await rq.NewAsync(u, "statement", "button", null, "button", ct);
    return Results.Ok(await svc.RunAsync(u, r, b.From, b.To, b.Branch, null, ct));
});
api.MapGet("/statement.xlsx", async (HttpContext ctx, DateOnly from, DateOnly to, string? branch, StatementService svc, AuditLog audit, CancellationToken ct) =>
{
    var u = await U(ctx);
    var (bytes, name) = await svc.ExcelAsync(u, from, to, branch, ct);
    await audit.WriteAsync(u.UserId, "customer", "statement.download", $"{from}..{to} {branch ?? "all"}", u.CompanyId, ct: ct);
    return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name);
});
api.MapPost("/drivers/preview", async (HttpContext ctx, DriverBody b, Requests rq, DriverService svc, CancellationToken ct) =>
{
    var u = await U(ctx);
    if (!u.Company.PilotEnabled) throw new AppError(403, "pilot_off", "مفتاح غير مفعّل لشركتك.");
    Request r;
    if (b.RequestId is { } rid && (r = await rq.GetOwnAsync(u, rid, ct)).Kind == "driver_add" && r.Status == "preview") { }
    else r = await rq.NewAsync(u, "driver_add", "button", null, "button", ct);
    return Results.Ok(await svc.PreviewAsync(u, r, new DriverService.DriverInput(b.Name, b.Phone, b.BranchId, b.Plate), ct));
});
api.MapGet("/report.xlsx", async (HttpContext ctx, DateOnly? from, DateOnly? to, string? branch, string? plate, ReportService svc, AuditLog audit, CancellationToken ct) =>
{
    var u = await U(ctx);
    var (bytes, name) = await svc.ExcelAsync(u, from, to, branch, plate, ct);
    await audit.WriteAsync(u.UserId, "customer", "report.download", $"{from}..{to} {plate ?? branch ?? "all"}", u.CompanyId, ct: ct);
    return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name);
});
api.MapPost("/reports/now", async (HttpContext ctx, PeriodBody b, Requests rq, ReportService svc, CancellationToken ct) =>
{
    var u = await U(ctx);
    if (!u.Company.PilotEnabled) throw new AppError(403, "pilot_off", "مفتاح غير مفعّل لشركتك.");
    var r = await rq.NewAsync(u, "report_now", "button", null, "button", ct);
    return Results.Ok(await svc.NowAsync(u, r, b.From, b.To, b.Branch == "vehicle" ? null : b.Branch, null, ct, b.Plate));
});
api.MapPost("/reports/{id:guid}/send", async (HttpContext ctx, Guid id, SendBody b, Requests rq, ReportService svc, CancellationToken ct) =>
{
    var u = await U(ctx);
    return Results.Ok(await svc.SendNowAsync(u, await rq.GetOwnAsync(u, id, ct), b.RecipientIds ?? [], b.Channel ?? "email", ct));
});
api.MapGet("/schedules/form", async (HttpContext ctx, ReportService svc, CancellationToken ct) => Results.Ok(await svc.FormAsync(await U(ctx), null, ct)));
api.MapPost("/schedules/preview", async (HttpContext ctx, SchedulePreviewBody b, Requests rq, ReportService svc, MiftahDb db, CancellationToken ct) =>
{
    var u = await U(ctx);
    if (!u.Company.PilotEnabled) throw new AppError(403, "pilot_off", "مفتاح غير مفعّل لشركتك.");
    Request r;
    if (b.RequestId is { } rid && (r = await rq.GetOwnAsync(u, rid, ct)).Kind == "report_schedule" && r.Status is "preview" or "failed") { r.Status = "preview"; r.Error = null; }
    else r = await rq.NewAsync(u, "report_schedule", "button", null, "button", ct);
    return Results.Ok(await svc.PreviewAsync(u, r, b.Input, ct));
});
api.MapGet("/schedules", async (HttpContext ctx, ReportService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(await U(ctx), ct)));
api.MapPatch("/schedules/{id:guid}", async (HttpContext ctx, Guid id, ScheduleUpdateBody b, ReportService svc, CancellationToken ct) =>
    Results.Ok(await svc.UpdateAsync(await U(ctx), id, b.Action, b.Input, ct)));

api.MapGet("/imports/template.xlsx", () => Results.File(ImportService.Template(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "vehicles-import-template.xlsx"));
api.MapGet("/imports/makers", () => Results.Ok(ImportService.Makers()));
api.MapPost("/imports", async (HttpContext ctx, Requests rq, ImportService svc, CancellationToken ct) =>
{
    var u = await U(ctx);
    if (!u.Company.PilotEnabled) throw new AppError(403, "pilot_off", "مفتاح غير مفعّل لشركتك.");
    var form = await ctx.Request.ReadFormAsync(ct);
    var file = form.Files["file"] ?? throw new AppError(400, "no_file", "اختر ملف Excel.");
    Request r;
    if (Guid.TryParse(form["requestId"], out var rid) && (r = await rq.GetOwnAsync(u, rid, ct)).Kind == "vehicles_import" && r.Status == "preview" && r.ParamsJson is null) { }
    else r = await rq.NewAsync(u, "vehicles_import", "button", null, "button", ct);
    return Results.Ok(await svc.UploadAsync(u, r, file, form["branchId"].ToString() is { Length: > 0 } br ? br : null, ct));
}).DisableAntiforgery();
api.MapPost("/imports/manual", async (HttpContext ctx, ManualBody b, Requests rq, ImportService svc, CancellationToken ct) =>
{
    var u = await U(ctx);
    if (!u.Company.PilotEnabled) throw new AppError(403, "pilot_off", "مفتاح غير مفعّل لشركتك.");
    Request r;
    if (b.RequestId is { } rid && (r = await rq.GetOwnAsync(u, rid, ct)).Kind == "vehicles_import" && r.Status == "preview" && r.ParamsJson is null) { }
    else r = await rq.NewAsync(u, "vehicles_import", "button", null, "button", ct);
    return Results.Ok(await svc.ManualAsync(u, r, b.Vehicles ?? [], ct));
});
api.MapPost("/imports/photo", async (HttpContext ctx, Requests rq, ImportService svc, CancellationToken ct) =>
{
    var u = await U(ctx);
    if (!u.Company.PilotEnabled) throw new AppError(403, "pilot_off", "مفتاح غير مفعّل لشركتك.");
    var form = await ctx.Request.ReadFormAsync(ct);
    var file = form.Files["image"] ?? throw new AppError(400, "no_file", "اختر صورة الاستمارة.");
    Request r;
    if (Guid.TryParse(form["requestId"], out var rid) && (r = await rq.GetOwnAsync(u, rid, ct)).Kind == "vehicles_import" && r.Status == "preview" && r.ParamsJson is null) { }
    else r = await rq.NewAsync(u, "vehicles_import", "button", null, "button", ct);
    return Results.Ok(await svc.ReadPhotoAsync(u, r, file, ct));
}).DisableAntiforgery().RequireRateLimiting("photo");
api.MapGet("/imports/{id:guid}", async (HttpContext ctx, Guid id, ImportService svc, CancellationToken ct) => Results.Ok(await svc.ViewAsync(await U(ctx), id, ct)));
api.MapPut("/imports/{id:guid}/branch", async (HttpContext ctx, Guid id, BranchBody b, ImportService svc, CancellationToken ct) =>
    Results.Ok(await svc.SetBranchAsync(await U(ctx), id, b.BranchId, ct)));
api.MapPatch("/imports/{id:guid}/rows/{rowId:long}", async (HttpContext ctx, Guid id, long rowId, Dictionary<string, string?> b, ImportService svc, CancellationToken ct) =>
    Results.Ok(await svc.FixRowAsync(await U(ctx), id, rowId, b, ct)));
api.MapPost("/imports/{id:guid}/confirm", async (HttpContext ctx, Guid id, ImportService svc, CancellationToken ct) => Results.Ok(await svc.ConfirmAsync(await U(ctx), id, ct)));
api.MapPost("/imports/{id:guid}/retry", async (HttpContext ctx, Guid id, ImportService svc, CancellationToken ct) =>
{
    var u = await U(ctx);
    return Results.Ok(await svc.RetryAsync(u, id, u.UserId, ct));
});

api.MapPost("/transfers/preview", async (HttpContext ctx, TransferBody b, Requests rq, TransferService svc, CancellationToken ct) =>
{
    var u = await U(ctx);
    Request r;
    if (b.RequestId is { } rid && (r = await rq.GetOwnAsync(u, rid, ct)).Kind == "transfer" && r.Status == "preview") { }
    else r = await rq.NewAsync(u, "transfer", "button", null, "button", ct);
    return Results.Ok(await svc.PreviewAsync(u, r, new NewTransfer(b.From, b.To, b.Amount), ct));
});

api.MapPost("/requests/{id:guid}/confirm", async (HttpContext ctx, Guid id, Requests rq, ReportService reports, TransferService transfers, DriverService drivers, CancellationToken ct) =>
{
    var u = await U(ctx);
    var r = await rq.GetOwnAsync(u, id, ct);
    return r.Kind switch
    {
        "report_schedule" => Results.Ok(await reports.ConfirmAsync(u, r, ct)),
        "transfer" => Results.Ok(await transfers.ConfirmAsync(u, r, ct)),
        "driver_add" => Results.Ok(await drivers.ConfirmAsync(u, r, ct)),
        _ => throw new AppError(400, "bad_request", "هذا الطلب لا يحتاج اعتمادًا.")
    };
});
api.MapPost("/requests/{id:guid}/cancel", async (HttpContext ctx, Guid id, Requests rq, MiftahDb db, CancellationToken ct) =>
{
    var u = await U(ctx);
    var r = await rq.GetOwnAsync(u, id, ct);
    if (r.Status != "preview") throw new AppError(409, "not_preview", "لا يمكن إلغاء طلب بدأ تنفيذه.");
    r.Status = "cancelled"; r.UpdatedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct);
    return Results.Ok(Requests.View(r));
});
api.MapGet("/requests", async (HttpContext ctx, MiftahDb db, CancellationToken ct) =>
{
    var u = await U(ctx);
    var list = await db.Requests.Where(r => r.CompanyId == u.CompanyId && r.UserId == u.UserId && r.Kind != "chat").OrderByDescending(r => r.CreatedAt).Take(30).ToListAsync(ct);
    return Results.Ok(list.Select(Requests.View));
});
api.MapGet("/requests/{id:guid}", async (HttpContext ctx, Guid id, Requests rq, MiftahDb db, CancellationToken ct) =>
{
    var u = await U(ctx);
    var r = await rq.GetOwnAsync(u, id, ct);
    var batch = await db.ImportBatches.FirstOrDefaultAsync(b => b.RequestId == id, ct);
    return Results.Ok(new { request = Requests.View(r), batchId = batch?.Id, result = Json.E(r.ResultJson) });
});

// ======================= أدوات بيئة الاختبار =======================
if (devEndpoints)
{
    api.MapGet("/test/inbox", async (string? to, MiftahDb db, CancellationToken ct) =>
        Results.Ok(await db.TestInbox.Where(x => to == null || x.To == to).OrderByDescending(x => x.Id).Take(50).ToListAsync(ct)));
    api.MapPost("/test/run-workers", async (IServiceScopeFactory sf, TimeProvider clock, CancellationToken ct) =>
    {
        var a = await Executor.RunOnceAsync(sf, ct); var b = await ReportService.TickAsync(sf, clock, ct); var c = await OutboxWorker.RunOnceAsync(sf, ct);
        await HealthMonitor.RunOnceAsync(sf, ct);
        return Results.Ok(new { executor = a, scheduler = b, outbox = c });
    });
}

// ======================= بوابة الأدمن =======================
static StaffCtx Staff(HttpContext ctx)
{
    if (ctx.User.Identity?.IsAuthenticated != true) throw new AppError(401, "login_required", "سجّل الدخول");
    return new StaffCtx(ctx.User.FindFirstValue("sid")!, ctx.User.FindFirstValue("name")!, ctx.User.FindFirstValue("role")!);
}
static async Task SignIn(HttpContext ctx, Staff s)
{
    var id = new ClaimsIdentity([new("sid", s.Id), new("name", s.Name), new("role", s.Role)], CookieAuthenticationDefaults.AuthenticationScheme);
    await ctx.SignInAsync(new ClaimsPrincipal(id));
}
var adm = app.MapGroup("/api/admin");
adm.MapGet("/config", () => Results.Ok(new { testEnvironment = testEnv, testLogin = devEndpoints }));
adm.MapPost("/login", async (HttpContext ctx, StaffLogin b, MiftahDb db, AuditLog audit, CancellationToken ct) =>
{
    var s = await db.Staff.FirstOrDefaultAsync(x => x.Id == b.Id && x.Active, ct);
    var expected = cfg[$"Admin:Keys:{b.Id}"];
    if (s is null || string.IsNullOrEmpty(expected) || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(Ids.Sha256(b.Key ?? "")), System.Text.Encoding.UTF8.GetBytes(expected.ToLowerInvariant())))
    {
        await audit.WriteAsync(b.Id ?? "?", null, "admin.login", null, result: "denied", ct: ct);
        throw new AppError(401, "bad_login", "بيانات الدخول غير صحيحة");
    }
    await SignIn(ctx, s);
    await audit.WriteAsync(s.Id, s.Role, "admin.login", null, ct: ct);
    return Results.Ok(new { s.Id, s.Name, s.Role });
}).RequireRateLimiting("login");
if (devEndpoints)
    adm.MapPost("/test-login", async (HttpContext ctx, StaffLogin b, MiftahDb db, AuditLog audit, CancellationToken ct) =>
    {
        var s = await db.Staff.FirstOrDefaultAsync(x => x.Id == b.Id, ct) ?? throw new AppError(404, "not_found", "غير موجود");
        await SignIn(ctx, s);
        await audit.WriteAsync(s.Id, s.Role, "admin.login", "test", ct: ct);
        return Results.Ok(new { s.Id, s.Name, s.Role });
    });
adm.MapPost("/logout", async (HttpContext ctx, CancellationToken ct) => { await ctx.SignOutAsync(); return Results.Ok(); });
adm.MapGet("/me", (HttpContext ctx) => { var s = Staff(ctx); return Results.Ok(new { s.Id, s.Name, s.Role }); });
adm.MapGet("/overview", async (HttpContext ctx, int? days, AdminService a, CancellationToken ct) => { Staff(ctx); return Results.Ok(await a.OverviewAsync(DateTimeOffset.UtcNow.AddDays(-(days ?? 14)), ct)); });
adm.MapPatch("/companies/{id}", async (HttpContext ctx, string id, CompanyPatch b, AdminService a, CancellationToken ct) => Results.Ok(await a.UpdateCompanyAsync(Staff(ctx), id, b, ct)));
adm.MapGet("/requests", async (HttpContext ctx, string? status, string? company, string? kind, AdminService a, CancellationToken ct) => Results.Ok(await a.RequestsAsync(Staff(ctx), status, company, kind, ct)));
adm.MapGet("/requests/{id:guid}", async (HttpContext ctx, Guid id, AdminService a, CancellationToken ct) => Results.Ok(await a.RequestDetailAsync(Staff(ctx), id, ct)));
adm.MapPost("/requests/{id:guid}/retry", async (HttpContext ctx, Guid id, ReasonBody b, AdminService a, CancellationToken ct) => Results.Ok(await a.RetryAsync(Staff(ctx), id, b.Reason, ct)));
adm.MapGet("/integrations", async (HttpContext ctx, AdminService a, CancellationToken ct) => { Staff(ctx); return Results.Ok(await a.IntegrationsAsync(ct)); });
adm.MapPost("/integrations/check", async (HttpContext ctx, IServiceScopeFactory sf, AdminService a, CancellationToken ct) => { Staff(ctx); await HealthMonitor.RunOnceAsync(sf, ct); return Results.Ok(await a.IntegrationsAsync(ct)); });
adm.MapGet("/controls", async (HttpContext ctx, AdminService a, CancellationToken ct) => { Staff(ctx); return Results.Ok(await a.ControlsAsync(ct)); });
adm.MapGet("/controls/impact", async (HttpContext ctx, string key, AdminService a, CancellationToken ct) => { Staff(ctx); return Results.Ok(await a.ImpactAsync(key, ct)); });
adm.MapPost("/controls", async (HttpContext ctx, ControlChange b, AdminService a, CancellationToken ct) => Results.Ok(await a.SetControlAsync(Staff(ctx), b, ct)));
adm.MapPut("/ai", async (HttpContext ctx, AiBody b, AdminService a, CancellationToken ct) => Results.Ok(await a.SetAiAsync(Staff(ctx), b.Settings, b.Reason, ct)));
adm.MapGet("/outbox", async (HttpContext ctx, AdminService a, CancellationToken ct) => Results.Ok(await a.OutboxAsync(Staff(ctx), ct)));
adm.MapPost("/outbox/{id:long}", async (HttpContext ctx, long id, OutboxAction b, AdminService a, CancellationToken ct) => Results.Ok(await a.ResolveOutboxAsync(Staff(ctx), id, b.Action, b.Reason, ct)));
adm.MapGet("/audit", async (HttpContext ctx, AdminService a, CancellationToken ct) => Results.Ok(await a.AuditAsync(Staff(ctx), ct)));
if (testEnv)
    adm.MapGet("/test-inbox", async (HttpContext ctx, MiftahDb db, CancellationToken ct) => { var s = Staff(ctx); return Results.Ok((await db.TestInbox.OrderByDescending(x => x.Id).Take(50).ToListAsync(ct)).Select(x => new { x.Id, x.Channel, to = s.IsAdmin ? x.To : Ids.Mask(x.Channel, x.To), x.Subject, body = s.IsAdmin ? x.Body : null, x.At })); });

app.Run();

public partial class Program;
public record ManualBody(Guid? RequestId, List<Dictionary<string, string?>>? Vehicles);
public record BranchBody(string? BranchId);
public record ExchangeBody(string? Code);
public record DriverBody(Guid? RequestId, string? Name, string? Phone, string? BranchId, string? Plate);
public record PeriodBody(DateOnly? From, DateOnly? To, string? Branch, string? Plate = null);
public record SendBody(int[]? RecipientIds, string? Channel);
public record SchedulePreviewBody(Guid? RequestId, ScheduleInput Input);
public record ScheduleUpdateBody(string Action, ScheduleInput? Input);
public record TransferBody(Guid? RequestId, string From, string To, decimal Amount);
public record StaffLogin(string? Id, string? Key);
public record ReasonBody(string Reason);
public record AiBody(AiSettings Settings, string Reason);
public record OutboxAction(string Action, string Reason);
