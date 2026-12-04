using System.Text;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using MiftahBiz.Api.Auth;
using MiftahBiz.Api.Data;
using MiftahBiz.Api.Infra;
using MiftahBiz.Api.Syarah;

namespace MiftahBiz.Api.Services;

/// <summary>الفرع الذي تُضاف له مركبات الدفعة (نموذج سيارة آب لا يحوي عمود فرع)</summary>
public record ImportDefaults(string? BranchId);

/// <summary>
/// إضافة المركبات بنموذج سيارة آب الرسمي (أو يدويًا): قراءة الملف ← تصنيف الصفوف (صحيحة/مكررة/موجودة/تحتاج تصحيح) ← معاينة ← اعتماد ←
/// حفظ كل صف في سيارة آب بمفتاح منع تكرار ثابت ← نتيجة كل صف ← إعادة محاولة المتعثر فقط.
/// </summary>
public class ImportService(MiftahDb db, ISyarahClient syarah, Requests requests, Controls controls, AuditLog audit, IConfiguration cfg, Assist.AiRouter ai)
{
    // ---------- من صورة الاستمارة ----------
    static readonly string[] ImageTypes = ["image/jpeg", "image/png", "image/webp"];
    /// <summary>
    /// يقرأ صورة رخصة السير بالنموذج ويعيد حقول المركبة لتعبئة نموذج الإضافة اليدوية — لا يحفظ شيئًا.
    /// العميل يراجع ويكمل ما ليس في الاستمارة (الرمز، الفرع، الوقود، أيام العمل، طريقة الاستهلاك) ثم يمر بنفس المعاينة والاعتماد.
    /// الصورة لا تُخزّن، ولا يُعاد من النموذج إلا حقول المركبة (لا اسم مالك ولا هوية).
    /// </summary>
    public async Task<object> ReadPhotoAsync(UserCtx u, Request r, IFormFile image, CancellationToken ct)
    {
        await GuardAsync(u, ct);
        if (!await controls.FeatureAsync("vehicle_photo", ct)) throw new AppError(503, "feature_off", "قراءة صور الاستمارة متوقفة مؤقتًا. أضف المركبة يدويًا أو بملف Excel.");
        if (image.Length == 0 || image.Length > cfg.GetValue("Import:MaxImageBytes", 5_000_000)) throw new AppError(413, "file_size", "حجم الصورة غير مقبول (الحد 5 ميجابايت).");
        var type = image.ContentType?.ToLowerInvariant() ?? "";
        if (type == "image/jpg") type = "image/jpeg";
        byte[] bytes;
        await using (var st = image.OpenReadStream()) { using var ms = new MemoryStream(); await st.CopyToAsync(ms, ct); bytes = ms.ToArray(); }
        type = Sniff(bytes) ?? ""; // المحتوى الفعلي هو الحكم، لا الامتداد ولا النوع المعلن
        if (!ImageTypes.Contains(type)) throw new AppError(415, "file_type", "ارفع صورة JPG أو PNG للاستمارة.");
        var o = await ai.ReadRegistrationAsync(bytes, type, u.Company, r.Id, ct);
        if (o.Json is null)
            throw new AppError(503, "ai_unavailable", o.Skipped switch
            {
                "ai_off" or "company_policy" => "قراءة الصور غير مفعّلة لشركتك. أضف المركبة يدويًا أو بملف Excel.",
                "company_cap" or "global_cap" => "وصلت شركتك لحد الاستخدام الشهري لقراءة الصور. أضف المركبة يدويًا أو بملف Excel.",
                _ => "تعذّر قراءة الصورة الآن. جرّب بعد قليل، أو أضف المركبة يدويًا."
            });
        var (fields, notes, ok) = MapRegistration(o.Json);
        if (!ok) throw new AppError(422, "not_registration", "الصورة ما تبدو رخصة سير واضحة. صوّر الاستمارة كاملة وبإضاءة جيدة، أو أضف المركبة يدويًا.");
        r.Units++; r.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(u.UserId, "customer", "vehicles.photo.read", r.Ref, u.CompanyId, detail: $"{o.Provider} · {fields.Count} حقل", ct: ct);
        return new { type = "vehicle_photo", fields, notes, provider = o.Provider };
    }
    static string K(string s) => Arabic.Fold(s).Replace(" ", "").Replace("-", "");
    /// <summary>أقرب عنصر في القائمة الرسمية: تطابق تام بعد التوحيد، ثم احتواء (3 أحرف فأكثر)</summary>
    static (int Id, string Name)? Best(IEnumerable<(int Id, string Name)> list, string v)
    {
        var all = list.ToList(); var k = K(v);
        foreach (var x in all) if (K(x.Name) == k) return x;
        if (k.Length >= 3) foreach (var x in all) if (K(x.Name).Length >= 3 && (K(x.Name).Contains(k) || k.Contains(K(x.Name)))) return x;
        return null;
    }
    static string? Sniff(byte[] b) =>
        b.Length > 12 && b[0] == 0xFF && b[1] == 0xD8 ? "image/jpeg" :
        b.Length > 12 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 ? "image/png" :
        b.Length > 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P' ? "image/webp" : null;

