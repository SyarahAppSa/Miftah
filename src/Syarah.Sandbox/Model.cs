using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace Syarah.Sandbox;

/// <summary>
/// بيانات بيئة سيارة آب التجريبية: الشركات والفروع والمستخدمون وصلاحياتهم، دفتر الحركات المالية (شحن، تعبئة، توزيع)،
/// المركبات، المستلمون المعتمدون، رموز فتح مفتاح من البوابة، وسجل العمليات بمفتاح منع التكرار.
/// كلها بيانات اصطناعية. البوابة الحقيقية تبقى المرجع عند الربط الفعلي.
/// </summary>
public class SandboxDb(DbContextOptions<SandboxDb> o) : DbContext(o)
{
    public static string? Schema;
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<PortalUser> Users => Set<PortalUser>();
    public DbSet<Txn> Txns => Set<Txn>();
    public DbSet<Vehicle> Vehicles => Set<Vehicle>();
    public DbSet<Recipient> Recipients => Set<Recipient>();
    public DbSet<LaunchCode> LaunchCodes => Set<LaunchCode>();
    public DbSet<Operation> Operations => Set<Operation>();
    public DbSet<ConsumptionGroup> Groups => Set<ConsumptionGroup>();
    public DbSet<Driver> Drivers => Set<Driver>();
    public DbSet<VehicleMove> Moves => Set<VehicleMove>();
    public DbSet<LimitChange> Limits => Set<LimitChange>();
    public DbSet<Station> Stations => Set<Station>();
    public DbSet<StationBan> Bans => Set<StationBan>();
    public DbSet<Trip> Trips => Set<Trip>();
    public DbSet<SupportTicket> Tickets => Set<SupportTicket>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        if (Schema is not null) b.HasDefaultSchema(Schema);
        b.Entity<Txn>().HasIndex(x => new { x.CompanyId, x.At });
        b.Entity<Txn>().Property(x => x.Amount).HasPrecision(14, 2);
        b.Entity<Txn>().Property(x => x.Liters).HasPrecision(10, 2);
        b.Entity<Vehicle>().HasIndex(x => new { x.CompanyId, x.Plate }).IsUnique();
        b.Entity<LaunchCode>().HasKey(x => x.Code);
        b.Entity<Operation>().HasKey(x => x.Key);
        b.Entity<ConsumptionGroup>().Property(x => x.MonthlyLimit).HasPrecision(12, 2);
        b.Entity<LimitChange>().Property(x => x.OldValue).HasPrecision(12, 2);
        b.Entity<LimitChange>().Property(x => x.NewValue).HasPrecision(12, 2);
        b.Entity<Trip>().Property(x => x.Km).HasPrecision(8, 1);
        b.Entity<Station>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<StationBan>().HasIndex(x => new { x.CompanyId, x.StationId }).IsUnique();
        b.Entity<Trip>().HasIndex(x => new { x.CompanyId, x.StartAt });
    }
}

