using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;

namespace Syarah.Sandbox;

// السائقون: القراءة والإضافة (خدمة «إضافة سائق» في مفتاح). بيانات اصطناعية بواجهة v1 بنفس قواعد الصلاحية والنطاق.

public class Driver
{
    public string Id { get; set; } = ""; public string CompanyId { get; set; } = ""; public string BranchId { get; set; } = ""; public string Name { get; set; } = "";
    public string Phone { get; set; } = ""; public string? VehicleId { get; set; } public string Status { get; set; } = "active"; public DateTimeOffset CreatedAt { get; set; } public string? Source { get; set; }
}
public record NewDriver(string? BranchId, string? Name, string? Phone, string? VehicleId);

public static class Drivers
{
    static readonly string[] Names = ["عبدالله", "محمد", "سعد", "فيصل", "تركي", "ماجد", "نايف", "سلطان", "بندر", "ياسر", "حمد", "عمر", "علي", "مشعل", "راشد"];
    static readonly string[] Families = ["القحطاني", "الغامدي", "الشمري", "المطيري", "العنزي", "الحربي", "الزهراني", "الدوسري", "السبيعي", "العتيبي"];

    /// <summary>سائق لكل مركبة تقريبًا. مولّد مستقل حتى لا يتغير دفتر الحركات والمركبات المبني بالبذرة 42</summary>
    public static async Task SeedAsync(SandboxDb db)
    {
        if (await db.Drivers.AnyAsync()) return;
        var rnd = new Random(7); var dno = 0;
        foreach (var v in await db.Vehicles.OrderBy(v => v.Id).ToListAsync())
        {
            if (rnd.Next(10) == 0) continue;
            db.Drivers.Add(new Driver { Id = $"D-{++dno + 800}", CompanyId = v.CompanyId, BranchId = v.BranchId, Name = $"{Names[rnd.Next(Names.Length)]} {Families[rnd.Next(Families.Length)]}", Phone = $"+9665{rnd.Next(10000000, 99999999)}", VehicleId = v.Id, Status = rnd.Next(12) == 0 ? "inactive" : "active", CreatedAt = DateTimeOffset.UtcNow.AddMonths(-5) });
        }
        await db.SaveChangesAsync();
    }

    static string Mask(string phone) => phone.Length > 7 ? phone[..6] + new string('•', phone.Length - 9) + phone[^3..] : phone;

    public static void Map(RouteGroupBuilder v1)
    {
        static bool In(string[]? scope, string? branch) => scope is null || (branch is not null && scope.Contains(branch));
        static async Task<Dictionary<string, string>> BranchNames(SandboxDb db, string cid) => await db.Branches.Where(b => b.CompanyId == cid).ToDictionaryAsync(b => b.Id, b => b.Name);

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
    }
}