    /// <summary>رد النموذج ← حقول نموذج سيارة آب، بقائمة بيضاء من الحقول ومطابقة القوائم الرسمية. أي شيء آخر يُهمل</summary>
    public static (Dictionary<string, string> Fields, List<string> Notes, bool Ok) MapRegistration(string raw)
    {
        var f = new Dictionary<string, string>(); var notes = new List<string>();
        var m = System.Text.RegularExpressions.Regex.Match(raw, @"\{[\s\S]*\}");
        if (!m.Success) return (f, notes, false);
        System.Text.Json.JsonElement e;
        try { e = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(m.Value); } catch { return (f, notes, false); }
        string? Str(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString()!.Trim() : null;
        if (e.TryGetProperty("isRegistration", out var isR) && isR.ValueKind == System.Text.Json.JsonValueKind.False) return (f, notes, false);

        if (Str("vin") is { } vin) f["vin"] = vin.Replace(" ", "").ToUpperInvariant();
        if (Str("plateNumber") is { } pn) f["plateNumber"] = new string(Arabic.LatinDigits(pn).Where(char.IsDigit).ToArray());
        var ar = e.TryGetProperty("plateLettersArabic", out var la) && la.ValueKind == System.Text.Json.JsonValueKind.Array
            ? la.EnumerateArray().Where(x => x.ValueKind == System.Text.Json.JsonValueKind.String).Select(x => VehicleTemplate.Letter(x.GetString())).ToArray() : [];
        var en = (Str("plateLettersEnglish") ?? "").ToUpperInvariant().Where(char.IsLetter).Select(ch => VehicleTemplate.Letter(ch.ToString())).ToArray();
        if (ar.Length is > 0 and <= 3 && ar.All(x => x is not null))
        {
            var l = ar.Concat(Enumerable.Repeat("-", 3)).Take(3).ToArray();
            f["l1"] = l[0]!; f["l2"] = l[1]!; f["l3"] = l[2]!;
            if (en.Length > 0 && !en.Where(x => x is not null).OrderBy(x => x).SequenceEqual(ar.Where(x => x != "-").OrderBy(x => x)))
                notes.Add("حروف اللوحة العربية لا تطابق الإنجليزية في الصورة — تأكد منها");
        }
        else if (en.Length is > 0 and <= 3 && en.All(x => x is not null))
        {
            var l = en.Reverse().Concat(Enumerable.Repeat("-", 3)).Take(3).ToArray(); // الإنجليزية مطبوعة معكوسة في الاستمارة
            f["l1"] = l[0]!; f["l2"] = l[1]!; f["l3"] = l[2]!;
            notes.Add("حروف اللوحة أُخذت من الإنجليزية — تأكد من ترتيبها");
        }
        if (Str("registrationType") is { } rt)
        {
            var t = VehicleTemplate.Lists.VehicleTypes.FirstOrDefault(x => Arabic.Fold(x) == Arabic.Fold(rt));
            if (t is not null) f["vehicleType"] = t; else notes.Add($"نوع التسجيل في الاستمارة «{rt}» — اختر نوع المركبة من القائمة");
        }
        if (Str("make") is { } mk)
        {
            var L = VehicleTemplate.Lists;
            var man = Best(L.Manufacturers.Select(x => (x.Id, x.Name)), mk);
            if (man is { } mm)
            {
                f["manufacturer"] = $"{mm.Id} - {mm.Name}";
                if (Str("model") is { } md)
                {
                    var models = L.Models.Where(x => x.ManufacturerId == mm.Id).ToList();
                    var mo = Best(models.Select(x => (x.Id, x.Name)), md);
                    if (mo is { } mx) f["model"] = $"{mx.Id} - {mx.Name}"; else notes.Add($"الطراز في الاستمارة «{md}» — اختره من القائمة");
                }
            }
            else notes.Add($"الماركة في الاستمارة «{mk}» — اخترها من القائمة");
        }
        if (Str("year") is { } y && int.TryParse(Arabic.LatinDigits(y), out var yy) && yy is >= 1950 and <= 2100) f["year"] = yy.ToString();
        if (Str("color") is { } c && c.Length <= 30) f["color"] = c;
        if (e.TryGetProperty("unreadable", out var ur) && ur.ValueKind == System.Text.Json.JsonValueKind.Array && ur.GetArrayLength() > 0)
            notes.Add("غير واضح في الصورة: " + string.Join("، ", ur.EnumerateArray().Where(x => x.ValueKind == System.Text.Json.JsonValueKind.String).Select(x => x.GetString()).Take(6)));
        if (Str("confidence") == "low") notes.Add("الصورة غير واضحة — راجع كل الحقول");
        if (f.Count == 0) return (f, notes, false);
        return (f, notes, true);
    }

    public const string ManualName = "إضافة يدوية";
    int MaxRows => cfg.GetValue("Import:MaxRows", 200);
    int MaxManual => cfg.GetValue("Import:MaxManual", 20);

    async Task GuardAsync(UserCtx u, CancellationToken ct)
    {
        u.RequireService("vehicles");
        if (!await controls.FeatureAsync("vehicles", ct)) throw new AppError(503, "feature_off", "إضافة المركبات متوقفة مؤقتًا. جرّب بعد قليل.");
        u.Require(Perm.VehiclesCreate);
    }
    string? DefaultBranch(UserCtx u) => u.Branches.Count == 1 ? u.Branches[0].Id : u.Scope?.Length == 1 ? u.Scope[0] : null;

    public async Task<object> StartAsync(UserCtx u, CancellationToken ct)
    {
        await GuardAsync(u, ct);
        return new { type = "import_start", branches = u.Branches, defaultBranch = DefaultBranch(u), maxRows = MaxRows, maxManual = MaxManual, form = FormLists() };
    }
    /// <summary>قوائم نموذج سيارة آب للإضافة اليدوية وتصحيح الصفوف</summary>
    public static object FormLists()
    {
        var L = VehicleTemplate.Lists;
        return new
        {
            labels = VehicleTemplate.Labels, vehicleTypes = L.VehicleTypes, fuels = VehicleTemplate.FuelNames, consumption = VehicleTemplate.ConsumptionNames,
            letters = L.Letters, days = VehicleTemplate.DayNames
        };
    }
    public static object Makers() => new
    {
        manufacturers = VehicleTemplate.Lists.Manufacturers.OrderBy(m => m.Name).Select(m => new { id = m.Id, name = m.Name }),
        models = VehicleTemplate.Lists.Models.GroupBy(m => m.ManufacturerId).ToDictionary(g => g.Key.ToString(), g => g.Select(m => new { id = m.Id, name = m.Name }))
    };

    public async Task<object> UploadAsync(UserCtx u, Request r, IFormFile file, string? branchId, CancellationToken ct)
    {
        await GuardAsync(u, ct);
        if (file.Length == 0 || file.Length > cfg.GetValue("Import:MaxBytes", 3_000_000)) throw new AppError(413, "file_size", "حجم الملف غير مقبول (الحد 3 ميجابايت).");
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (ext is not (".xlsx" or ".xlsm")) throw new AppError(415, "file_type", "ارفع ملف Excel (xlsx) بنموذج سيارة آب.");
        List<string[]> table;
        await using (var st = file.OpenReadStream())
        {
            using var ms = new MemoryStream(); await st.CopyToAsync(ms, ct); ms.Position = 0;
            try { table = ReadXlsx(ms); }
            catch (Exception) { throw new AppError(422, "bad_file", "تعذّر قراءة الملف. احفظه بصيغة Excel (xlsx) وارفعه مرة ثانية."); }
        }
        table = table.Where(row => row.Any(c => !string.IsNullOrWhiteSpace(c))).ToList();
        if (table.Count == 0) throw new AppError(422, "empty_file", "الملف فارغ.");
        var headers = table[0].Select(h => h.Trim()).ToArray();
        var map = VehicleTemplate.MapHeaders(headers, out var missing);
        if (missing.Length > 0)
            throw new AppError(422, "not_template", $"الملف ليس بنموذج مركبات سيارة آب — ناقصه: {string.Join("، ", missing)}. حمّل «نموذج سيارة آب» وعبّيه بدون تغيير أسماء الأعمدة.", new { missing });
        var rows = new List<Dictionary<string, string>>();
        var rowNos = new List<int>();
        for (var i = 1; i < table.Count; i++)
        {
            var d = VehicleTemplate.FromRow(table[i], map, out var hadDriver);
            if (VehicleTemplate.IsSample(d) || d.Count == 0) continue; // الصف النموذجي SAMPLE يُتجاهل كما في دليل النموذج
            if (hadDriver) d["_driver"] = "1";
            rows.Add(d); rowNos.Add(i + 1);
        }
        if (rows.Count == 0) throw new AppError(422, "empty_file", "ما لقيت مركبات في الملف. عبّي المركبات تحت سطر العناوين (الصف النموذجي SAMPLE يُتجاهل).");
        if (rows.Count > MaxRows) throw new AppError(422, "too_many_rows", $"الملف فيه {rows.Count} مركبة، والحد الأقصى {MaxRows} مركبة في الملف الواحد. قسّمه على أكثر من ملف.");
        return await CreateBatchAsync(u, r, Path.GetFileName(file.FileName), headers, rows, rowNos, BranchOrDefault(u, branchId), ct);
    }

    string? BranchOrDefault(UserCtx u, string? branchId)
    {
        if (string.IsNullOrEmpty(branchId)) return DefaultBranch(u);
        if (!u.Branches.Any(b => b.Id == branchId)) throw new AppError(403, "out_of_scope", "هذا الفرع خارج نطاق صلاحيتك.");
        return branchId;
    }

    // إضافة يدوية بلا Excel: نفس حقول النموذج ونفس مسار الدفعة (تحقق، مكررة/موجودة، معاينة، اعتماد، نتيجة لكل مركبة، إعادة المتعثر)
    public async Task<object> ManualAsync(UserCtx u, Request r, List<Dictionary<string, string?>> list, CancellationToken ct)
    {
        await GuardAsync(u, ct);
        var rows = list.Select(Clean).Where(d => d.Count > 0 && !(d.Count == 1 && d.ContainsKey("branch"))).ToList();
        if (rows.Count == 0) throw new AppError(422, "empty", "عبّي بيانات مركبة واحدة على الأقل.");
        if (rows.Count > MaxManual) throw new AppError(422, "too_many_rows", $"الإضافة اليدوية حتى {MaxManual} مركبة. للأكثر ارفع نموذج سيارة آب (حتى {MaxRows} مركبة).");
        return await CreateBatchAsync(u, r, ManualName, [], rows, [.. Enumerable.Range(1, rows.Count)], DefaultBranch(u), ct);
    }
    static Dictionary<string, string> Clean(Dictionary<string, string?> d) =>
        d.Where(kv => VehicleTemplate.Editable.Contains(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value!.Trim());

    async Task<object> CreateBatchAsync(UserCtx u, Request r, string fileName, string[] headers, List<Dictionary<string, string>> rows, List<int> rowNos, string? branchId, CancellationToken ct)
    {
        var batch = new ImportBatch
        {
            Id = Guid.NewGuid(), RequestId = r.Id, CompanyId = u.CompanyId, UserId = u.UserId, FileName = fileName[..Math.Min(120, fileName.Length)],
            HeadersJson = Json.S(headers), MappingJson = "{}", DefaultsJson = Json.S(new ImportDefaults(branchId)), CreatedAt = DateTimeOffset.UtcNow
        };
        db.ImportBatches.Add(batch);
        for (var i = 0; i < rows.Count; i++)
            db.ImportRows.Add(new ImportRow { BatchId = batch.Id, RowNo = rowNos[i], DataJson = Json.S(rows[i]) });
        r.Status = "preview"; r.ParamsJson = Json.S(new { batchId = batch.Id, file = batch.FileName });
        await db.SaveChangesAsync(ct);
        await RevalidateAsync(u, batch, ct);
        requests.MarkUseful(r, r.CreatedAt);
        await db.SaveChangesAsync(ct);
        return await ViewAsync(u, batch.Id, ct);
    }

    static List<string[]> ReadXlsx(Stream s)
    {
        using var wb = new XLWorkbook(s);
        var ws = wb.Worksheets.FirstOrDefault(w => w.Name.Equals("Vehicles", StringComparison.OrdinalIgnoreCase)) ?? wb.Worksheets.First(w => w.Visibility == XLWorksheetVisibility.Visible);
        var used = ws.RangeUsed();
        if (used is null) return [];
        var cols = used.LastColumn().ColumnNumber();
        return used.Rows().Select(row => Enumerable.Range(1, cols).Select(c => ws.Cell(row.RowNumber(), c).GetFormattedString()).ToArray()).ToList();
    }

    /// <summary>إعادة التصنيف: بعد الرفع أو تغيير الفرع أو تصحيح صف، وقبل الاعتماد مباشرة</summary>
    async Task RevalidateAsync(UserCtx u, ImportBatch batch, CancellationToken ct)
    {
        var def = Json.D<ImportDefaults>(batch.DefaultsJson) ?? new(null);
        var rows = await db.ImportRows.Where(x => x.BatchId == batch.Id).OrderBy(x => x.RowNo).ToListAsync(ct);
        var existing = await syarah.VehiclesAsync(u.UserId, u.CompanyId, ct);
        var plates = existing.Select(v => v.Plate).ToHashSet();
        var vins = existing.Where(v => v.Vin is not null).Select(v => v.Vin!).ToHashSet();
        var codes = existing.Where(v => v.Code is not null).Select(v => (v.BranchId, v.Code!)).ToHashSet();
        var internals = existing.Where(v => !string.IsNullOrEmpty(v.InternalNo)).Select(v => v.InternalNo!).ToHashSet();
        var label = batch.FileName == ManualName ? "المركبة" : "السطر";
        var seenPlate = new Dictionary<string, int>(); var seenVin = new Dictionary<string, int>(); var seenCode = new Dictionary<(string?, string), int>(); var seenInt = new Dictionary<string, int>();
        foreach (var row in rows)
        {
            if (row.Status is "saved" or "queued" or "sending") continue;
            var d = Json.D<Dictionary<string, string>>(row.DataJson) ?? [];
            row.BranchId = d.TryGetValue("branch", out var br) ? br : def.BranchId;
            var chk = VehicleTemplate.Validate(d, row.BranchId);
            row.PlateDisplay = chk.PlateDisplay; row.Plate = ImportService.NormalizePlate(chk.PlateKey); row.FuelType = chk.FuelType;
            var issues = chk.Issues;
            if (row.BranchId is not null && !u.Branches.Any(b => b.Id == row.BranchId)) issues.Add("الفرع خارج نطاق صلاحيتك");
            var v = chk.Vehicle;
            string? dup = null;
            var plateExists = issues.Count == 0 && plates.Contains(row.Plate);
            if (v is not null && !plateExists)
            {
                if (vins.Contains(v.Vin)) issues.Add("رقم الهيكل مستخدم مسبقًا في سيارة آب");
                if (codes.Contains((v.BranchId, v.Code))) issues.Add("رمز المركبة مستخدم في هذا الفرع");
                if (v.InternalNo is { } io && internals.Contains(io)) issues.Add("الرقم الداخلي مستخدم مسبقًا");
            }
            if (issues.Count == 0 && v is not null && !plateExists)
            {
                if (seenPlate.TryGetValue(row.Plate, out var a)) dup = $"نفس اللوحة في {label} {a}";
                else if (seenVin.TryGetValue(v.Vin, out var b)) dup = $"نفس رقم الهيكل في {label} {b}";
                else if (seenCode.TryGetValue((v.BranchId, v.Code), out var c)) dup = $"نفس رمز المركبة في {label} {c}";
                else if (v.InternalNo is { } io2 && seenInt.TryGetValue(io2, out var e)) dup = $"نفس الرقم الداخلي في {label} {e}";
            }
            if (issues.Count > 0) { row.Status = "invalid"; row.Issues = string.Join("، ", issues); }
            else if (plateExists) { row.Status = "exists"; row.Issues = "اللوحة مسجلة مسبقًا في سيارة آب"; }
            else if (dup is not null) { row.Status = "duplicate"; row.Issues = $"مكررة ({dup})"; }
            else
            {
                row.Status = "valid"; row.Issues = null;
                seenPlate[row.Plate] = row.RowNo; seenVin[v!.Vin] = row.RowNo; seenCode[(v.BranchId, v.Code)] = row.RowNo;
                if (v.InternalNo is { } io3) seenInt[io3] = row.RowNo;
            }
        }
        await db.SaveChangesAsync(ct);
    }
    public static string NormalizePlate(string? raw)
    {
        var sb = new StringBuilder();
        foreach (var ch in Arabic.LatinDigits(raw ?? "").Trim()) if (ch != 'ـ' && char.IsLetterOrDigit(ch)) sb.Append(char.ToUpperInvariant(ch));
        return sb.ToString();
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
        var data = rows.ToDictionary(x => x.Id, x => Json.D<Dictionary<string, string>>(x.DataJson) ?? []);
        string? Get(long rid, string k) => data[rid].TryGetValue(k, out var v) ? v : null;
        var editable = b.Status == "draft";
        return new
        {
            type = "import", request = Requests.View(r),
            batch = new { b.Id, b.FileName, b.Status, manual = b.FileName == ManualName, branchId = (Json.D<ImportDefaults>(b.DefaultsJson) ?? new(null)).BranchId },
            counts = rows.GroupBy(x => x.Status).ToDictionary(g => g.Key, g => g.Count()), total = rows.Count,
            driverRows = rows.Count(x => Get(x.Id, "_driver") == "1"),
            summary = new
            {
                byBranch = valid.GroupBy(x => x.BranchId ?? "").Select(g => new { branch = names.GetValueOrDefault(g.Key, g.Key), count = g.Count() }),
                byFuel = valid.GroupBy(x => x.FuelType ?? "").Select(g => new { fuel = VehicleTemplate.FuelNames.GetValueOrDefault(g.Key, g.Key), count = g.Count() }),
                byType = valid.GroupBy(x => VehicleTemplate.Validate(data[x.Id], x.BranchId).Vehicle?.VehicleType ?? "—").Select(g => new { type = g.Key, count = g.Count() })
            },
            rows = rows.Select(x => new
            {
                x.Id, x.RowNo, plate = x.PlateDisplay, code = Get(x.Id, "code"), vin = Get(x.Id, "vin"), vehicleType = Get(x.Id, "vehicleType"),
                branchId = x.BranchId, branch = x.BranchId is null ? null : names.GetValueOrDefault(x.BranchId, x.BranchId),
                fuel = x.FuelType, fuelName = x.FuelType is null ? null : VehicleTemplate.FuelNames.GetValueOrDefault(x.FuelType),
                driverIgnored = Get(x.Id, "_driver") == "1",
                x.Status, x.Issues, x.SyarahVehicleId, x.OperationRef, x.Error, x.Retryable, x.Attempts,
                // القيم الحالية لتصحيح الصف داخل المحادثة
                input = (editable && x.Status is "invalid" or "duplicate") || (x.Status == "failed" && !x.Retryable)
                    ? VehicleTemplate.Editable.ToDictionary(k => k, k => k == "branch" ? x.BranchId : VehicleTemplate.ForForm(k, Get(x.Id, k))) : null
            }),
            branches = u.Branches, form = FormLists()
        };
    }

    void EnsureDraft(ImportBatch b) { if (b.Status != "draft") throw new AppError(409, "batch_locked", "اعتُمدت الدفعة ولا يمكن تعديلها. أعد محاولة الصفوف المتعثرة فقط."); }

    /// <summary>تغيير فرع الدفعة (لكل الصفوف التي لم يُحدد لها فرع خاص)</summary>
    public async Task<object> SetBranchAsync(UserCtx u, Guid id, string? branchId, CancellationToken ct)
    {
        await GuardAsync(u, ct);
        var (b, _) = await LoadAsync(u, id, ct);
        EnsureDraft(b);
        if (branchId is not null && !u.Branches.Any(x => x.Id == branchId)) throw new AppError(403, "out_of_scope", "هذا الفرع خارج نطاق صلاحيتك.");
        b.DefaultsJson = Json.S(new ImportDefaults(branchId));
        await db.SaveChangesAsync(ct);
        await RevalidateAsync(u, b, ct);
        return await ViewAsync(u, id, ct);
    }

    public async Task<object> FixRowAsync(UserCtx u, Guid id, long rowId, Dictionary<string, string?> fix, CancellationToken ct)
    {
        await GuardAsync(u, ct);
        var (b, _) = await LoadAsync(u, id, ct);
        var row = await db.ImportRows.FirstOrDefaultAsync(x => x.Id == rowId && x.BatchId == id, ct) ?? throw new AppError(404, "not_found", "الصف غير موجود");
        if (row.Status is "saved" or "queued" or "sending") throw new AppError(409, "row_locked", "هذا الصف محفوظ أو قيد التنفيذ.");
        if (b.Status != "draft" && row.Status != "failed") throw new AppError(409, "batch_locked", "يمكن تصحيح الصفوف المتعثرة فقط بعد الاعتماد.");
        var d = Json.D<Dictionary<string, string>>(row.DataJson) ?? [];
        foreach (var (k, v) in fix)
        {
            if (!VehicleTemplate.Editable.Contains(k)) continue;
            if (string.IsNullOrWhiteSpace(v)) d.Remove(k); else d[k] = v.Trim();
        }
        if (d.TryGetValue("branch", out var br) && !u.Branches.Any(x => x.Id == br)) throw new AppError(403, "out_of_scope", "هذا الفرع خارج نطاق صلاحيتك.");
        row.DataJson = Json.S(d);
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
            var chk = VehicleTemplate.Validate(Json.D<Dictionary<string, string>>(row.DataJson) ?? [], row.BranchId);
            if (chk.Vehicle is null) { row.Status = "failed"; row.Retryable = false; row.Error = string.Join("، ", chk.Issues); await db.SaveChangesAsync(ct); return; }
            var res = await syarah.CreateVehicleAsync(b.UserId, b.CompanyId, chk.Vehicle, row.IdempotencyKey, ct);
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

    public static byte[] Template() => VehicleTemplate.TemplateBytes();
}
