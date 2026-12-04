using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using MiftahBiz.Api.Auth;
using MiftahBiz.Api.Data;
using MiftahBiz.Api.Infra;
using MiftahBiz.Api.Syarah;

namespace MiftahBiz.Api.Services;

public record ImportDefaults(string? FuelType, string? LimitPeriod, decimal? LimitAmount, string? BranchId);
public record ManualVehicle(string? Plate, string? BranchId, string? FuelType, decimal? LimitAmount, string? LimitPeriod, string? Make);
public record RowFix(string? Plate, string? BranchId, string? FuelType, string? LimitPeriod, decimal? LimitAmount);

/// <summary>
/// إضافة المركبات من Excel/CSV: مطابقة الأعمدة ← تصنيف الصفوف (صحيحة/مكررة/موجودة/تحتاج تصحيح) ← معاينة ← اعتماد ← حفظ كل صف
/// في سيارة آب بمفتاح منع تكرار ثابت ← نتيجة كل صف ← إعادة محاولة المتعثر فقط.
/// </summary>
public class ImportService(MiftahDb db, ISyarahClient syarah, Requests requests, Controls controls, AuditLog audit, IConfiguration cfg)
{
    public static readonly string[] Fields = ["plate", "branch", "fuel", "limit", "period", "make"];
    public static readonly Dictionary<string, string> FieldNames = new() { ["plate"] = "رقم اللوحة", ["branch"] = "الفرع", ["fuel"] = "نوع الوقود", ["limit"] = "حد الوقود (ريال)", ["period"] = "دورة الحد", ["make"] = "الطراز" };
    public static readonly Dictionary<string, string> FuelNames = new() { ["gasoline91"] = "بنزين 91", ["gasoline95"] = "بنزين 95", ["diesel"] = "ديزل" };
    public static readonly Dictionary<string, string> PeriodNames = new() { ["daily"] = "يومي", ["weekly"] = "أسبوعي", ["monthly"] = "شهري" };
    static readonly Dictionary<string, string[]> Synonyms = new()
    {
        ["plate"] = ["رقم اللوحه", "اللوحه", "لوحه", "رقم لوحه", "plate", "plate number", "plate no", "رقم المركبه"],
        ["branch"] = ["الفرع", "فرع", "branch", "المدينه", "الموقع"],
        ["fuel"] = ["نوع الوقود", "الوقود", "وقود", "fuel", "fuel type"],
        ["limit"] = ["الحد", "حد الوقود", "حد الصرف", "الحد الشهري", "المبلغ", "limit", "fuel limit", "الحد بالريال"],
        ["period"] = ["دوره الحد", "نوع الحد", "الفتره", "period", "limit period"],
        ["make"] = ["الماركه", "النوع", "الموديل", "الطراز", "make", "model"],
    };

    async Task GuardAsync(UserCtx u, CancellationToken ct)
    {
        u.RequireService("vehicles");
        if (!await controls.FeatureAsync("vehicles", ct)) throw new AppError(503, "feature_off", "إضافة المركبات متوقفة مؤقتًا. جرّب بعد قليل.");
        u.Require(Perm.VehiclesCreate);
    }

    public async Task<object> StartAsync(UserCtx u, CancellationToken ct)
    {
        await GuardAsync(u, ct);
        return new { type = "import_start", fields = FieldNames, fuels = FuelNames, periods = PeriodNames, branches = u.Branches, maxRows = MaxRows, maxManual = MaxManual, defaultBranch = u.Scope?.Length == 1 ? u.Scope[0] : null };
    }
    int MaxRows => cfg.GetValue("Import:MaxRows", 200);
    int MaxManual => cfg.GetValue("Import:MaxManual", 20);

