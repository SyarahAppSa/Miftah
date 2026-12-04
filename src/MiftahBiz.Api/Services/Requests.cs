using Microsoft.EntityFrameworkCore;
using MiftahBiz.Api.Auth;
using MiftahBiz.Api.Data;
using MiftahBiz.Api.Infra;

namespace MiftahBiz.Api.Services;

/// <summary>إنشاء الطلبات وتحديث حالتها وعرضها بنفس المسميات في الواجهة وبوابة الأدمن</summary>
public class Requests(MiftahDb db)
{
    public static readonly Dictionary<string, string> KindNames = new()
    {
        ["statement"] = "كشف حساب", ["report_now"] = "تقرير فوري", ["report_schedule"] = "جدولة تقرير", ["vehicles_import"] = "إضافة مركبات",
        ["wallets"] = "أرصدة المحافظ", ["transfer"] = "توزيع رصيد", ["chat"] = "محادثة",
        ["portal_view"] = "خدمة من البوابة", ["portal_action"] = "إجراء في البوابة"
    };
    public static string StatusLabel(string s) => s switch
    {
        "preview" => "معاينة — لم يُنفّذ بعد",
        "queued" or "running" => "قيد التنفيذ",
        "completed" => "مكتملة",
        "partial" => "اكتملت جزئيًا",
        "failed" => "متعثرة",
        "cancelled" => "ملغاة",
        _ => s
    };

    public async Task<Request> NewAsync(UserCtx u, string kind, string source, string? text, string resolvedBy, CancellationToken ct)
    {
        var r = new Request
        {
            Id = Guid.NewGuid(), Ref = Ids.Short("MF-"), CompanyId = u.CompanyId, UserId = u.UserId, UserName = u.S.UserName, Kind = kind,
            Source = source, InputText = text, ResolvedBy = resolvedBy, Status = "running", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
        };
        db.Requests.Add(r);
        await db.SaveChangesAsync(ct);
        return r;
    }

    public async Task<Request> GetOwnAsync(UserCtx u, Guid id, CancellationToken ct) =>
        await db.Requests.FirstOrDefaultAsync(r => r.Id == id && r.CompanyId == u.CompanyId && r.UserId == u.UserId, ct)
        ?? throw new AppError(404, "not_found", "الطلب غير موجود");

    public static object View(Request r) => new
    {
        id = r.Id, @ref = r.Ref, kind = r.Kind, kindName = KindNames.GetValueOrDefault(r.Kind, r.Kind), status = r.Status, statusLabel = StatusLabel(r.Status),
        syarahRef = r.SyarahRef, error = r.Error, createdAt = r.CreatedAt, completedAt = r.CompletedAt, resolvedBy = r.ResolvedBy
    };

    /// <summary>انتقال ذري للحالة (مثلًا معاينة ← قيد التنفيذ): نقرتان متزامنتان على «اعتمد» لا تنفذان مرتين</summary>
    public async Task ClaimAsync(Request r, string from, string to, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var n = await db.Requests.Where(x => x.Id == r.Id && x.Status == from).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, to).SetProperty(x => x.UpdatedAt, now), ct);
        if (n == 0) throw new AppError(409, "already_confirmed", "اعتُمد هذا الطلب مسبقًا — لن يُنفّذ مرتين.");
        db.Entry(r).Property(x => x.Status).OriginalValue = to; r.Status = to; r.UpdatedAt = now;
    }

    public void MarkUseful(Request r, DateTimeOffset started)
    {
        r.FirstUsefulMs ??= (int)(DateTimeOffset.UtcNow - started).TotalMilliseconds;
    }
    public void Complete(Request r, string? syarahRef, object? result)
    {
        r.Status = "completed"; r.SyarahRef = syarahRef ?? r.SyarahRef; r.ResultJson = result is null ? r.ResultJson : Json.S(result);
        r.CompletedAt = DateTimeOffset.UtcNow; r.UpdatedAt = DateTimeOffset.UtcNow; r.Error = null; r.ErrorStep = null;
    }
    public void Fail(Request r, string step, string error)
    {
        r.Status = "failed"; r.ErrorStep = step; r.Error = error; r.UpdatedAt = DateTimeOffset.UtcNow;
    }
}
