using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;

namespace Syarah.Sandbox;

// خدمات بوابة الشركات الأخرى (كما في القائمة الجانبية للبوابة): مجموعات الاستهلاك، سجل نقل المركبات، سجل حدود العمليات،
// السائقون، حظر محطة وقود، سجل الرحلات، عمليات الاستهلاك الشهري، فواتير الزكاة، تقرير الكيلومتر، إجمالي الاستهلاك في المحطات،
// معاملات الوقود، المستخدمون، مواقع سيارة آب، المدونات، الدعم، اشتراك الباقة، العروض.
// كلها بيانات اصطناعية بواجهة v1 بنفس قواعد الصلاحية والنطاق. عند الربط الحقيقي تحل محلها واجهات سيارة آب.

public class ConsumptionGroup { public int Id { get; set; } public string CompanyId { get; set; } = ""; public string? BranchId { get; set; } public string Name { get; set; } = ""; public decimal MonthlyLimit { get; set; } }
public class Driver
{
    public string Id { get; set; } = ""; public string CompanyId { get; set; } = ""; public string BranchId { get; set; } = ""; public string Name { get; set; } = "";
    public string Phone { get; set; } = ""; public string? VehicleId { get; set; } public string Status { get; set; } = "active"; public DateTimeOffset CreatedAt { get; set; } public string? Source { get; set; }
}
public class VehicleMove { public int Id { get; set; } public string CompanyId { get; set; } = ""; public string VehicleId { get; set; } = ""; public string FromBranch { get; set; } = ""; public string ToBranch { get; set; } = ""; public DateTimeOffset At { get; set; } public string By { get; set; } = ""; }
public class LimitChange { public int Id { get; set; } public string CompanyId { get; set; } = ""; public string? BranchId { get; set; } public string Target { get; set; } = ""; public string Kind { get; set; } = ""; public decimal OldValue { get; set; } public decimal NewValue { get; set; } public DateTimeOffset At { get; set; } public string By { get; set; } = ""; }
public class Station { public int Id { get; set; } public string Name { get; set; } = ""; public string City { get; set; } = ""; public string Brand { get; set; } = ""; public string Fuels { get; set; } = ""; public string Hours { get; set; } = ""; public string Services { get; set; } = ""; }
public class StationBan { public int Id { get; set; } public string CompanyId { get; set; } = ""; public int StationId { get; set; } public string Reason { get; set; } = ""; public DateTimeOffset At { get; set; } public string By { get; set; } = ""; }
public class Trip { public int Id { get; set; } public string CompanyId { get; set; } = ""; public string BranchId { get; set; } = ""; public string VehicleId { get; set; } = ""; public string? DriverId { get; set; } public DateTimeOffset StartAt { get; set; } public DateTimeOffset EndAt { get; set; } public string FromPlace { get; set; } = ""; public string ToPlace { get; set; } = ""; public decimal Km { get; set; } }
public class SupportTicket { public int Id { get; set; } public string Ref { get; set; } = ""; public string CompanyId { get; set; } = ""; public string UserId { get; set; } = ""; public string Subject { get; set; } = ""; public string Body { get; set; } = ""; public string Status { get; set; } = "open"; public DateTimeOffset At { get; set; } }

public record NewDriver(string? BranchId, string? Name, string? Phone, string? VehicleId);
public record NewBan(int StationId, string? Reason);
public record NewTicket(string? Subject, string? Body);

public static class PortalData
{
    static readonly string[] Cities = ["الرياض", "جدة", "الدمام", "الخبر", "بريدة", "مكة المكرمة"];
    public static readonly (string Name, string City, string Brand)[] StationList =
    [
        ("محطة ساسكو - طريق الملك فهد", "الرياض", "ساسكو"), ("محطة الدريس - التحلية", "جدة", "الدريس"), ("محطة نفط - الحرمين", "جدة", "نفط"),
        ("محطة المحروقات - الخبر", "الخبر", "المحروقات"), ("محطة الدريس - بريدة", "بريدة", "الدريس"), ("محطة ساسكو - العزيزية", "مكة المكرمة", "ساسكو"),
        ("محطة ساسكو - الدائري الشرقي", "الرياض", "ساسكو"), ("محطة نفط - العليا", "الرياض", "نفط"), ("محطة الدريس - الكورنيش", "الدمام", "الدريس"),
        ("محطة المحروقات - السلي", "الرياض", "المحروقات"), ("محطة ساسكو - الصفا", "جدة", "ساسكو"), ("محطة نفط - الشوقية", "مكة المكرمة", "نفط"),
    ];
    static readonly string[] Names = ["عبدالله", "محمد", "سعد", "فيصل", "تركي", "ماجد", "نايف", "سلطان", "بندر", "ياسر", "حمد", "عمر", "علي", "مشعل", "راشد"];
    static readonly string[] Families = ["القحطاني", "الغامدي", "الشمري", "المطيري", "العنزي", "الحربي", "الزهراني", "الدوسري", "السبيعي", "العتيبي"];
    static readonly string[] Places = ["المستودع الرئيسي", "فرع العميل - الملز", "ميناء جدة الإسلامي", "المنطقة الصناعية الثانية", "مركز التوزيع - الدمام", "سوق الجملة", "موقع المشروع - الشمال", "المطار"];