    public const string ManualName = "إضافة يدوية";
    // إضافة يدوية بلا Excel: نفس مسار الدفعة (تحقق، مكررة/موجودة، معاينة، اعتماد، نتيجة لكل مركبة، إعادة المتعثر)
    public async Task<object> ManualAsync(UserCtx u, Request r, List<ManualVehicle> list, CancellationToken ct)
    {
        await GuardAsync(u, ct);
        list = list.Where(v => !string.IsNullOrWhiteSpace(v.Plate)).ToList();
        if (list.Count == 0) throw new AppError(422, "empty", "اكتب رقم لوحة مركبة واحدة على الأقل.");
        if (list.Count > MaxManual) throw new AppError(422, "too_many_rows", $"الإضافة اليدوية حتى {MaxManual} مركبة. للأكثر ارفع ملف Excel (حتى {MaxRows} مركبة).");
        string[] headers = [.. Fields.Select(f => FieldNames[f])];
        var rows = list.Select(v => new[] { v.Plate!.Trim(), v.BranchId ?? "", v.FuelType is { } f && FuelNames.TryGetValue(f, out var fn) ? fn : v.FuelType ?? "", v.LimitAmount?.ToString(CultureInfo.InvariantCulture) ?? "", v.LimitPeriod is { } p && PeriodNames.TryGetValue(p, out var pn) ? pn : v.LimitPeriod ?? "", v.Make?.Trim() ?? "" }).ToList();
        return await CreateBatchAsync(u, r, ManualName, headers, Fields.Select((f, i) => (f, i)).ToDictionary(x => x.f, x => x.i), rows, 1, ct);
    }

    async Task<object> CreateBatchAsync(UserCtx u, Request r, string fileName, string[] headers, Dictionary<string, int> mapping, List<string[]> rows, int firstRowNo, CancellationToken ct)
    {
        var batch = new ImportBatch
        {
            Id = Guid.NewGuid(), RequestId = r.Id, CompanyId = u.CompanyId, UserId = u.UserId, FileName = fileName[..Math.Min(120, fileName.Length)],
            HeadersJson = Json.S(headers), MappingJson = Json.S(mapping), DefaultsJson = Json.S(new ImportDefaults("gasoline91", "monthly", 1000, u.Scope?.Length == 1 ? u.Scope[0] : null)), CreatedAt = DateTimeOffset.UtcNow
        };
        db.ImportBatches.Add(batch);
        for (var i = 0; i < rows.Count; i++)
            db.ImportRows.Add(new ImportRow { BatchId = batch.Id, RowNo = i + firstRowNo, RawJson = Json.S(rows[i]) });
        r.Status = "preview"; r.ParamsJson = Json.S(new { batchId = batch.Id, file = batch.FileName });
        await db.SaveChangesAsync(ct);
        await RevalidateAsync(u, batch, ct);
        requests.MarkUseful(r, r.CreatedAt);
        await db.SaveChangesAsync(ct);
        return await ViewAsync(u, batch.Id, ct);
    }

    public async Task<object> UploadAsync(UserCtx u, Request r, IFormFile file, CancellationToken ct)
    {
        await GuardAsync(u, ct);
        if (file.Length == 0 || file.Length > cfg.GetValue("Import:MaxBytes", 2_000_000)) throw new AppError(413, "file_size", "حجم الملف غير مقبول (الحد 2 ميجابايت).");
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        List<string[]> table;
        await using (var st = file.OpenReadStream())
        {
            using var ms = new MemoryStream(); await st.CopyToAsync(ms, ct); ms.Position = 0;
            table = ext switch
            {
                ".xlsx" or ".xlsm" => ReadXlsx(ms),
                ".csv" or ".txt" => ReadCsv(ms),
                _ => throw new AppError(415, "file_type", "ارفع ملف Excel (xlsx) أو CSV.")
            };
        }
        table = table.Where(row => row.Any(c => !string.IsNullOrWhiteSpace(c))).ToList();
        if (table.Count < 2) throw new AppError(422, "empty_file", "الملف لا يحتوي صفوف مركبات تحت سطر العناوين.");
        if (table.Count - 1 > MaxRows) throw new AppError(422, "too_many_rows", $"الملف فيه {table.Count - 1} مركبة، والحد الأقصى {MaxRows} مركبة في الملف الواحد. قسّمه على أكثر من ملف.");
        var headers = table[0].Select(h => h.Trim()).ToArray();
        var mapping = AutoMap(headers);
        if (!mapping.ContainsKey("plate")) throw new AppError(422, "no_plate_column", "ما لقيت عمود رقم اللوحة. سمِّ العمود «رقم اللوحة».", new { headers });
        return await CreateBatchAsync(u, r, Path.GetFileName(file.FileName), headers, mapping, table.Skip(1).ToList(), 2, ct);
    }

