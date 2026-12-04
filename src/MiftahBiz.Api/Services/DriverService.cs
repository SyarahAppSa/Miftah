using System.Text.RegularExpressions;
using MiftahBiz.Api.Auth;
using MiftahBiz.Api.Data;
using MiftahBiz.Api.Infra;
using MiftahBiz.Api.Syarah;

namespace MiftahBiz.Api.Services;

/// <summary>
/// إضافة سائق: نموذج (الاسم، الجوال، الفرع، لوحة المركبة اختياريًا) ← معاينة «لم يُنفّذ بعد» ← اعتماد ← تحقق ثانٍ ←
/// POST drivers بمفتاح منع تكرار ثابت للطلب ← رقم السائق من سيارة آب. بيانات دخول السائق يرسلها نظام سيارة آب برسالة نصية.
/// </summary>
public class DriverService(MiftahDb db, ISyarahClient syarah, Requests requests, Controls controls, AuditLog audit, TimeProvider clock)
{
    public const string Perm = "drivers.manage";
    public record DriverInput(string? Name, string? Phone, string? BranchId, string? Plate);
    record Planned(DriverInput In, string Name, string Phone, string Branch, string? VehicleId, string? PlateDisplay);

    async Task GuardAsync(UserCtx u, CancellationToken ct)
    {
        u.RequireService("drivers");
        if (!await controls.FeatureAsync("drivers", ct)) throw new AppError(503, "feature_off", "إضافة السائقين متوقفة مؤقتًا في مفتاح. أضف السائق من البوابة مباشرة.");
        if (!u.Can(Perm)) throw new AppError(403, "forbidden", "صلاحيتك في سيارة آب لا تشمل «إدارة السائقين».");
    }

    public async Task<object> FormAsync(UserCtx u, Request r, CancellationToken ct)
    {
        await GuardAsync(u, ct);
        r.Status = "preview"; requests.MarkUseful(r, r.CreatedAt);
        await db.SaveChangesAsync(ct);
        return new { type = "driver_form", request = Requests.View(r), branches = u.Branches.Select(b => new { b.Id, b.Name }) };
    }

    async Task<Planned> PlanAsync(UserCtx u, DriverInput i, CancellationToken ct)
    {
        await GuardAsync(u, ct);
        var name = Regex.Replace(i.Name?.Trim() ?? "", @"\s+", " ");
        if (name.Length < 3) throw new AppError(422, "name_required", "اكتب اسم السائق (3 أحرف فأكثر).");
        if (name.Length > 60) throw new AppError(422, "name_required", "اسم السائق طويل.");
        var phone = Regex.Replace(Arabic.LatinDigits(i.Phone ?? ""), "[^0-9]", "");
        if (phone.StartsWith("05")) phone = "966" + phone[1..];
        if (!Regex.IsMatch(phone, "^9665\\d{8}$")) throw new AppError(422, "phone_invalid", "رقم الجوال غير صحيح. مثال: 0551234567");
        var branch = u.BranchFor(string.IsNullOrWhiteSpace(i.BranchId) ? null : i.BranchId.Trim());
        if (branch is null or "main") throw new AppError(422, "branch_required", "اختر فرع السائق.");
        string? vehicleId = null, plate = null;
        if (!string.IsNullOrWhiteSpace(i.Plate))
        {
            var want = Fold(i.Plate);
            var digits = new string(want.Where(char.IsDigit).ToArray());
            List<VehicleDto> all;
            try { all = await syarah.VehiclesAsync(u.UserId, u.CompanyId, ct); }
            catch (SyarahUnavailableException e) { throw new AppError(503, "syarah_unavailable", e.Message + ". أعد المحاولة بعد قليل."); }
            var inBranch = all.Where(v => v.BranchId == branch).ToList();
            var hits = inBranch.Where(v => Fold(v.PlateDisplay) == want || Fold(v.Plate) == want).ToList();
            if (hits.Count == 0 && want == digits) hits = inBranch.Where(v => new string(v.PlateDisplay.Where(char.IsDigit).ToArray()) == digits).ToList();
            if (hits.Count == 0) throw new AppError(422, "plate_unknown", $"ما لقيت مركبة «{i.Plate.Trim()}» في {u.ScopeLabel(branch)}.");
            if (hits.Count > 1) throw new AppError(422, "plate_ambiguous", $"أكثر من مركبة بالرقم {digits}: {string.Join("، ", hits.Select(h => h.PlateDisplay))}. اكتب اللوحة بالحروف.");
            vehicleId = hits[0].Id; plate = hits[0].PlateDisplay;
        }
        return new(i, name, "+" + phone, branch, vehicleId, plate);
    }