    /// <summary>بيانات خدمات البوابة الأخرى. مولّد مستقل حتى لا يتغير دفتر الحركات والمركبات المبني بالبذرة 42</summary>
    public static async Task SeedAsync(SandboxDb db)
    {
        if (await db.Stations.AnyAsync()) return;
        var rnd = new Random(7);
        var i = 0;
        foreach (var s in StationList)
            db.Stations.Add(new Station { Id = ++i, Name = s.Name, City = s.City, Brand = s.Brand, Fuels = "بنزين 91، بنزين 95" + (i % 3 == 0 ? "، ديزل" : "، ديزل، بنزين 98"), Hours = i % 4 == 0 ? "6 ص - 12 م" : "24 ساعة", Services = i % 2 == 0 ? "مغسلة، بقالة" : "بقالة، صراف" });
        var companies = await db.Companies.OrderBy(c => c.Id).ToListAsync();
        var vehicles = await db.Vehicles.OrderBy(v => v.Id).ToListAsync();
        var users = await db.Users.ToListAsync();
        var bnames = await db.Branches.ToDictionaryAsync(b => b.Id, b => b.Name);
        int gid = 0, dno = 0;
        var today = Riyadh.Today();
        foreach (var co in companies)
        {
            var vs = vehicles.Where(v => v.CompanyId == co.Id).ToList();
            var brs = vs.Select(v => v.BranchId).Distinct().OrderBy(x => x).ToList();
            var owner = users.First(u => u.CompanyId == co.Id).Name;
            // مجموعات الاستهلاك: مجموعة لكل فرع + مجموعة للشركة
            var groups = brs.Select(b => new ConsumptionGroup { Id = ++gid, CompanyId = co.Id, BranchId = b, Name = "مجموعة " + bnames[b], MonthlyLimit = 6000 + rnd.Next(0, 8) * 1000 }).ToList();
            groups.Add(new ConsumptionGroup { Id = ++gid, CompanyId = co.Id, Name = "مجموعة الإدارة", MonthlyLimit = 3000 });
            db.Groups.AddRange(groups);
            foreach (var v in vs) v.GroupId = groups.First(g => g.BranchId == v.BranchId).Id;
            // السائقون: سائق لكل مركبة تقريبًا
            foreach (var v in vs)
            {
                if (rnd.Next(10) == 0) continue;
                db.Drivers.Add(new Driver { Id = $"D-{++dno + 800}", CompanyId = co.Id, BranchId = v.BranchId, Name = $"{Names[rnd.Next(Names.Length)]} {Families[rnd.Next(Families.Length)]}", Phone = $"+9665{rnd.Next(10000000, 99999999)}", VehicleId = v.Id, Status = rnd.Next(12) == 0 ? "inactive" : "active", CreatedAt = DateTimeOffset.UtcNow.AddMonths(-5) });
            }
            // سجل نقل المركبات بين الفروع (أحداث سابقة)
            if (brs.Count > 1)
                for (var k = 0; k < 4; k++)
                {
                    var v = vs[rnd.Next(vs.Count)]; var from = brs.Where(b => b != v.BranchId).ElementAt(rnd.Next(brs.Count - 1));
                    db.Moves.Add(new VehicleMove { CompanyId = co.Id, VehicleId = v.Id, FromBranch = from, ToBranch = v.BranchId, At = Riyadh.StartOf(today.AddDays(-rnd.Next(5, 120))).AddHours(10), By = owner });
                }
            // سجل معاملات حدود العمليات
            for (var k = 0; k < 8; k++)
            {
                var onGroup = k % 3 == 0; var v = vs[rnd.Next(vs.Count)];
                var g = groups[rnd.Next(groups.Count)];
                var kind = onGroup ? "الحد الشهري للمجموعة" : new[] { "الحد اليومي للمركبة", "حد العملية الواحدة", "الحد الشهري للمركبة" }[rnd.Next(3)];
                var old = onGroup ? g.MonthlyLimit - 1000 : 100 + rnd.Next(1, 9) * 50;
                db.Limits.Add(new LimitChange { CompanyId = co.Id, BranchId = onGroup ? g.BranchId : v.BranchId, Target = onGroup ? g.Name : v.PlateDisplay, Kind = kind, OldValue = old, NewValue = old + (onGroup ? 1000 : 50 * rnd.Next(1, 4)), At = Riyadh.StartOf(today.AddDays(-rnd.Next(1, 100))).AddHours(9 + rnd.Next(8)), By = owner });
            }
            // الرحلات: آخر 60 يومًا
            foreach (var v in vs)
                for (var d = today.AddDays(-60); d <= today; d = d.AddDays(1 + rnd.Next(4)))
                {
                    var st = Riyadh.StartOf(d).AddHours(6 + rnd.Next(10)).AddMinutes(rnd.Next(60));
                    if (st > DateTimeOffset.UtcNow) break;
                    var km = Math.Round(15m + (decimal)rnd.NextDouble() * 220m, 1);
                    var a = Places[rnd.Next(Places.Length)]; var b = Places[rnd.Next(Places.Length)]; if (a == b) b = Places[(Array.IndexOf(Places, a) + 1) % Places.Length];
                    db.Trips.Add(new Trip { CompanyId = co.Id, BranchId = v.BranchId, VehicleId = v.Id, StartAt = st, EndAt = st.AddMinutes((double)km * 1.4 + 10), FromPlace = a, ToPlace = b, Km = km });
                }
            // محطة محظورة واحدة كمثال
            db.Bans.Add(new StationBan { CompanyId = co.Id, StationId = co.Id == "C-1001" ? 12 : 11, Reason = "أسعار أعلى من المتفق عليه", At = DateTimeOffset.UtcNow.AddDays(-20), By = owner });
        }
        await db.SaveChangesAsync();
        // ربط السائقين بالرحلات
        var drivers = await db.Drivers.Where(x => x.VehicleId != null).ToDictionaryAsync(x => x.VehicleId!, x => x.Id);
        foreach (var t in await db.Trips.ToListAsync()) t.DriverId = drivers.GetValueOrDefault(t.VehicleId);
        await db.SaveChangesAsync();
    }

