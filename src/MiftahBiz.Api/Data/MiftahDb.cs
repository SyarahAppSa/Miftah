using Microsoft.EntityFrameworkCore;

namespace MiftahBiz.Api.Data;

/// <summary>
/// قاعدة بيانات «مفتاح للشركات» (PostgreSQL). لا تحوي أرصدة ولا حركات ولا مركبات — مرجعها سيارة آب.
/// تحوي: إعدادات الشركات في التجربة، الجلسات، الطلبات وخطواتها، دفعات الاستيراد، جداول التقارير وتشغيلاتها،
/// الرسائل الصادرة، استدعاءات النماذج وتكلفتها، مفاتيح التشغيل، فحوص التكامل، وسجل الإجراءات.
/// </summary>
public class MiftahDb(DbContextOptions<MiftahDb> o) : DbContext(o), Microsoft.AspNetCore.DataProtection.EntityFrameworkCore.IDataProtectionKeyContext
{
    public DbSet<CompanySettings> Companies => Set<CompanySettings>();
    public DbSet<Session> Sessions => Set<Session>();
    public DbSet<Request> Requests => Set<Request>();
    public DbSet<RequestStep> Steps => Set<RequestStep>();
    public DbSet<ImportBatch> ImportBatches => Set<ImportBatch>();
    public DbSet<ImportRow> ImportRows => Set<ImportRow>();
    public DbSet<ReportSchedule> Schedules => Set<ReportSchedule>();
    public DbSet<ReportRun> ReportRuns => Set<ReportRun>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();
    public DbSet<AiCall> AiCalls => Set<AiCall>();
    public DbSet<ControlFlag> Controls => Set<ControlFlag>();
    public DbSet<HealthCheck> HealthChecks => Set<HealthCheck>();
    public DbSet<AuditEntry> Audit => Set<AuditEntry>();
    public DbSet<Staff> Staff => Set<Staff>();
    public DbSet<TestInboxItem> TestInbox => Set<TestInboxItem>();
    /// <summary>مفاتيح حماية الكوكيز محفوظة في القاعدة: إعادة التشغيل أو النشر لا تُخرج الموظفين</summary>
    public DbSet<Microsoft.AspNetCore.DataProtection.EntityFrameworkCore.DataProtectionKey> DataProtectionKeys => Set<Microsoft.AspNetCore.DataProtection.EntityFrameworkCore.DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<CompanySettings>().Property(x => x.CostCapSar).HasPrecision(12, 2);
        b.Entity<Session>().HasIndex(x => x.TokenHash).IsUnique();
        b.Entity<Request>().HasIndex(x => x.Ref).IsUnique();
        b.Entity<Request>().HasIndex(x => new { x.CompanyId, x.CreatedAt });
        b.Entity<Request>().HasIndex(x => x.Status);
        b.Entity<Request>().Property(x => x.AiCostSar).HasPrecision(12, 5);
        b.Entity<Request>().Property(x => x.MsgCostSar).HasPrecision(12, 5);
        b.Entity<RequestStep>().HasIndex(x => new { x.RequestId, x.Seq });
        b.Entity<RequestStep>().HasIndex(x => x.IdempotencyKey).IsUnique();
        b.Entity<ImportRow>().HasIndex(x => new { x.BatchId, x.RowNo }).IsUnique();
        b.Entity<ImportRow>().HasIndex(x => x.Status);
        b.Entity<ImportRow>().Property(x => x.LimitAmount).HasPrecision(10, 2);
        b.Entity<ReportSchedule>().HasIndex(x => new { x.Status, x.NextRunAt });
        b.Entity<ReportRun>().HasIndex(x => new { x.ScheduleId, x.PeriodKey }).IsUnique();
        b.Entity<OutboxMessage>().HasIndex(x => x.DedupeKey).IsUnique();
        b.Entity<OutboxMessage>().HasIndex(x => x.Status);
        b.Entity<OutboxMessage>().Property(x => x.CostSar).HasPrecision(12, 5);
        b.Entity<AiCall>().Property(x => x.CostSar).HasPrecision(12, 6);
        b.Entity<AiCall>().HasIndex(x => new { x.CompanyId, x.At });
        b.Entity<ControlFlag>().HasKey(x => x.Key);
        b.Entity<HealthCheck>().HasKey(x => x.Name);
        b.Entity<AuditEntry>().HasIndex(x => x.At);
        b.Entity<TestInboxItem>().HasIndex(x => x.DedupeKey).IsUnique();
    }
}