    static string Fold(string s) => Regex.Replace(Arabic.Fold(Arabic.LatinDigits(s)), @"[\s\-]", "");

    static List<string[]> Lines(Planned p, UserCtx u) =>
        [["الاسم", p.Name], ["الجوال", p.Phone[..5] + "•••" + p.Phone[^3..]], ["الفرع", u.ScopeLabel(p.Branch)], ["المركبة", p.PlateDisplay ?? "بدون مركبة الآن"]];
    const string Note = "بيانات دخول السائق يرسلها نظام سيارة آب له برسالة نصية — لا تمر على مفتاح.";

    public async Task<object> PreviewAsync(UserCtx u, Request r, DriverInput i, CancellationToken ct)
    {
        var p = await PlanAsync(u, i, ct); // خطأ في الحقول يُعرض في النموذج نفسه ويبقى الطلب بانتظار التصحيح
        r.Status = "preview"; r.ParamsJson = Json.S(i);
        requests.MarkUseful(r, r.CreatedAt);
        await db.SaveChangesAsync(ct);
        return new { type = "driver_preview", request = Requests.View(r), lines = Lines(p, u), note = Note };
    }

    public async Task<object> ConfirmAsync(UserCtx u, Request r, CancellationToken ct)
    {
        var i = Json.D<DriverInput>(r.ParamsJson) ?? throw new AppError(409, "bad_state", "الطلب غير صالح.");
        var retry = r.Status == "failed" && r.ErrorStep == "syarah_unavailable";
        if (r.Status != "preview" && !retry) throw new AppError(409, "not_preview", "هذا الطلب ليس بانتظار الاعتماد.");
        var p = await PlanAsync(u, i, ct); // تحقق ثانٍ لحظة الاعتماد: الصلاحية والنطاق الآن
        await requests.ClaimAsync(r, r.Status, "running", ct);
        var key = "drv-" + r.Id.ToString("N");
        try
        {
            var op = retry ? await syarah.OperationAsync(u.CompanyId, key, ct) : new OperationLookup(false, 0, null, default);
            var res = op.Found ? new WriteResult(op.Status, op.OperationRef, op.Response, true)
                : await syarah.WriteJsonAsync(u.UserId, u.CompanyId, HttpMethod.Post, "drivers", new { branchId = p.Branch, name = p.Name, phone = p.Phone, vehicleId = p.VehicleId }, key, ct);
            if (res.Status is >= 200 and < 300)
            {
                var driverId = res.Result.TryGetProperty("driverId", out var di) ? di.GetString() : res.OperationRef;
                requests.Complete(r, driverId, res.Result);
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(u.UserId, "customer", "driver.create", r.Ref, u.CompanyId, detail: $"{p.Name} · {u.ScopeLabel(p.Branch)} · {p.PlateDisplay ?? "بدون مركبة"}", ct: ct);
                return new { type = "driver_done", request = Requests.View(r), lines = Lines(p, u), refNo = driverId, message = "أُضيف السائق في سيارة آب، وتصله بيانات الدخول برسالة نصية." };
            }
            var msg = res.Result.TryGetProperty("message", out var m) ? m.GetString() ?? "رفض من سيارة آب" : "رفض من سيارة آب";
            requests.Fail(r, "rejected", msg);
            await db.SaveChangesAsync(ct);
            return new { type = "driver_done", request = Requests.View(r), lines = Lines(p, u), refNo = (string?)null, message = msg };
        }
        catch (SyarahUnavailableException e)
        {
            requests.Fail(r, "syarah_unavailable", e.Message + " — لم يتأكد التنفيذ. «أعد المحاولة» تتحقق أولًا ولا تكرر الإضافة.");
            await db.SaveChangesAsync(ct);
            return new { type = "driver_done", request = Requests.View(r), lines = Lines(p, u), refNo = (string?)null, message = r.Error, retry = true };
        }
    }
}