public class Company { public string Id { get; set; } = ""; public string Name { get; set; } = ""; public string Cr { get; set; } = ""; public bool EmailEnabled { get; set; } = true; public bool WhatsappEnabled { get; set; } }
public class Branch { public string Id { get; set; } = ""; public string CompanyId { get; set; } = ""; public string Name { get; set; } = ""; public string City { get; set; } = ""; }
public class PortalUser
{
    public string Id { get; set; } = ""; public string CompanyId { get; set; } = ""; public string Name { get; set; } = "";
    public string Email { get; set; } = ""; public string Phone { get; set; } = ""; public string Role { get; set; } = "";
    /// <summary>صلاحيات مفصولة بفواصل كما تعتمدها البوابة</summary>
    public string Permissions { get; set; } = "";
    /// <summary>نطاق الفروع: فارغ = كل فروع الشركة</summary>
    public string? BranchIds { get; set; }
    public bool Active { get; set; } = true;
    public string PasswordHash { get; set; } = "";
    public string[] Perms() => Permissions.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    public string[]? Scope() => string.IsNullOrEmpty(BranchIds) ? null : BranchIds.Split(',', StringSplitOptions.RemoveEmptyEntries);
}
/// <summary>حركة مالية. المبلغ موجب دائمًا والاتجاه من النوع: topup/refund/transfer_in دائن، fuel/transfer_out مدين</summary>
public class Txn
{
    public long Id { get; set; } public string CompanyId { get; set; } = ""; public string? BranchId { get; set; } public string? VehicleId { get; set; }
    public string Kind { get; set; } = ""; public DateTimeOffset At { get; set; } public decimal Amount { get; set; } public decimal Liters { get; set; }
    public string? Station { get; set; } public string Ref { get; set; } = ""; public string Description { get; set; } = "";
    public static readonly string[] CreditKinds = ["topup", "refund", "transfer_in"];
}
public class Vehicle
{
    public string Id { get; set; } = ""; public string CompanyId { get; set; } = ""; public string BranchId { get; set; } = "";
    public string Plate { get; set; } = ""; public string PlateDisplay { get; set; } = ""; public string FuelType { get; set; } = "gasoline91";
    public string Status { get; set; } = "active";
    public string? Make { get; set; } public DateTimeOffset CreatedAt { get; set; } public string? CreatedBy { get; set; } public string? Source { get; set; }
    // حقول نموذج استيراد المركبات في سيارة آب
    public string Code { get; set; } = ""; public string? NameAr { get; set; } public string? NameEn { get; set; }
    public string PlateNumber { get; set; } = ""; public string PlateLetters { get; set; } = "";
    public string VehicleType { get; set; } = "خصوصي"; public string WorkDays { get; set; } = "1,2,3,4,5"; public string ConsumptionMethod { get; set; } = "group";
    public int? ManufacturerId { get; set; } public int? ModelId { get; set; } public string? Color { get; set; }
    public string Vin { get; set; } = ""; public string? InternalNo { get; set; } public int? Year { get; set; }
    public decimal? TankCapacity { get; set; } public decimal? ConsumptionRate { get; set; } public long? Odometer { get; set; } public bool QrEnabled { get; set; }
    public int? GroupId { get; set; }
}
public class Recipient { public int Id { get; set; } public string CompanyId { get; set; } = ""; public string Name { get; set; } = ""; public string Channel { get; set; } = "email"; public string Address { get; set; } = ""; public bool Verified { get; set; } public string? UserId { get; set; } }
public class LaunchCode { public string Code { get; set; } = ""; public string UserId { get; set; } = ""; public DateTimeOffset ExpiresAt { get; set; } public bool Used { get; set; } }
/// <summary>سجل منع التكرار: نفس المفتاح يعيد نفس النتيجة، ويمكن الاستعلام عنه بعد انقطاع الرد</summary>
public class Operation { public string Key { get; set; } = ""; public string CompanyId { get; set; } = ""; public string Kind { get; set; } = ""; public string RequestHash { get; set; } = ""; public int Status { get; set; } public string ResponseJson { get; set; } = ""; public string OperationRef { get; set; } = ""; public DateTimeOffset At { get; set; } }

public static class Perm
{
    public const string StatementView = "statement.view", StatementDownload = "statement.download", ReportsView = "reports.view", ReportsSchedule = "reports.schedule",
        VehiclesView = "vehicles.view", VehiclesCreate = "vehicles.create", WalletView = "wallet.view", BalanceTransfer = "balance.transfer",
        DriversView = "drivers.view", DriversManage = "drivers.manage", StationsManage = "stations.manage", TripsView = "trips.view", InvoicesView = "invoices.view",
        UsersView = "users.view", SupportCreate = "support.create";
    public static readonly string All = string.Join(',', StatementView, StatementDownload, ReportsView, ReportsSchedule, VehiclesView, VehiclesCreate, WalletView, BalanceTransfer,
        DriversView, DriversManage, StationsManage, TripsView, InvoicesView, UsersView, SupportCreate);
}