    static List<string[]> ReadXlsx(Stream s)
    {
        using var wb = new XLWorkbook(s);
        var ws = wb.Worksheets.First();
        var used = ws.RangeUsed();
        if (used is null) return [];
        var cols = used.ColumnCount();
        return used.Rows().Select(row => Enumerable.Range(1, cols).Select(c => row.Cell(c).GetFormattedString()).ToArray()).ToList();
    }
    static List<string[]> ReadCsv(Stream s)
    {
        using var rd = new StreamReader(s, Encoding.UTF8, true);
        var rows = new List<string[]>();
        string? line;
        while ((line = rd.ReadLine()) is not null)
        {
            var cells = new List<string>(); var sb = new StringBuilder(); var q = false;
            foreach (var ch in line)
            {
                if (ch == '"') q = !q;
                else if ((ch == ',' || ch == ';' || ch == '\t') && !q) { cells.Add(sb.ToString()); sb.Clear(); }
                else sb.Append(ch);
            }
            cells.Add(sb.ToString());
            rows.Add(cells.ToArray());
        }
        return rows;
    }

    public static Dictionary<string, int> AutoMap(string[] headers)
    {
        var map = new Dictionary<string, int>();
        for (var i = 0; i < headers.Length; i++)
        {
            var h = Arabic.Fold(headers[i]).Trim();
            foreach (var (field, syn) in Synonyms)
                if (!map.ContainsKey(field) && syn.Any(x => h == x || h.Contains(x))) { map[field] = i; break; }
        }
        return map;
    }

    static string? Fuel(string? v)
    {
        var f = Arabic.Fold(v ?? "").Replace(" ", "");
        if (f.Length == 0) return null;
        if (f.Contains("ديزل") || f.Contains("diesel") || f.Contains("سولار")) return "diesel";
        if (f.Contains("95") || f.Contains("ممتاز")) return "gasoline95";
        if (f.Contains("91") || f.Contains("بنزين") || f.Contains("gasoline") || f.Contains("عادي")) return "gasoline91";
        return "?";
    }
    static string? Period(string? v)
    {
        var f = Arabic.Fold(v ?? "");
        if (f.Length == 0) return null;
        return f.Contains("يوم") || f.Contains("daily") ? "daily" : f.Contains("اسبوع") || f.Contains("week") ? "weekly" : f.Contains("شهر") || f.Contains("month") ? "monthly" : "?";
    }
    static string? BranchId(string? v, List<Branch> branches)
    {
        var f = Arabic.Fold(v ?? "").Replace("فرع ", "").Trim();
        if (f.Length == 0) return null;
        return branches.FirstOrDefault(b => b.Id.Equals(v?.Trim(), StringComparison.OrdinalIgnoreCase) || Arabic.Fold(b.Name).Replace("فرع ", "").Trim() == f || Arabic.Fold(b.City) == f)?.Id ?? "?";
    }
    public static string NormalizePlate(string? raw)
    {
        var sb = new StringBuilder();
        foreach (var ch in Arabic.LatinDigits(raw ?? "").Trim()) if (char.IsLetterOrDigit(ch)) sb.Append(char.ToUpperInvariant(ch));
        return sb.ToString();
    }

