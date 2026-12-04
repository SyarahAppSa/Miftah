using Microsoft.EntityFrameworkCore;
using MiftahBiz.Api.Data;
using MiftahBiz.Api.Infra;
using MiftahBiz.Api.Syarah;

namespace MiftahBiz.Api.Auth;

/// <summary>هوية الموظف في الطلب الحالي كما أكدتها سيارة آب. كل قراءة أو إجراء يمر على Require/BranchFor</summary>
public class UserCtx
{
    public required Session S { get; init; }
    public required CompanySettings Company { get; init; }
    public string UserId => S.UserId;
    public string CompanyId => S.CompanyId;
    public string[] Perms => S.Permissions.Split(',', StringSplitOptions.RemoveEmptyEntries);
    public string[]? Scope => string.IsNullOrEmpty(S.BranchScope) ? null : S.BranchScope.Split(',');
    public List<Branch> Branches => Json.D<List<Branch>>(S.BranchesJson) ?? [];
    public bool Can(string p) => Perms.Contains(p);
    public void Require(string perm)
    {
        if (!Can(perm)) throw new AppError(403, "forbidden", Perm.Message(perm));
    }
    public void RequireService(string service)
    {
        if (!Company.Has(service)) throw new AppError(403, "service_off", "هذه الخدمة غير مفعّلة لشركتك في التجربة الحالية.");
    }
    /// <summary>يتحقق من الفرع المطلوب ضمن نطاق المستخدم. مدير الفرع بلا تحديد يُحصر في فرعه</summary>
    public string? BranchFor(string? requested)
    {
        if (string.IsNullOrEmpty(requested) || requested == "all")
        {
            if (Scope is null) return null;
            if (Scope.Length == 1) return Scope[0];
            throw new AppError(422, "branch_required", "حدد الفرع، صلاحيتك تشمل فروعًا محددة.");
        }
        if (requested == "main") { if (Scope is not null) throw new AppError(403, "out_of_scope", "المحفظة الرئيسية خارج نطاق صلاحيتك."); return "main"; }
        if (!Branches.Any(b => b.Id == requested)) throw new AppError(403, "out_of_scope", "هذا الفرع خارج نطاق صلاحيتك.");
        return requested;
    }
    public string ScopeLabel(string? branchId) => branchId is null ? "كل الشركة" : branchId == "main" ? "المحفظة الرئيسية" : Branches.FirstOrDefault(b => b.Id == branchId)?.Name ?? branchId;
}

public static class Perm
{
    public const string StatementView = "statement.view", StatementDownload = "statement.download", ReportsView = "reports.view", ReportsSchedule = "reports.schedule",
        VehiclesView = "vehicles.view", VehiclesCreate = "vehicles.create", WalletView = "wallet.view", BalanceTransfer = "balance.transfer";
    public static string Message(string p) => p switch
    {
        StatementView => "صلاحيتك في سيارة آب لا تشمل عرض كشف الحساب.",
        StatementDownload => "صلاحيتك تسمح بعرض الكشف فقط بدون تنزيله.",
        ReportsView => "صلاحيتك لا تشمل تقارير الاستهلاك.",
        ReportsSchedule => "صلاحيتك لا تشمل جدولة التقارير.",
        VehiclesCreate => "صلاحيتك لا تشمل إضافة المركبات.",
        WalletView => "صلاحيتك لا تشمل عرض أرصدة المحافظ.",
        BalanceTransfer => "صلاحيتك لا تشمل توزيع الرصيد.",
        _ => "لا تملك الصلاحية لهذا الإجراء."
    };
}

public class SessionService(MiftahDb db, ISyarahClient syarah, IConfiguration cfg)
{
    /// <summary>يستبدل رمز الفتح من البوابة بهوية موثقة من سيارة آب، ويصدر رمز جلسة لمفتاح</summary>
    public async Task<(string Token, Session S, CompanySettings C)> ExchangeAsync(string code, CancellationToken ct)
    {
        SyarahContext ctx;
        try { ctx = await syarah.ExchangeAsync(code, ct); }
        catch (SyarahRuleException) { throw new AppError(401, "invalid_launch", "انتهت صلاحية رابط الفتح. افتح مفتاح من البوابة مرة ثانية."); }
        var company = await db.Companies.FindAsync([ctx.Company.Id], ct);
        if (company is null)
        {
            company = new CompanySettings { Id = ctx.Company.Id, Name = ctx.Company.Name, PilotEnabled = false, CreatedAt = DateTimeOffset.UtcNow };
            db.Companies.Add(company);
        }
        company.Name = ctx.Company.Name;
        var token = Ids.Token();
        var s = new Session
        {
            Id = Guid.NewGuid(), TokenHash = Ids.Sha256(token), CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddHours(cfg.GetValue("Auth:SessionHours", 8)),
        };
        Apply(s, ctx);
        db.Sessions.Add(s);
        await db.SaveChangesAsync(ct);
        return (token, s, company);
    }
    static void Apply(Session s, SyarahContext ctx)
    {
        s.UserId = ctx.User.Id; s.UserName = ctx.User.Name; s.Role = ctx.User.Role;
        s.CompanyId = ctx.Company.Id; s.CompanyName = ctx.Company.Name;
        s.Permissions = string.Join(',', ctx.Permissions);
        s.BranchScope = ctx.BranchScope is null ? null : string.Join(',', ctx.BranchScope);
        s.BranchesJson = Json.S(ctx.Branches);
        s.VerifiedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>يقرأ الجلسة من Bearer، ويعيد مطابقة الصلاحيات مع سيارة آب كل Auth:ReverifySeconds</summary>
    public async Task<UserCtx?> ResolveAsync(string? token, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(token)) return null;
        var hash = Ids.Sha256(token);
        var s = await db.Sessions.FirstOrDefaultAsync(x => x.TokenHash == hash, ct);
        if (s is null || s.ExpiresAt < DateTimeOffset.UtcNow) return null;
        if (s.VerifiedAt < DateTimeOffset.UtcNow.AddSeconds(-cfg.GetValue("Auth:ReverifySeconds", 120)))
        {
            try
            {
                var ctx = await syarah.ContextAsync(s.UserId, ct);
                if (ctx is null || ctx.Company.Id != s.CompanyId) { s.ExpiresAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(ct); return null; }
                Apply(s, ctx);
                await db.SaveChangesAsync(ct);
            }
            catch (SyarahUnavailableException) { /* نستمر بآخر صلاحيات مؤكدة؛ سيارة آب تتحقق أيضًا عند كل استدعاء */ }
        }
        var company = await db.Companies.AsNoTracking().FirstAsync(c => c.Id == s.CompanyId, ct);
        return new UserCtx { S = s, Company = company };
    }
}