public static class Riyadh
{
    public static readonly TimeSpan Offset = TimeSpan.FromHours(3);
    public static DateTimeOffset StartOf(DateOnly d) => new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), Offset).ToUniversalTime();
    public static DateOnly Today() => DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(Offset).DateTime);
}

public static class Plates
{
    /// <summary>توحيد اللوحة: أرقام لاتينية، بلا مسافات أو شرطات</summary>
    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var sb = new StringBuilder();
        foreach (var ch in raw.Trim())
        {
            if (ch is >= '٠' and <= '٩') sb.Append((char)('0' + (ch - '٠')));
            else if (ch is >= '۰' and <= '۹') sb.Append((char)('0' + (ch - '۰')));
            else if (ch == 'ـ') continue;
            else if (char.IsLetterOrDigit(ch)) sb.Append(char.ToUpperInvariant(ch));
        }
        return sb.ToString();
    }
    /// <summary>للبحث: توحيد اللوحة + توحيد الألف والتاء المربوطة والياء</summary>
    public static string Fold(string? raw) => Normalize(raw).Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا').Replace('ة', 'ه').Replace('ى', 'ي');
}

public static class Pw { public static string Hash(string p) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("sbx:" + p))); }

public static class Seed
{
    public const string DemoPassword = "Syarah@2026";
    static readonly (string fuel, decimal price)[] Prices = [("gasoline91", 2.18m), ("gasoline95", 2.33m), ("diesel", 1.66m)];
    public static decimal PriceOf(string fuel) => Prices.First(p => p.fuel == fuel).price;