/// <summary>شركة في التجربة: التفعيل، الخدمات المتاحة، سقف التكلفة الشهري، وسياسة الذكاء الاصطناعي</summary>
public class CompanySettings
{
    public string Id { get; set; } = "";            // رقم الشركة في سيارة آب
    public string Name { get; set; } = "";
    public bool PilotEnabled { get; set; }
    public string Services { get; set; } = "statement,reports,vehicles,drivers,transfers";
    public decimal CostCapSar { get; set; } = 150;
    public bool AllowAi { get; set; } = true;
    public bool AllowAiFallback { get; set; } = true;
    public DateTimeOffset? PilotStartedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public bool Has(string service) => Services.Split(',', StringSplitOptions.RemoveEmptyEntries).Contains(service);
}

/// <summary>جلسة مفتاح داخل البوابة. الهوية والصلاحيات منسوخة من سيارة آب وتُعاد مطابقتها دوريًا</summary>
public class Session
{
    public Guid Id { get; set; }
    public string TokenHash { get; set; } = "";
    public string UserId { get; set; } = "";
    public string UserName { get; set; } = "";
    public string Role { get; set; } = "";
    public string CompanyId { get; set; } = "";
    public string CompanyName { get; set; } = "";
    public string Permissions { get; set; } = "";      // مفصولة بفواصل
    public string? BranchScope { get; set; }            // null = كل الفروع
    public string BranchesJson { get; set; } = "[]";    // الفروع المتاحة له [{id,name,city}]
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset VerifiedAt { get; set; }
}