    /// <summary>إعادة التصنيف: تُستدعى بعد الرفع أو تغيير المطابقة أو الافتراضيات أو تصحيح صف</summary>
    async Task RevalidateAsync(UserCtx u, ImportBatch batch, CancellationToken ct)
    {
        var map = Json.D<Dictionary<string, int>>(batch.MappingJson) ?? [];
        var def = Json.D<ImportDefaults>(batch.DefaultsJson)!;
        var rows = await db.ImportRows.Where(x => x.BatchId == batch.Id).OrderBy(x => x.RowNo).ToListAsync(ct);
        var existing = (await syarah.VehiclesAsync(u.UserId, u.CompanyId, ct)).Select(v => v.Plate).ToHashSet();
        var branches = u.Branches;
        var seen = new Dictionary<string, int>();
        foreach (var row in rows)
        {
            if (row.Status is "saved" or "queued" or "sending") continue;
            var raw = Json.D<string[]>(row.RawJson) ?? [];
            string? Cell(string f) => map.TryGetValue(f, out var i) && i < raw.Length ? raw[i].Trim() : null;
            var fixedRow = row.Revision > 0; // صف صحّحه العميل: نحتفظ بقيمه المصححة
            if (!fixedRow)
            {
                row.PlateDisplay = Cell("plate") ?? "";
                row.BranchId = BranchId(Cell("branch"), branches) ?? def.BranchId;
                row.FuelType = Fuel(Cell("fuel")) ?? def.FuelType;
                row.LimitPeriod = Period(Cell("period")) ?? def.LimitPeriod;
                var lim = Cell("limit");
                row.LimitAmount = string.IsNullOrWhiteSpace(lim) ? def.LimitAmount : decimal.TryParse(Arabic.LatinDigits(lim).Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var l) ? l : -1;
                row.Make = Cell("make");
            }
            row.Plate = NormalizePlate(row.PlateDisplay);
            var issues = new List<string>();
            if (row.Plate.Length is < 4 or > 8 || !row.Plate.Any(char.IsDigit) || !row.Plate.Any(char.IsLetter)) issues.Add("رقم اللوحة غير صالح (حروف وأرقام)");
            if (row.BranchId is null) issues.Add("الفرع غير محدد");
            else if (row.BranchId == "?") issues.Add("الفرع غير معروف أو خارج صلاحيتك");
            else if (!branches.Any(b => b.Id == row.BranchId)) issues.Add("الفرع خارج نطاق صلاحيتك");
            if (row.FuelType is null or "?") issues.Add("نوع الوقود غير معروف");
            if (row.LimitPeriod is null or "?") issues.Add("دورة الحد غير معروفة");
            if (row.LimitAmount is null or <= 0 or > 20000) issues.Add("حد الوقود يجب أن يكون بين 1 و 20,000 ريال");
            if (issues.Count > 0) { row.Status = "invalid"; row.Issues = string.Join("، ", issues); }
            else if (existing.Contains(row.Plate)) { row.Status = "exists"; row.Issues = "مسجلة مسبقًا في سيارة آب"; }
            else if (seen.TryGetValue(row.Plate, out var first)) { row.Status = "duplicate"; row.Issues = batch.FileName == ManualName ? $"مكررة (نفس المركبة {first})" : $"مكررة في الملف (السطر {first})"; }
            else { row.Status = "valid"; row.Issues = null; }
            if (row.Status == "valid") seen[row.Plate] = row.RowNo;
        }
        await db.SaveChangesAsync(ct);
    }