    /// <summary>كفاءة ثابتة لكل مركبة (كم/لتر) — لتقرير الكيلومتر بأرقام متسقة بين التشغيلات</summary>
    public static decimal KmPerLiter(string vehicleId) => 6.5m + Digits(vehicleId) % 7 * 0.9m;
    static long Digits(string id) => long.TryParse(new string(id.Where(char.IsDigit).ToArray()), out var n) ? n : 0;
    public static long BaseOdometer(string vehicleId) => 40000 + Digits(vehicleId) % 50 * 3100;

    static string Mask(string phone) => phone.Length > 7 ? phone[..6] + new string('•', phone.Length - 9) + phone[^3..] : phone;
    static string MaskEmail(string e) => e.Contains('@') ? e[..Math.Min(2, e.IndexOf('@'))] + "•••" + e[e.IndexOf('@')..] : e;

    public static void Map(RouteGroupBuilder v1)
    {
        static IResult Bad(string code, string message, int status = 422) => Results.Json(new { code, message }, statusCode: status);
        static (DateTimeOffset F, DateTimeOffset T) Range(DateOnly? from, DateOnly? to)
        {
            var t = to ?? Riyadh.Today(); var f = from ?? new DateOnly(t.Year, t.Month, 1);
            return (Riyadh.StartOf(f), Riyadh.StartOf(t.AddDays(1)));
        }
        static bool In(string[]? scope, string? branch) => scope is null || (branch is not null && scope.Contains(branch));
        static async Task<Dictionary<string, string>> BranchNames(SandboxDb db, string cid) => await db.Branches.Where(b => b.CompanyId == cid).ToDictionaryAsync(b => b.Id, b => b.Name);

        // ---------- المركبات (قائمة كاملة بالمجموعة والسائق) ----------
        v1.MapGet("/companies/{cid}/fleet", async (string cid, string? branchId, string? q, HttpRequest req, SandboxDb db) =>
        {
            var (err, scope) = await Guard.CheckAsync(db, req, cid, Perm.VehiclesView, branchId, allowAllForScoped: true);
            if (err is not null) return err;
            var bn = await BranchNames(db, cid);
            var groups = await db.Groups.Where(g => g.CompanyId == cid).ToDictionaryAsync(g => g.Id, g => g.Name);
            var drivers = await db.Drivers.Where(d => d.CompanyId == cid && d.VehicleId != null).ToListAsync();
            var list = (await db.Vehicles.Where(v => v.CompanyId == cid).OrderBy(v => v.BranchId).ThenBy(v => v.Code).ToListAsync()).Where(v => In(scope, v.BranchId));
            if (!string.IsNullOrWhiteSpace(q)) { var k = Plates.Fold(q); list = list.Where(v => Plates.Fold(v.PlateDisplay).Contains(k) || Plates.Fold(v.Code).Contains(k)); }
            return Results.Ok(list.Select(v => new { v.Id, plate = v.PlateDisplay, v.Code, v.VehicleType, v.FuelType, branch = bn.GetValueOrDefault(v.BranchId), branchId = v.BranchId, group = v.GroupId is { } g ? groups.GetValueOrDefault(g) : null,
                driver = drivers.FirstOrDefault(d => d.VehicleId == v.Id)?.Name, status = v.Status == "active" ? "نشطة" : "موقوفة", source = v.Source == "miftah" ? "مفتاح" : "البوابة", v.CreatedAt }));
        });

        // ---------- مجموعات الاستهلاك ----------
        v1.MapGet("/companies/{cid}/consumption-groups", async (string cid, HttpRequest req, SandboxDb db) =>
        {
            var (err, scope) = await Guard.CheckAsync(db, req, cid, Perm.VehiclesView, null, allowAllForScoped: true);
            if (err is not null) return err;
            var bn = await BranchNames(db, cid);
            var (f, t) = Range(null, null);
            var spent = await db.Txns.Where(x => x.CompanyId == cid && x.Kind == "fuel" && x.At >= f && x.At < t && x.VehicleId != null).Select(x => new { x.VehicleId, x.Amount }).ToListAsync();
            var vg = await db.Vehicles.Where(v => v.CompanyId == cid).ToDictionaryAsync(v => v.Id, v => v.GroupId);
            var groups = (await db.Groups.Where(g => g.CompanyId == cid).OrderBy(g => g.Id).ToListAsync()).Where(g => g.BranchId is null ? scope is null : In(scope, g.BranchId));
            return Results.Ok(groups.Select(g =>
            {
                var used = spent.Where(s => vg.GetValueOrDefault(s.VehicleId!) == g.Id).Sum(s => s.Amount);
                return new { g.Id, name = g.Name, branch = g.BranchId is null ? "كل الشركة" : bn.GetValueOrDefault(g.BranchId), vehicles = vg.Count(x => x.Value == g.Id), monthlyLimit = g.MonthlyLimit, usedThisMonth = used, remaining = g.MonthlyLimit - used, usedPct = g.MonthlyLimit == 0 ? 0 : Math.Round(used / g.MonthlyLimit, 4) };
            }));
        });

        // ---------- سجل نقل المركبات ----------
        v1.MapGet("/companies/{cid}/vehicle-moves", async (string cid, DateOnly? from, DateOnly? to, HttpRequest req, SandboxDb db) =>
        {
            var (err, scope) = await Guard.CheckAsync(db, req, cid, Perm.VehiclesView, null, allowAllForScoped: true);
            if (err is not null) return err;
            var (f, t) = Range(from, to); var bn = await BranchNames(db, cid);
            var plates = await db.Vehicles.Where(v => v.CompanyId == cid).ToDictionaryAsync(v => v.Id, v => v.PlateDisplay);
            var rows = (await db.Moves.Where(m => m.CompanyId == cid && m.At >= f && m.At < t).OrderByDescending(m => m.At).ToListAsync()).Where(m => In(scope, m.FromBranch) || In(scope, m.ToBranch));
            return Results.Ok(rows.Select(m => new { at = m.At, plate = plates.GetValueOrDefault(m.VehicleId), from = bn.GetValueOrDefault(m.FromBranch), to = bn.GetValueOrDefault(m.ToBranch), by = m.By }));
        });

        // ---------- سجل معاملات حدود العمليات ----------
        v1.MapGet("/companies/{cid}/limit-changes", async (string cid, DateOnly? from, DateOnly? to, HttpRequest req, SandboxDb db) =>
        {
            var (err, scope) = await Guard.CheckAsync(db, req, cid, Perm.VehiclesView, null, allowAllForScoped: true);
            if (err is not null) return err;
            var (f, t) = Range(from, to); var bn = await BranchNames(db, cid);
            var rows = (await db.Limits.Where(m => m.CompanyId == cid && m.At >= f && m.At < t).OrderByDescending(m => m.At).ToListAsync()).Where(m => m.BranchId is null ? scope is null : In(scope, m.BranchId));
            return Results.Ok(rows.Select(m => new { at = m.At, target = m.Target, kind = m.Kind, branch = m.BranchId is null ? "كل الشركة" : bn.GetValueOrDefault(m.BranchId), oldValue = m.OldValue, newValue = m.NewValue, change = m.NewValue - m.OldValue, by = m.By }));
        });

        // ---------- السائقون ----------
        v1.MapGet("/companies/{cid}/drivers", async (string cid, string? q, string? branchId, HttpRequest req, SandboxDb db) =>
        {
            var (err, scope) = await Guard.CheckAsync(db, req, cid, Perm.DriversView, branchId, allowAllForScoped: true);
            if (err is not null) return err;
            var bn = await BranchNames(db, cid);
            var plates = await db.Vehicles.Where(v => v.CompanyId == cid).ToDictionaryAsync(v => v.Id, v => v.PlateDisplay);
            var rows = (await db.Drivers.Where(d => d.CompanyId == cid).OrderBy(d => d.BranchId).ThenBy(d => d.Name).ToListAsync()).Where(d => In(scope, d.BranchId) && (branchId is null || d.BranchId == branchId));
            if (!string.IsNullOrWhiteSpace(q)) rows = rows.Where(d => d.Name.Contains(q.Trim()) || (d.VehicleId is not null && Plates.Fold(plates.GetValueOrDefault(d.VehicleId)).Contains(Plates.Fold(q))));
            return Results.Ok(rows.Select(d => new { d.Id, name = d.Name, phone = Mask(d.Phone), plate = d.VehicleId is null ? null : plates.GetValueOrDefault(d.VehicleId), branch = bn.GetValueOrDefault(d.BranchId), status = d.Status == "active" ? "نشط" : "موقوف", createdAt = d.CreatedAt }));
        });
        v1.MapPost("/companies/{cid}/drivers", async (string cid, NewDriver body, HttpRequest req, SandboxDb db) =>
        {
            var (err, _) = await Guard.CheckAsync(db, req, cid, Perm.DriversManage, body.BranchId);
            if (err is not null) return err;
            return await Idem.RunAsync(db, req, cid, "create_driver", body, async () =>
            {
                var name = body.Name?.Trim() ?? ""; var phone = new string((body.Phone ?? "").Where(char.IsDigit).ToArray());
                if (phone.StartsWith("05")) phone = "966" + phone[1..];
                if (name.Length is < 3 or > 60) return (422, new { code = "INVALID_NAME", message = "اسم السائق مطلوب (3 أحرف فأكثر)" });
                if (!System.Text.RegularExpressions.Regex.IsMatch(phone, "^9665\\d{8}$")) return (422, new { code = "INVALID_PHONE", message = "رقم الجوال غير صحيح (مثال 05xxxxxxxx)" });
                if (!await db.Branches.AnyAsync(b => b.Id == body.BranchId && b.CompanyId == cid)) return (422, new { code = "INVALID_BRANCH", message = "الفرع غير موجود" });
                if (await db.Drivers.AnyAsync(d => d.CompanyId == cid && d.Phone == "+" + phone)) return (409, new { code = "DRIVER_EXISTS", message = "يوجد سائق بنفس رقم الجوال" });
                if (body.VehicleId is not null)
                {
                    var v = await db.Vehicles.FirstOrDefaultAsync(x => x.CompanyId == cid && x.Id == body.VehicleId);
                    if (v is null || v.BranchId != body.BranchId) return (422, new { code = "INVALID_VEHICLE", message = "المركبة غير موجودة في هذا الفرع" });
                    if (await db.Drivers.AnyAsync(d => d.CompanyId == cid && d.VehicleId == v.Id && d.Status == "active")) return (409, new { code = "VEHICLE_HAS_DRIVER", message = "للمركبة سائق نشط" });
                }
                var d = new Driver { Id = "D-" + RandomNumberGenerator.GetInt32(100000, 999999), CompanyId = cid, BranchId = body.BranchId!, Name = name, Phone = "+" + phone, VehicleId = body.VehicleId, CreatedAt = DateTimeOffset.UtcNow, Source = "miftah" };
                db.Drivers.Add(d); await db.SaveChangesAsync();
                // بيانات دخول السائق يرسلها نظام سيارة آب له برسالة نصية — لا تمر على مفتاح
                return (201, new { driverId = d.Id, name = d.Name, branchId = d.BranchId, vehicleId = d.VehicleId, credentialsSentBy = "sms" });
            });
        });

        // ---------- حظر محطة وقود ----------
        v1.MapGet("/companies/{cid}/stations", async (string cid, string? q, HttpRequest req, SandboxDb db) =>
        {
            var (err, _) = await Guard.CheckAsync(db, req, cid, null, null, allowAllForScoped: true);
            if (err is not null) return err;
            var bans = await db.Bans.Where(b => b.CompanyId == cid).ToListAsync();
            var list = await db.Stations.OrderBy(s => s.City).ThenBy(s => s.Name).ToListAsync();
            if (!string.IsNullOrWhiteSpace(q)) list = list.Where(s => s.Name.Contains(q.Trim()) || s.City.Contains(q.Trim())).ToList();
            return Results.Ok(list.Select(s => { var b = bans.FirstOrDefault(x => x.StationId == s.Id); return new { s.Id, name = s.Name, city = s.City, brand = s.Brand, fuels = s.Fuels, hours = s.Hours, services = s.Services, banned = b is not null, banStatus = b is null ? "مسموحة" : "محظورة", banReason = b?.Reason, bannedAt = b?.At }; }));
        });
        v1.MapPost("/companies/{cid}/station-bans", async (string cid, NewBan body, HttpRequest req, SandboxDb db) =>
        {
            var (err, _) = await Guard.CheckAsync(db, req, cid, Perm.StationsManage, null);
            if (err is not null) return err;
            return await Idem.RunAsync(db, req, cid, "ban_station", body, async () =>
            {
                var s = await db.Stations.FindAsync(body.StationId);
                if (s is null) return (404, new { code = "STATION_NOT_FOUND", message = "المحطة غير موجودة" });
                if (await db.Bans.AnyAsync(b => b.CompanyId == cid && b.StationId == s.Id)) return (409, new { code = "ALREADY_BANNED", message = "المحطة محظورة مسبقًا" });
                var who = (await db.Users.FindAsync(req.Headers["X-Acting-User"].ToString()))!.Name;
                db.Bans.Add(new StationBan { CompanyId = cid, StationId = s.Id, Reason = string.IsNullOrWhiteSpace(body.Reason) ? "بدون سبب" : body.Reason.Trim()[..Math.Min(120, body.Reason.Trim().Length)], At = DateTimeOffset.UtcNow, By = who });
                await db.SaveChangesAsync();
                return (201, new { stationId = s.Id, station = s.Name, banned = true });
            });
        });
        v1.MapDelete("/companies/{cid}/station-bans/{stationId:int}", async (string cid, int stationId, HttpRequest req, SandboxDb db) =>
        {
            var (err, _) = await Guard.CheckAsync(db, req, cid, Perm.StationsManage, null);
            if (err is not null) return err;
            return await Idem.RunAsync(db, req, cid, "unban_station", new { stationId }, async () =>
            {
                var b = await db.Bans.FirstOrDefaultAsync(x => x.CompanyId == cid && x.StationId == stationId);
                if (b is null) return (404, new { code = "NOT_BANNED", message = "المحطة غير محظورة" });
                db.Bans.Remove(b); await db.SaveChangesAsync();
                return (200, new { stationId, banned = false });
            });
        });

        // ---------- سجل رحلات المركبات ----------
        v1.MapGet("/companies/{cid}/trips", async (string cid, DateOnly? from, DateOnly? to, string? branchId, string? q, HttpRequest req, SandboxDb db) =>
        {
            var (err, scope) = await Guard.CheckAsync(db, req, cid, Perm.TripsView, branchId);
            if (err is not null) return err;
            var (f, t) = Range(from, to); var bn = await BranchNames(db, cid);
            var plates = await db.Vehicles.Where(v => v.CompanyId == cid).ToDictionaryAsync(v => v.Id, v => v.PlateDisplay);
            var drivers = await db.Drivers.Where(d => d.CompanyId == cid).ToDictionaryAsync(d => d.Id, d => d.Name);
            var rows = (await db.Trips.Where(x => x.CompanyId == cid && x.StartAt >= f && x.StartAt < t).OrderByDescending(x => x.StartAt).ToListAsync()).Where(x => In(scope, x.BranchId));
            if (!string.IsNullOrWhiteSpace(q)) { var k = Plates.Fold(q); rows = rows.Where(x => Plates.Fold(plates.GetValueOrDefault(x.VehicleId)).Contains(k)); }
            return Results.Ok(rows.Select(x => new { startAt = x.StartAt, plate = plates.GetValueOrDefault(x.VehicleId), driver = x.DriverId is null ? null : drivers.GetValueOrDefault(x.DriverId), from = x.FromPlace, to = x.ToPlace, km = x.Km, minutes = (int)(x.EndAt - x.StartAt).TotalMinutes, branch = bn.GetValueOrDefault(x.BranchId) }));
        });

        // ---------- الفواتير: عمليات الاستهلاك الشهري + فواتير الزكاة (الضريبية) ----------
        v1.MapGet("/companies/{cid}/invoices/monthly", async (string cid, DateOnly? from, DateOnly? to, HttpRequest req, SandboxDb db) =>
        {
            var (err, scope) = await Guard.CheckAsync(db, req, cid, Perm.InvoicesView, null);
            if (err is not null) return err;
            if (scope is not null) return Bad("OUT_OF_SCOPE", "الفواتير على مستوى الشركة — خارج نطاق صلاحيتك", 403);
            var t = to ?? Riyadh.Today(); var f = from ?? new DateOnly(t.Year, 1, 1);
            var rows = await db.Txns.Where(x => x.CompanyId == cid && x.Kind == "fuel" && x.At >= Riyadh.StartOf(f) && x.At < Riyadh.StartOf(t.AddDays(1))).Select(x => new { x.At, x.Amount, x.Liters }).ToListAsync();
            var today = Riyadh.Today();
            return Results.Ok(rows.GroupBy(x => { var d = x.At.ToOffset(Riyadh.Offset); return new DateOnly(d.Year, d.Month, 1); }).OrderByDescending(g => g.Key).Select(g =>
            {
                var total = g.Sum(x => x.Amount); var net = Math.Round(total / 1.15m, 2);
                return new { invoiceNo = $"INV-{cid[2..]}-{g.Key:yyyyMM}", month = g.Key.ToString("yyyy-MM"), fills = g.Count(), liters = g.Sum(x => x.Liters), net, vat = total - net, total, status = g.Key.Year == today.Year && g.Key.Month == today.Month ? "مفتوحة" : "صادرة" };
            }));
        });
        v1.MapGet("/companies/{cid}/invoices/tax", async (string cid, DateOnly? from, DateOnly? to, HttpRequest req, SandboxDb db) =>
        {
            var (err, scope) = await Guard.CheckAsync(db, req, cid, Perm.InvoicesView, null);
            if (err is not null) return err;
            if (scope is not null) return Bad("OUT_OF_SCOPE", "الفواتير على مستوى الشركة — خارج نطاق صلاحيتك", 403);
            var t = to ?? Riyadh.Today(); var f = from ?? new DateOnly(t.Year, 1, 1);
            var co = (await db.Companies.FindAsync(cid))!;
            var rows = await db.Txns.Where(x => x.CompanyId == cid && x.Kind == "topup" && x.At >= Riyadh.StartOf(f) && x.At < Riyadh.StartOf(t.AddDays(1))).OrderByDescending(x => x.At).ToListAsync();
            return Results.Ok(rows.Select(x => { var net = Math.Round(x.Amount / 1.15m, 2); return new { invoiceNo = "ZT-" + x.Ref[3..], issuedAt = x.At, reference = x.Ref, buyerVat = "3" + co.Cr + "00003", net, vat = x.Amount - net, total = x.Amount, status = "مُبلّغة لهيئة الزكاة" }; }));
        });

        // ---------- التقارير: الكيلومتر، الاستهلاك في المحطات، معاملات الوقود ----------
        v1.MapGet("/companies/{cid}/reports/odometer", async (string cid, DateOnly? from, DateOnly? to, string? branchId, HttpRequest req, SandboxDb db) =>
        {
            var (err, scope) = await Guard.CheckAsync(db, req, cid, Perm.ReportsView, branchId);
            if (err is not null) return err;
            var (f, t) = Range(from, to); var bn = await BranchNames(db, cid);
            var vs = (await db.Vehicles.Where(v => v.CompanyId == cid).ToListAsync()).Where(v => In(scope, v.BranchId)).ToList();
            var ids = vs.Select(v => v.Id).ToList();
            var fills = await db.Txns.Where(x => x.CompanyId == cid && x.Kind == "fuel" && x.VehicleId != null && ids.Contains(x.VehicleId) && x.At < t).OrderBy(x => x.At).Select(x => new { x.VehicleId, x.At, x.Liters, x.Amount }).ToListAsync();
            return Results.Ok(vs.Select(v =>
            {
                var all = fills.Where(x => x.VehicleId == v.Id).ToList(); var eff = KmPerLiter(v.Id);
                decimal odo(int n) => BaseOdometer(v.Id) + Math.Round(all.Take(n).Sum(x => x.Liters) * eff);
                var before = all.Count(x => x.At < f); var inP = all.Skip(before).ToList();
                var km = odo(all.Count) - odo(before); var liters = inP.Sum(x => x.Liters);
                return new { plate = v.PlateDisplay, code = v.Code, branch = bn.GetValueOrDefault(v.BranchId), startKm = odo(before), endKm = odo(all.Count), km, liters, kmPerLiter = liters == 0 ? 0 : Math.Round(km / liters, 2), litersPer100 = km == 0 ? 0 : Math.Round(liters / km * 100, 2), costPerKm = km == 0 ? 0 : Math.Round(inP.Sum(x => x.Amount) / km, 3) };
            }).OrderByDescending(x => x.litersPer100));
        });
        v1.MapGet("/companies/{cid}/reports/stations", async (string cid, DateOnly? from, DateOnly? to, string? branchId, HttpRequest req, SandboxDb db) =>
        {
            var (err, scope) = await Guard.CheckAsync(db, req, cid, Perm.ReportsView, branchId);
            if (err is not null) return err;
            var (f, t) = Range(from, to);
            var rows = (await db.Txns.Where(x => x.CompanyId == cid && x.Kind == "fuel" && x.At >= f && x.At < t).Select(x => new { x.BranchId, x.Station, x.Liters, x.Amount, x.VehicleId }).ToListAsync()).Where(x => In(scope, x.BranchId)).ToList();
            var total = rows.Sum(x => x.Liters);
            var city = PortalData.StationList.ToDictionary(s => s.Name, s => s.City);
            return Results.Ok(rows.GroupBy(x => x.Station ?? "—").Select(g => new { station = g.Key, city = city.GetValueOrDefault(g.Key), fills = g.Count(), vehicles = g.Select(x => x.VehicleId).Distinct().Count(), liters = g.Sum(x => x.Liters), amount = g.Sum(x => x.Amount), share = total == 0 ? 0 : Math.Round(g.Sum(x => x.Liters) / total, 4) }).OrderByDescending(x => x.liters));
        });
        v1.MapGet("/companies/{cid}/fuel-transactions", async (string cid, DateOnly? from, DateOnly? to, string? branchId, string? q, HttpRequest req, SandboxDb db) =>
        {
            var (err, scope) = await Guard.CheckAsync(db, req, cid, Perm.ReportsView, branchId);
            if (err is not null) return err;
            var (f, t) = Range(from, to); var bn = await BranchNames(db, cid);
            var vs = await db.Vehicles.Where(v => v.CompanyId == cid).ToDictionaryAsync(v => v.Id);
            var drivers = await db.Drivers.Where(d => d.CompanyId == cid && d.VehicleId != null).ToListAsync();
            var rows = (await db.Txns.Where(x => x.CompanyId == cid && x.Kind == "fuel" && x.At >= f && x.At < t).OrderByDescending(x => x.At).ThenByDescending(x => x.Id).ToListAsync()).Where(x => In(scope, x.BranchId));
            if (!string.IsNullOrWhiteSpace(q)) { var k = Plates.Fold(q); rows = rows.Where(x => x.VehicleId is not null && Plates.Fold(vs[x.VehicleId].PlateDisplay).Contains(k)); }
            return Results.Ok(rows.Select(x => { var v = x.VehicleId is null ? null : vs.GetValueOrDefault(x.VehicleId); return new { reference = x.Ref, at = x.At, plate = v?.PlateDisplay, driver = drivers.FirstOrDefault(d => d.VehicleId == x.VehicleId)?.Name, station = x.Station, fuel = v?.FuelType switch { "gasoline91" => "بنزين 91", "gasoline95" => "بنزين 95", "gasoline98" => "بنزين 98", "diesel" => "ديزل", _ => "" }, liters = x.Liters, price = x.Liters == 0 ? 0 : Math.Round(x.Amount / x.Liters, 2), amount = x.Amount, branch = x.BranchId is null ? null : bn.GetValueOrDefault(x.BranchId) }; }));
        });

        // ---------- المستخدمون ----------
        v1.MapGet("/companies/{cid}/users", async (string cid, HttpRequest req, SandboxDb db) =>
        {
            var (err, _) = await Guard.CheckAsync(db, req, cid, Perm.UsersView, null);
            if (err is not null) return err;
            var bn = await BranchNames(db, cid);
            var rows = await db.Users.Where(u => u.CompanyId == cid).OrderBy(u => u.Id).ToListAsync();
            return Results.Ok(rows.Select(u => new { u.Id, name = u.Name, role = u.Role, email = MaskEmail(u.Email), branches = u.Scope() is { } s ? string.Join("، ", s.Select(x => bn.GetValueOrDefault(x, x))) : "كل الفروع", permissions = u.Perms().Length, status = u.Active ? "نشط" : "موقوف" }));
        });

        // ---------- محتوى عام: المدونات، العروض، الاشتراك، الدعم ----------
        v1.MapGet("/companies/{cid}/blog", async (string cid, HttpRequest req, SandboxDb db) =>
        {
            var (err, _) = await Guard.CheckAsync(db, req, cid, null, null, allowAllForScoped: true);
            if (err is not null) return err;
            return Results.Ok(new[]
            {
                new { title = "5 طرق لخفض استهلاك الوقود في أسطول شركتك", publishedAt = new DateOnly(2026, 11, 20), category = "إدارة الأسطول", minutes = 4, url = "/blog/1" },
                new { title = "كيف تضبط حدود العمليات لكل مركبة؟", publishedAt = new DateOnly(2026, 11, 2), category = "دليل البوابة", minutes = 3, url = "/blog/2" },
                new { title = "الفوترة الإلكترونية وفواتير الزكاة: ما تحتاج معرفته", publishedAt = new DateOnly(2026, 10, 15), category = "الفواتير", minutes = 6, url = "/blog/3" },
                new { title = "مجموعات الاستهلاك: متى تستخدمها؟", publishedAt = new DateOnly(2026, 9, 28), category = "دليل البوابة", minutes = 3, url = "/blog/4" },
            });
        });
        v1.MapGet("/companies/{cid}/offers", async (string cid, HttpRequest req, SandboxDb db) =>
        {
            var (err, _) = await Guard.CheckAsync(db, req, cid, null, null, allowAllForScoped: true);
            if (err is not null) return err;
            var t = Riyadh.Today();
            return Results.Ok(new[]
            {
                new { title = "خصم 5% على غسيل المركبات", partner = "محطات ساسكو", discount = "5%", validUntil = t.AddDays(25), terms = "عند الدفع بمحفظة الشركة" },
                new { title = "تغيير زيت مجاني مع كل 10 تعبئات", partner = "محطات الدريس", discount = "مجاني", validUntil = t.AddDays(40), terms = "لمركبات الشركة المسجلة" },
                new { title = "خصم 10 هللات لكل لتر ديزل", partner = "محطات نفط", discount = "0.10 ريال/لتر", validUntil = t.AddDays(12), terms = "للشاحنات فقط" },
            });
        });
        v1.MapGet("/companies/{cid}/subscription", async (string cid, HttpRequest req, SandboxDb db) =>
        {
            var (err, scope) = await Guard.CheckAsync(db, req, cid, Perm.InvoicesView, null);
            if (err is not null) return err;
            var used = await db.Vehicles.CountAsync(v => v.CompanyId == cid);
            var max = cid == "C-1001" ? 50 : 25;
            return Results.Ok(new[] { new { plan = cid == "C-1001" ? "باقة الأعمال" : "الباقة الأساسية", vehicles = used, maxVehicles = max, remainingVehicles = max - used, price = cid == "C-1001" ? 1450m : 790m, period = "شهري", renewsOn = new DateOnly(Riyadh.Today().Year, Riyadh.Today().Month, 1).AddMonths(1), status = "فعّال" } });
        });
        v1.MapGet("/companies/{cid}/support-tickets", async (string cid, HttpRequest req, SandboxDb db) =>
        {
            var (err, _) = await Guard.CheckAsync(db, req, cid, Perm.SupportCreate, null, allowAllForScoped: true);
            if (err is not null) return err;
            var uid = req.Headers["X-Acting-User"].ToString();
            var rows = await db.Tickets.Where(x => x.CompanyId == cid && x.UserId == uid).OrderByDescending(x => x.At).ToListAsync();
            return Results.Ok(rows.Select(x => new { reference = x.Ref, subject = x.Subject, status = x.Status == "open" ? "مفتوحة" : "مغلقة", at = x.At }));
        });
        v1.MapPost("/companies/{cid}/support-tickets", async (string cid, NewTicket body, HttpRequest req, SandboxDb db) =>
        {
            var (err, _) = await Guard.CheckAsync(db, req, cid, Perm.SupportCreate, null, allowAllForScoped: true);
            if (err is not null) return err;
            return await Idem.RunAsync(db, req, cid, "support_ticket", body, async () =>
            {
                var subject = body.Subject?.Trim() ?? ""; var text = body.Body?.Trim() ?? "";
                if (subject.Length is < 3 or > 120) return (422, new { code = "INVALID_SUBJECT", message = "عنوان التذكرة مطلوب (3 إلى 120 حرفًا)" });
                if (text.Length is < 5 or > 2000) return (422, new { code = "INVALID_BODY", message = "اكتب تفاصيل المشكلة (5 أحرف فأكثر)" });
                var tk = new SupportTicket { Ref = "SUP-" + RandomNumberGenerator.GetInt32(100000, 999999), CompanyId = cid, UserId = req.Headers["X-Acting-User"].ToString(), Subject = subject, Body = text, At = DateTimeOffset.UtcNow };
                db.Tickets.Add(tk); await db.SaveChangesAsync();
                return (201, new { ticketRef = tk.Ref, status = "open" });
            });
        });
    }
}