/// <summary>
/// طلب العميل: من أول رسالة/زر حتى النتيجة. الحالة: preview (معاينة) ← queued/running (قيد التنفيذ) ← completed (محفوظة)
/// أو partial/failed/cancelled. SyarahRef رقم العملية من سيارة آب متى توفر.
/// </summary>
public class Request
{
    public Guid Id { get; set; }
    public string Ref { get; set; } = "";
    public string CompanyId { get; set; } = "";
    public string UserId { get; set; } = "";
    public string UserName { get; set; } = "";
    public string Kind { get; set; } = "";              // statement | report_now | report_schedule | vehicles_import | wallets | transfer | chat
    public string Source { get; set; } = "button";      // button | text
    public string? InputText { get; set; }
    public string Status { get; set; } = "preview";
    public string? ParamsJson { get; set; }
    public string? ResultJson { get; set; }
    public string? SyarahRef { get; set; }
    public string? Error { get; set; }
    public string? ErrorStep { get; set; }
    public string ResolvedBy { get; set; } = "button";  // button | rules | ai | none
    public string? AiProvider { get; set; }
    public decimal AiCostSar { get; set; }
    public decimal MsgCostSar { get; set; }
    public int? FirstUsefulMs { get; set; }
    public bool? Reconciled { get; set; }
    public int Units { get; set; } = 1;                 // للمركبات: عدد الصفوف المحفوظة (لحساب الوقت الموفر)
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

/// <summary>خطوة قابلة للاستئناف بمفتاح منع تكرار ثابت (مثل تنفيذ التوزيع في سيارة آب)</summary>
public class RequestStep
{
    public long Id { get; set; }
    public Guid RequestId { get; set; }
    public int Seq { get; set; }
    public string Name { get; set; } = "";
    public string Status { get; set; } = "pending";     // pending | sending | done | failed | unknown
    public string IdempotencyKey { get; set; } = "";
    public int Attempts { get; set; }
    public string? Error { get; set; }
    public string? OutputJson { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
}

public class ImportBatch
{
    public Guid Id { get; set; }
    public Guid RequestId { get; set; }
    public string CompanyId { get; set; } = "";
    public string UserId { get; set; } = "";
    public string FileName { get; set; } = "";
    public string HeadersJson { get; set; } = "[]";
    public string MappingJson { get; set; } = "{}";
    public string DefaultsJson { get; set; } = "{}";
    public string Status { get; set; } = "draft";       // draft | running | completed | partial | failed
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ConfirmedAt { get; set; }
}

public class ImportRow
{
    public long Id { get; set; }
    public Guid BatchId { get; set; }
    public int RowNo { get; set; }
    public string RawJson { get; set; } = "[]";
    /// <summary>حقول المركبة بأسماء نموذج سيارة آب (code، plateNumber، vin…) — بلا بيانات السائق</summary>
    public string DataJson { get; set; } = "{}";
    public string PlateDisplay { get; set; } = "";
    public string Plate { get; set; } = "";
    public string? BranchId { get; set; }
    public string? FuelType { get; set; }
    public string? LimitPeriod { get; set; }
    public decimal? LimitAmount { get; set; }
    public string? Make { get; set; }
    /// <summary>valid | duplicate | exists | invalid | queued | sending | saved | failed</summary>
    public string Status { get; set; } = "invalid";
    public string? Issues { get; set; }
    public int Revision { get; set; }
    public int Attempts { get; set; }
    public string? SyarahVehicleId { get; set; }
    public string? OperationRef { get; set; }
    public string? Error { get; set; }
    public bool Retryable { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    public string IdempotencyKey => $"imp-{BatchId:N}-{RowNo}-r{Revision}";
}

public class ReportSchedule
{
    public Guid Id { get; set; }
    public string Ref { get; set; } = "";
    public Guid RequestId { get; set; }
    public string CompanyId { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public string CreatedByName { get; set; } = "";
    public string Frequency { get; set; } = "weekly";   // daily | weekly | monthly
    public int DayOfWeek { get; set; }                  // 0 = الأحد
    public int DayOfMonth { get; set; } = 1;
    public string TimeOfDay { get; set; } = "08:00";    // بتوقيت الرياض
    public string Channel { get; set; } = "email";      // email | whatsapp
    public string? VehiclePlate { get; set; }            // تقرير مركبة واحدة (اللوحة كما في سيارة آب)
    public string RecipientsJson { get; set; } = "[]";  // [{id,name,address,channel}]
    public string? BranchId { get; set; }
    public string Status { get; set; } = "active";      // active | paused | stopped
    public string? PausedReason { get; set; }
    public DateTimeOffset NextRunAt { get; set; }
    public DateTimeOffset? LastRunAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class ReportRun
{
    public long Id { get; set; }
    public Guid? ScheduleId { get; set; }
    public Guid? RequestId { get; set; }
    public string CompanyId { get; set; } = "";
    public string PeriodKey { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Status { get; set; } = "pending";     // pending | sent | failed | skipped
    public int Attempts { get; set; }
    public string? TotalsJson { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DoneAt { get; set; }
}

public class OutboxMessage
{
    public long Id { get; set; }
    public string DedupeKey { get; set; } = "";
    public string? CompanyId { get; set; }
    public Guid? RequestId { get; set; }
    public long? ReportRunId { get; set; }
    public string Channel { get; set; } = "email";
    public string To { get; set; } = "";
    public string? Subject { get; set; }
    public string Body { get; set; } = "";
    public string Status { get; set; } = "pending";     // pending | sending | sent | failed | unknown
    public int Attempts { get; set; }
    public string? ProviderRef { get; set; }
    public string? Error { get; set; }
    public decimal CostSar { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? SendingAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
}

public class AiCall
{
    public long Id { get; set; }
    public Guid? RequestId { get; set; }
    public string? CompanyId { get; set; }
    public string Provider { get; set; } = "";
    public string Model { get; set; } = "";
    public bool Ok { get; set; }
    public bool Fallback { get; set; }
    public int Ms { get; set; }
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public decimal CostSar { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset At { get; set; }
}

public class ControlFlag { public string Key { get; set; } = ""; public string Value { get; set; } = ""; public string? Reason { get; set; } public string? UpdatedBy { get; set; } public DateTimeOffset UpdatedAt { get; set; } }
public class HealthCheck { public string Name { get; set; } = ""; public bool Ok { get; set; } public string? Detail { get; set; } public int Ms { get; set; } public DateTimeOffset At { get; set; } public DateTimeOffset? LastOkAt { get; set; } }
public class AuditEntry { public long Id { get; set; } public DateTimeOffset At { get; set; } public string Actor { get; set; } = ""; public string? Role { get; set; } public string Action { get; set; } = ""; public string? Target { get; set; } public string? CompanyId { get; set; } public string? Reason { get; set; } public string Result { get; set; } = "ok"; public string? Detail { get; set; } }
public class Staff { public string Id { get; set; } = ""; public string Name { get; set; } = ""; public string Role { get; set; } = "support"; public string? KeyHash { get; set; } public bool Active { get; set; } = true; }
/// <summary>صندوق مستلم الاختبار: ما «وصل» فعلًا عندما لا يكون مزود إيميل/واتساب حقيقي مضبوطًا</summary>
public class TestInboxItem { public long Id { get; set; } public string DedupeKey { get; set; } = ""; public string Channel { get; set; } = ""; public string To { get; set; } = ""; public string? Subject { get; set; } public string Body { get; set; } = ""; public DateTimeOffset At { get; set; } }