    async Task<(ImportBatch, Request)> LoadAsync(UserCtx u, Guid id, CancellationToken ct)
    {
        var b = await db.ImportBatches.FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == u.CompanyId && x.UserId == u.UserId, ct) ?? throw new AppError(404, "not_found", "الدفعة غير موجودة");
        return (b, await db.Requests.FirstAsync(r => r.Id == b.RequestId, ct));
    }

    public async Task<object> ViewAsync(UserCtx u, Guid id, CancellationToken ct)
    {
        var (b, r) = await LoadAsync(u, id, ct);
        var rows = await db.ImportRows.Where(x => x.BatchId == id).OrderBy(x => x.RowNo).ToListAsync(ct);
        var names = u.Branches.ToDictionary(x => x.Id, x => x.Name);
        var valid = rows.Where(x => x.Status is "valid" or "queued" or "sending" or "saved").ToList();
        return new
        {
            type = "import", request = Requests.View(r), batch = new { b.Id, b.FileName, b.Status, headers = Json.D<string[]>(b.HeadersJson), mapping = Json.D<Dictionary<string, int>>(b.MappingJson), defaults = Json.D<ImportDefaults>(b.DefaultsJson) },
            counts = rows.GroupBy(x => x.Status).ToDictionary(g => g.Key, g => g.Count()), total = rows.Count,
            summary = new
            {
                byBranch = valid.GroupBy(x => x.BranchId!).Select(g => new { branch = names.GetValueOrDefault(g.Key, g.Key), count = g.Count() }),
                byFuel = valid.GroupBy(x => x.FuelType!).Select(g => new { fuel = FuelNames.GetValueOrDefault(g.Key, g.Key), count = g.Count() }),
                byLimit = valid.GroupBy(x => (x.LimitAmount, x.LimitPeriod)).Select(g => new { limit = $"{Money.N(g.Key.LimitAmount ?? 0)} ريال / {PeriodNames.GetValueOrDefault(g.Key.LimitPeriod ?? "", "")}", count = g.Count() })
            },
            rows = rows.Select(x => new
            {
                x.Id, x.RowNo, plate = x.PlateDisplay, branchId = x.BranchId, branch = x.BranchId is null ? null : names.GetValueOrDefault(x.BranchId, x.BranchId == "?" ? "؟" : x.BranchId),
                fuel = x.FuelType, fuelName = x.FuelType is null ? null : FuelNames.GetValueOrDefault(x.FuelType, "؟"), period = x.LimitPeriod, limit = x.LimitAmount,
                x.Status, x.Issues, x.SyarahVehicleId, x.OperationRef, x.Error, x.Retryable, x.Attempts
            }),
            fields = FieldNames, fuels = FuelNames, periods = PeriodNames, branches = u.Branches
        };
    }

    void EnsureDraft(ImportBatch b) { if (b.Status != "draft") throw new AppError(409, "batch_locked", "اعتُمدت الدفعة ولا يمكن تعديلها. أعد محاولة الصفوف المتعثرة فقط."); }

    public async Task<object> SetMappingAsync(UserCtx u, Guid id, Dictionary<string, int> mapping, ImportDefaults? defaults, CancellationToken ct)
    {
        await GuardAsync(u, ct);
        var (b, _) = await LoadAsync(u, id, ct);
        EnsureDraft(b);
        var headers = Json.D<string[]>(b.HeadersJson)!;
        if (mapping.Count > 0)
        {
            if (mapping.Any(kv => !Fields.Contains(kv.Key) || kv.Value < 0 || kv.Value >= headers.Length)) throw new AppError(422, "bad_mapping", "مطابقة أعمدة غير صالحة.");
            if (!mapping.ContainsKey("plate")) throw new AppError(422, "bad_mapping", "عمود رقم اللوحة مطلوب.");
            b.MappingJson = Json.S(mapping);
            foreach (var row in await db.ImportRows.Where(x => x.BatchId == id).ToListAsync(ct)) row.Revision = 0; // إعادة القراءة من الأعمدة
        }
        if (defaults is not null)
        {
            if (defaults.BranchId is not null && !u.Branches.Any(x => x.Id == defaults.BranchId)) throw new AppError(403, "out_of_scope", "الفرع الافتراضي خارج نطاقك.");
            b.DefaultsJson = Json.S(defaults);
        }
        await db.SaveChangesAsync(ct);
        await RevalidateAsync(u, b, ct);
        return await ViewAsync(u, id, ct);
    }

    public async Task<object> FixRowAsync(UserCtx u, Guid id, long rowId, RowFix fix, CancellationToken ct)
    {
        await GuardAsync(u, ct);
        var (b, _) = await LoadAsync(u, id, ct);
        var row = await db.ImportRows.FirstOrDefaultAsync(x => x.Id == rowId && x.BatchId == id, ct) ?? throw new AppError(404, "not_found", "الصف غير موجود");
        if (row.Status is "saved" or "queued" or "sending") throw new AppError(409, "row_locked", "هذا الصف محفوظ أو قيد التنفيذ.");
        if (b.Status != "draft" && row.Status != "failed") throw new AppError(409, "batch_locked", "يمكن تصحيح الصفوف المتعثرة فقط بعد الاعتماد.");
        row.PlateDisplay = fix.Plate ?? row.PlateDisplay; row.BranchId = fix.BranchId ?? row.BranchId; row.FuelType = fix.FuelType ?? row.FuelType;
        row.LimitPeriod = fix.LimitPeriod ?? row.LimitPeriod; row.LimitAmount = fix.LimitAmount ?? row.LimitAmount;
        row.Revision++; row.Error = null; row.Retryable = false;
        if (row.Status == "failed") row.Status = "invalid";
        await db.SaveChangesAsync(ct);
        await RevalidateAsync(u, b, ct);
        return await ViewAsync(u, id, ct);
    }

    /// <summary>الاعتماد: تحقق ثانٍ من الصلاحية، ثم تُوضع الصفوف الصحيحة في الطابور. الحفظ الفعلي بالعامل في الخلفية</summary>
    public async Task<object> ConfirmAsync(UserCtx u, Guid id, CancellationToken ct)
    {
        await GuardAsync(u, ct);
        var (b, r) = await LoadAsync(u, id, ct);
        EnsureDraft(b);
        await RevalidateAsync(u, b, ct);
        var rows = await db.ImportRows.Where(x => x.BatchId == id && x.Status == "valid").ToListAsync(ct);
        if (rows.Count == 0) throw new AppError(422, "nothing_valid", "لا توجد صفوف صحيحة للحفظ. صحح الصفوف أولًا.");
        // اعتماد ذري للدفعة: نقرتان متزامنتان لا تضيفان الصفوف مرتين
        if (await db.ImportBatches.Where(x => x.Id == id && x.Status == "draft").ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "running"), ct) == 0)
            throw new AppError(409, "already_confirmed", "اعتُمدت الدفعة مسبقًا — لن تُحفظ مرتين.");
        db.Entry(b).Property(x => x.Status).OriginalValue = "running";
        foreach (var row in rows) { row.Status = "queued"; row.Attempts = 0; }
        b.Status = "running"; b.ConfirmedAt = DateTimeOffset.UtcNow;
        r.Status = "queued"; r.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(u.UserId, "customer", "vehicles.import.confirm", r.Ref, u.CompanyId, detail: $"{rows.Count} مركبة", ct: ct);
        return await ViewAsync(u, id, ct);
    }

    public async Task<object> RetryAsync(UserCtx u, Guid id, string actor, CancellationToken ct)
    {
        var (b, r) = await LoadAsync(u, id, ct);
        await GuardAsync(u, ct);
        var n = await RequeueFailedAsync(db, b, r, ct);
        await audit.WriteAsync(actor, "customer", "vehicles.import.retry", r.Ref, u.CompanyId, detail: $"{n} صف", ct: ct);
        return await ViewAsync(u, id, ct);
    }
    public static async Task<int> RequeueFailedAsync(MiftahDb db, ImportBatch b, Request r, CancellationToken ct)
    {
        var failed = await db.ImportRows.Where(x => x.BatchId == b.Id && x.Status == "failed" && x.Retryable).ToListAsync(ct);
        if (failed.Count == 0) throw new AppError(422, "nothing_to_retry", "لا توجد صفوف متعثرة قابلة لإعادة المحاولة.");
        foreach (var row in failed) { row.Status = "queued"; row.Attempts = 0; row.NextAttemptAt = null; row.Error = null; }
        b.Status = "running"; r.Status = "queued"; r.Error = null; r.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return failed.Count;
    }

    /// <summary>
    /// تنفيذ صف واحد. قبل أي إعادة إرسال لصف حالته «sending» (انقطع بعد الإرسال) نسأل سيارة آب عن نتيجة المفتاح نفسه،
    /// فإن كانت العملية محفوظة نأخذ نتيجتها ولا نرسل مرة ثانية.
    /// </summary>
    public static async Task ExecuteRowAsync(MiftahDb db, ISyarahClient syarah, ImportBatch b, ImportRow row, CancellationToken ct)
    {
        if (row.Status == "sending")
        {
            try
            {
                var op = await syarah.OperationAsync(b.CompanyId, row.IdempotencyKey, ct);
                if (op.Found) { Apply(row, op.Status, op.OperationRef, op.Response); await db.SaveChangesAsync(ct); return; }
            }
            catch (SyarahUnavailableException e) { Backoff(row, e.Message); await db.SaveChangesAsync(ct); return; }
        }
        row.Status = "sending"; row.Attempts++;
        await db.SaveChangesAsync(ct);
        try
        {
            var res = await syarah.CreateVehicleAsync(b.UserId, b.CompanyId, new NewVehicle(row.PlateDisplay, row.BranchId!, row.FuelType!, row.LimitPeriod!, row.LimitAmount!.Value, row.Make), row.IdempotencyKey, ct);
            Apply(row, res.Status, res.OperationRef, res.Result);
        }
        catch (SyarahUnavailableException e) { Backoff(row, e.Message); } // يبقى «sending» ليُتحقق منه قبل الإعادة
        await db.SaveChangesAsync(ct);
    }
    static void Backoff(ImportRow row, string msg)
    {
        row.Error = msg;
        if (row.Attempts >= 5) { row.Status = "failed"; row.Retryable = true; row.Error = msg + " — أعد المحاولة لاحقًا"; }
        else row.NextAttemptAt = DateTimeOffset.UtcNow.AddSeconds(Math.Pow(2, row.Attempts));
    }
    static void Apply(ImportRow row, int status, string? opRef, System.Text.Json.JsonElement result)
    {
        row.OperationRef = opRef; row.NextAttemptAt = null;
        if (status is 200 or 201)
        {
            row.Status = "saved"; row.Error = null; row.Retryable = false;
            row.SyarahVehicleId = result.TryGetProperty("vehicleId", out var v) ? v.GetString() : null;
        }
        else
        {
            row.Status = "failed";
            row.Error = result.TryGetProperty("message", out var m) ? m.GetString() : $"رفض ({status})";
            row.Retryable = status is 403 or 408 or 429; // رفض قاعدة عمل (لوحة مكررة/غير صالحة) يحتاج تصحيحًا لا إعادة
        }
    }

    /// <summary>تحديث حالة الدفعة والطلب بعد انتهاء صفوفها</summary>
    public static async Task SettleAsync(MiftahDb db, ImportBatch b, CancellationToken ct)
    {
        var rows = await db.ImportRows.Where(x => x.BatchId == b.Id && x.Status != "valid" && x.Status != "invalid" && x.Status != "duplicate" && x.Status != "exists").ToListAsync(ct);
        if (rows.Any(x => x.Status is "queued" or "sending")) return;
        var r = await db.Requests.FirstAsync(x => x.Id == b.RequestId, ct);
        var saved = rows.Count(x => x.Status == "saved"); var failed = rows.Count(x => x.Status == "failed");
        b.Status = failed == 0 ? "completed" : saved == 0 ? "failed" : "partial";
        r.Units = saved;
        r.SyarahRef = rows.Where(x => x.OperationRef is not null).Select(x => x.OperationRef).FirstOrDefault() is { } first ? (saved > 1 ? $"{first} (+{saved - 1})" : first) : r.SyarahRef;
        r.Status = b.Status == "completed" ? "completed" : b.Status;
        r.ResultJson = Json.S(new { saved, failed });
        if (failed > 0) { r.ErrorStep = "create_vehicle"; r.Error = $"{failed} صف متعثر"; } else { r.Error = null; r.ErrorStep = null; }
        r.CompletedAt = r.Status == "completed" ? DateTimeOffset.UtcNow : r.CompletedAt;
        r.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public static byte[] Template()
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("المركبات"); ws.RightToLeft = true;
        string[] h = ["رقم اللوحة", "الفرع", "نوع الوقود", "حد الوقود", "دورة الحد", "الطراز"];
        for (var i = 0; i < h.Length; i++) { ws.Cell(1, i + 1).Value = h[i]; ws.Cell(1, i + 1).Style.Font.Bold = true; }
        ws.Cell(2, 1).Value = "أ ب ج 1234"; ws.Cell(2, 2).Value = "فرع جدة"; ws.Cell(2, 3).Value = "بنزين 91"; ws.Cell(2, 4).Value = 1200; ws.Cell(2, 5).Value = "شهري"; ws.Cell(2, 6).Value = "تويوتا هايلكس";
        ws.Columns().AdjustToContents();
        using var ms = new MemoryStream(); wb.SaveAs(ms); return ms.ToArray();
    }
}