    public static async Task RunAsync(SandboxDb db)
    {
        if (await db.Companies.AnyAsync()) return;
        var rnd = new Random(42);
        var pw = Pw.Hash(DemoPassword);
        void Co(string id, string name, string cr, bool wa, (string id, string name, string city)[] branches)
        {
            db.Companies.Add(new Company { Id = id, Name = name, Cr = cr, WhatsappEnabled = wa });
            foreach (var br in branches) db.Branches.Add(new Branch { Id = br.id, CompanyId = id, Name = br.name, City = br.city });
        }
        Co("C-1001", "شركة النخبة للنقل", "1010456789", true, [("B-11", "فرع الرياض", "الرياض"), ("B-12", "فرع جدة", "جدة"), ("B-13", "فرع الدمام", "الدمام")]);
        Co("C-1002", "مؤسسة الرواد للتوزيع", "1010987654", false, [("B-21", "فرع الرياض", "الرياض"), ("B-22", "فرع القصيم", "بريدة")]);
        Co("C-1003", "شركة الأفق للمقاولات", "4030111222", true, [("B-31", "فرع مكة", "مكة المكرمة")]);

        string fin = string.Join(',', Perm.StatementView, Perm.StatementDownload, Perm.ReportsView, Perm.ReportsSchedule, Perm.WalletView, Perm.VehiclesView, Perm.InvoicesView, Perm.SupportCreate);
        string mgr = string.Join(',', Perm.StatementView, Perm.ReportsView, Perm.ReportsSchedule, Perm.VehiclesView, Perm.VehiclesCreate, Perm.WalletView, Perm.DriversView, Perm.DriversManage, Perm.TripsView, Perm.SupportCreate);
        void U(string id, string co, string name, string role, string perms, string? branches, string email, string phone) =>
            db.Users.Add(new PortalUser { Id = id, CompanyId = co, Name = name, Role = role, Permissions = perms, BranchIds = branches, Email = email, Phone = phone, PasswordHash = pw });
        U("U-1001", "C-1001", "نورة الشهري", "مالك الحساب", Perm.All, null, "noura@nukhba.test", "+966500001001");
        U("U-1002", "C-1001", "خالد العتيبي", "موظف مالية", fin, null, "khalid@nukhba.test", "+966500001002");
        U("U-1003", "C-1001", "فهد الزهراني", "مدير فرع جدة", mgr, "B-12", "fahad@nukhba.test", "+966500001003");
        U("U-1004", "C-1001", "سارة القحطاني", "اطلاع فقط", Perm.ReportsView, null, "sara@nukhba.test", "+966500001004");
        U("U-2001", "C-1002", "ماجد الدوسري", "مالك الحساب", Perm.All, null, "majed@rowad.test", "+966500002001");
        U("U-3001", "C-1003", "ريم الحربي", "مالك الحساب", Perm.All, null, "reem@ofoq.test", "+966500003001");

        int rid = 0;
        void R(string co, string name, string ch, string addr, bool ok, string? uid = null) => db.Recipients.Add(new Recipient { Id = ++rid, CompanyId = co, Name = name, Channel = ch, Address = addr, Verified = ok, UserId = uid });
        R("C-1001", "نورة الشهري", "email", "noura@nukhba.test", true, "U-1001");
        R("C-1001", "خالد العتيبي", "email", "khalid@nukhba.test", true, "U-1002");
        R("C-1001", "خالد العتيبي", "whatsapp", "+966500001002", true, "U-1002");
        R("C-1001", "فهد الزهراني", "email", "fahad@nukhba.test", true, "U-1003");
        R("C-1001", "الإدارة المالية (غير مؤكد)", "email", "finance@nukhba.test", false);
        R("C-1002", "ماجد الدوسري", "email", "majed@rowad.test", true, "U-2001");
        R("C-1003", "ريم الحربي", "email", "reem@ofoq.test", true, "U-3001");

        // المركبات
        string[] letters = ["أ ب ج", "ر س ص", "ط ع ق", "ك ل م", "ن ه و", "ي د ب"];
        var vehicles = new List<Vehicle>();
        int vno = 0;
        foreach (var (co, br, n) in new[] { ("C-1001", "B-11", 9), ("C-1001", "B-12", 7), ("C-1001", "B-13", 5), ("C-1002", "B-21", 6), ("C-1002", "B-22", 4), ("C-1003", "B-31", 5) })
            for (var i = 0; i < n; i++)
            {
                var disp = $"{letters[rnd.Next(letters.Length)]} {rnd.Next(1000, 9999)}";
                var fuel = Prices[rnd.Next(3)].fuel;
                var parts = disp.Split(' ');
                var v = new Vehicle { Id = $"V-{++vno + 5000}", CompanyId = co, BranchId = br, PlateDisplay = disp, Plate = Plates.Normalize(disp), FuelType = fuel, Make = new[] { "تويوتا هايلكس", "إيسوزو", "هيونداي اكسنت", "نيسان باترول" }[rnd.Next(4)], CreatedAt = DateTimeOffset.UtcNow.AddMonths(-6),
                    Code = $"{br}-V{i + 1:00}", PlateNumber = parts[^1], PlateLetters = string.Join(",", parts[..^1]), VehicleType = new[] { "خصوصي", "نقل", "شاحنة", "فان" }[rnd.Next(4)],
                    Vin = $"SBX{co[2..]}{br[2..]}{vno:0000}".PadRight(17, '7')[..17] };
                if (vehicles.Any(x => x.CompanyId == co && x.Plate == v.Plate)) { i--; vno--; continue; }
                vehicles.Add(v);
            }
        db.Vehicles.AddRange(vehicles);

        // دفتر الحركات: من بداية يوليو ٢٠٢٦ حتى اليوم — شحن شهري للمحفظة الرئيسية، توزيع على الفروع، ثم تعبئات
        var start = new DateOnly(2026, 7, 1);
        var today = Riyadh.Today();
        string[] stations = ["محطة ساسكو - طريق الملك فهد", "محطة الدريس - التحلية", "محطة نفط - الحرمين", "محطة المحروقات - الخبر", "محطة الدريس - بريدة", "محطة ساسكو - العزيزية"];
        var txns = new List<Txn>();
        int refNo = 700000;
        string Ref() => "TX-" + (++refNo);
        foreach (var co in new[] { "C-1001", "C-1002", "C-1003" })
        {
            var brs = vehicles.Where(v => v.CompanyId == co).Select(v => v.BranchId).Distinct().ToList();
            for (var m = start; m <= today; m = m.AddMonths(1))
            {
                var topup = co == "C-1001" ? 60000m : co == "C-1002" ? 25000m : 15000m;
                var at = Riyadh.StartOf(m).AddHours(9);
                if (at > DateTimeOffset.UtcNow) break;
                txns.Add(new Txn { CompanyId = co, Kind = "topup", At = at, Amount = topup, Ref = Ref(), Description = "شحن رصيد عبر تحويل بنكي" });
                foreach (var b in brs)
                {
                    var share = Math.Round(topup * 0.8m / brs.Count, 2);
                    var ta = at.AddMinutes(30);
                    var r = Ref();
                    txns.Add(new Txn { CompanyId = co, BranchId = null, Kind = "transfer_out", At = ta, Amount = share, Ref = r, Description = "توزيع رصيد إلى " + b });
                    txns.Add(new Txn { CompanyId = co, BranchId = b, Kind = "transfer_in", At = ta, Amount = share, Ref = r, Description = "استلام رصيد من المحفظة الرئيسية" });
                }
            }
            foreach (var v in vehicles.Where(v => v.CompanyId == co))
            {
                var t = Riyadh.StartOf(start).AddHours(6 + rnd.Next(10));
                while (true)
                {
                    t = t.AddHours(36 + rnd.Next(60)).AddMinutes(rnd.Next(60));
                    if (t > DateTimeOffset.UtcNow.AddHours(-1)) break;
                    var liters = Math.Round(25m + (decimal)rnd.NextDouble() * 55m, 2);
                    var amount = Math.Round(liters * PriceOf(v.FuelType), 2);
                    txns.Add(new Txn { CompanyId = co, BranchId = v.BranchId, VehicleId = v.Id, Kind = "fuel", At = t, Amount = amount, Liters = liters, Station = stations[rnd.Next(stations.Length)], Ref = Ref(), Description = "تعبئة " + v.PlateDisplay });
                }
            }
            // مرتجع واحد كل شهر تقريبًا لإثبات احتساب الدائن غير الشحن
            var anyFuel = txns.Where(x => x.CompanyId == co && x.Kind == "fuel").OrderBy(x => x.At).Skip(5).FirstOrDefault();
            if (anyFuel is not null) txns.Add(new Txn { CompanyId = co, BranchId = anyFuel.BranchId, VehicleId = anyFuel.VehicleId, Kind = "refund", At = anyFuel.At.AddDays(1), Amount = 25.50m, Ref = Ref(), Description = "استرجاع فرق تعبئة" });
        }
        db.Txns.AddRange(txns.OrderBy(x => x.At));
        await db.SaveChangesAsync();
    }
}

/// <summary>أعطال قابلة للحقن في بيئة الاختبار: لكل مسار عدد مرات ونوع (before = قبل التنفيذ، after_commit = بعد التنفيذ وضياع الرد)</summary>
public static class Faults
{
    static readonly Dictionary<string, (string mode, int left)> map = new();
    public static void Set(string route, string mode, int count) { lock (map) { if (count <= 0) map.Remove(route); else map[route] = (mode, count); } }
    public static void Clear() { lock (map) map.Clear(); }
    public static bool Consume(string methodAndPath, out string mode)
    {
        lock (map)
        {
            foreach (var (k, v) in map)
                if (System.Text.RegularExpressions.Regex.IsMatch(methodAndPath, "^" + k + "$"))
                {
                    mode = v.mode;
                    if (v.left <= 1) map.Remove(k); else map[k] = (v.mode, v.left - 1);
                    return true;
                }
        }
        mode = ""; return false;
    }
}
