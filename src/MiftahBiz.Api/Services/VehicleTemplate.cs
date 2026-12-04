using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using MiftahBiz.Api.Infra;
using MiftahBiz.Api.Syarah;

namespace MiftahBiz.Api.Services;

/// <summary>
/// نموذج استيراد المركبات الرسمي من سيارة آب (Assets/vehicles-import-template.xlsx): الأعمدة، القوائم، وقواعد «الدليل».
/// العميل يحمّل الملف نفسه، يعبّيه، ويرفعه. الإضافة اليدوية تمر بنفس التحقق.
/// القوائم (أنواع المركبات، الوقود، طرق الاستهلاك، الحروف، الشركات المصنعة والموديلات) تُقرأ من ورقة LookupData في الملف نفسه.
/// </summary>
public static partial class VehicleTemplate
{
    public record Col(string Key, string Header, bool Required, bool Driver = false);

    public static readonly Col[] Columns =
    [
        new("code", "رمز المركبة", true), new("nameAr", "الاسم (عربي)", false), new("nameEn", "الاسم (انجليزي)", false),
        new("plateNumber", "رقم اللوحة", true), new("l1", "الحرف الأول للوحة", true), new("l2", "الحرف الثاني للوحة", true), new("l3", "الحرف الثالث للوحة", true),
        new("vehicleType", "نوع المركبة", true), new("fuel", "نوع الوقود", true), new("workDays", "أيام العمل", true), new("consumption", "طريقة الاستهلاك", true),
        new("manufacturer", "الشركة المصنعة", false), new("model", "الموديل", false), new("color", "اللون", false),
        new("vin", "رقم الهيكل", true), new("internalNo", "الرقم الداخلي", false), new("year", "سنة الصنع", false),
        new("tank", "سعة الخزان", false), new("rate", "معدل استهلاك الوقود", false), new("odometer", "قراءة العداد", false),
        new("driverCode", "رمز السائق للتعيين", false, true), new("driverName", "اسم السائق", false, true), new("driverLicense", "رقم رخصة السائق", false, true),
        new("driverLicenseExpiry", "تاريخ انتهاء الرخصة", false, true), new("driverUser", "اسم مستخدم السائق", false, true), new("driverEmail", "البريد الإلكتروني للسائق", false, true),
        new("driverPassword", "كلمة مرور السائق", false, true), new("driverCc", "رمز الدولة لهاتف السائق", false, true), new("driverPhone", "رقم هاتف السائق", false, true),
        new("driverActive", "حالة السائق (نشط)", false, true), new("qr", "تفعيل رمز QR", false),
    ];
    public static readonly Dictionary<string, string> Labels = Columns.ToDictionary(c => c.Key, c => c.Header);
    /// <summary>الحقول التي يعدّلها العميل داخل المحادثة (تصحيح صف أو إضافة يدوية)</summary>
    public static readonly string[] Editable = ["branch", "code", "nameAr", "nameEn", "plateNumber", "l1", "l2", "l3", "vehicleType", "fuel", "workDays", "consumption", "manufacturer", "model", "color", "vin", "internalNo", "year", "tank", "rate", "odometer", "qr"];
    public const string SampleCode = "SAMPLE";

    public static readonly Dictionary<string, string> FuelNames = new() { ["gasoline91"] = "بنزين 91", ["gasoline95"] = "بنزين 95", ["gasoline98"] = "بنزين 98", ["diesel"] = "ديزل" };
    public static readonly Dictionary<string, string> ConsumptionNames = new() { ["group"] = "مجموعة", ["trip"] = "رحلة", ["custom_group"] = "مجموعة مخصصة" };
    public static readonly string[] DayNames = ["الأحد", "الإثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت"];

    // ---------- القوائم من ورقة LookupData ----------
    public record Catalog(string[] VehicleTypes, string[] Fuels, string[] Consumption, string[] Letters, List<(int Id, string Name)> Manufacturers, List<(int ManufacturerId, int Id, string Name)> Models);
    public static string TemplatePath => Path.Combine(AppContext.BaseDirectory, "Assets", "vehicles-import-template.xlsx");
    static readonly Lazy<Catalog> catalog = new(LoadCatalog);
    public static Catalog Lists => catalog.Value;

    static Catalog LoadCatalog()
    {
        using var wb = new XLWorkbook(TemplatePath);
        var ws = wb.Worksheet("LookupData");
        string[] ColVals(string c) => [.. ws.Column(c).CellsUsed().Select(x => x.GetFormattedString().Trim()).Where(x => x.Length > 0)];
        var mans = ColVals("D").Select(IdName).Where(x => x.Id > 0).ToList();
        var models = new List<(int, int, string)>();
        foreach (var row in ws.RowsUsed())
        {
            var h = row.Cell("H").GetFormattedString(); var i = row.Cell("I").GetFormattedString();
            if (int.TryParse(h, out var mid) && IdName(i) is { Id: > 0 } m) models.Add((mid, m.Id, m.Name));
        }
        return new Catalog(ColVals("A"), ColVals("B"), ColVals("C"), ColVals("F"), mans, models);
    }
    /// <summary>«165 - بي واي دي» ← (165، «بي واي دي»)</summary>
    static (int Id, string Name) IdName(string v)
    {
        var p = v.IndexOf(" - ", StringComparison.Ordinal);
        return p > 0 && int.TryParse(v[..p].Trim(), out var id) ? (id, v[(p + 3)..].Replace(' ', ' ').Trim()) : (0, v.Trim());
    }
    public static byte[] TemplateBytes() => File.ReadAllBytes(TemplatePath);

    // ---------- قراءة الملف ----------
    /// <summary>يطابق العناوين بأسماء أعمدة النموذج (الترتيب لا يهم). يعيد null إن غاب عمود إلزامي</summary>
    public static Dictionary<string, int> MapHeaders(string[] headers, out string[] missing)
    {
        var map = new Dictionary<string, int>();
        for (var i = 0; i < headers.Length; i++)
        {
            var h = Key(headers[i]);
            var col = Columns.FirstOrDefault(c => Key(c.Header) == h);
            if (col is not null && !map.ContainsKey(col.Key)) map[col.Key] = i;
        }
        missing = [.. Columns.Where(c => c.Required && !map.ContainsKey(c.Key)).Select(c => c.Header)];
        return map;
    }
    static string Key(string s) => Arabic.Fold(s ?? "").Replace(" ", "").Replace("(", "").Replace(")", "").ToLowerInvariant();

    /// <summary>صف الملف ← حقول نصية. أعمدة السائق لا تُخزّن (فيها كلمة مرور) — نسجّل فقط أنها كانت معبأة</summary>
    public static Dictionary<string, string> FromRow(string[] raw, Dictionary<string, int> map, out bool hadDriver)
    {
        var d = new Dictionary<string, string>();
        hadDriver = false;
        foreach (var c in Columns)
        {
            if (!map.TryGetValue(c.Key, out var i) || i >= raw.Length) continue;
            var v = raw[i]?.Trim() ?? "";
            if (c.Driver) { if (v.Length > 0 && c.Key is "driverName" or "driverUser" or "driverEmail" or "driverLicense" or "driverPhone") hadDriver = true; continue; }
            if (v.Length > 0) d[c.Key] = v;
        }
        return d;
    }
    public static bool IsSample(Dictionary<string, string> d) => d.TryGetValue("code", out var c) && c.Trim().Equals(SampleCode, StringComparison.OrdinalIgnoreCase);

    // ---------- التحقق حسب «الدليل» ----------
    public record Checked(NewVehicle? Vehicle, List<string> Issues, string PlateDisplay, string PlateKey, string? FuelType);

    public static Checked Validate(Dictionary<string, string> d, string? branchId)
    {
        var L = Lists; var issues = new List<string>();
        string? G(string k) => d.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

        var code = G("code");
        if (code is null) issues.Add("رمز المركبة مطلوب");
        else if (code.Equals(SampleCode, StringComparison.OrdinalIgnoreCase)) issues.Add("الرمز SAMPLE محجوز للصف النموذجي");
        else if (code.Length > 50) issues.Add("رمز المركبة طويل");
        var nameAr = G("nameAr"); var nameEn = G("nameEn");
        if (nameAr?.Length > 255 || nameEn?.Length > 255) issues.Add("الاسم أطول من 255 حرف");

        var num = Arabic.LatinDigits(G("plateNumber") ?? "").Replace(" ", "");
        if (num.Length == 0) issues.Add("رقم اللوحة مطلوب");
        else if (!PlateDigits().IsMatch(num)) issues.Add("رقم اللوحة من 1 إلى 4 أرقام");
        var letters = new[] { Letter(G("l1")), Letter(G("l2")), Letter(G("l3")) };
        if (letters.Any(x => x is null)) issues.Add("حروف اللوحة: اختر حرفًا من القائمة أو «-» لكل خانة");
        else if (letters.All(x => x == "-")) issues.Add("اللوحة تحتاج حرفًا واحدًا على الأقل");
        var real = letters.Where(x => x is not null and not "-").ToArray();
        var display = (string.Join(" ", real) + " " + num).Trim();
        var plateKey = string.Concat(real) + num;

        var type = Pick(G("vehicleType"), L.VehicleTypes, TypeEn);
        if (G("vehicleType") is null) issues.Add("نوع المركبة مطلوب"); else if (type is null) issues.Add("نوع المركبة غير موجود في القائمة");
        var fuel = Fuel(G("fuel"));
        if (G("fuel") is null) issues.Add("نوع الوقود مطلوب"); else if (fuel is null) issues.Add("نوع الوقود: 91 أو 95 أو 98 أو ديزل");
        var days = Days(G("workDays"));
        if (G("workDays") is null) issues.Add("أيام العمل مطلوبة"); else if (days is null) issues.Add("أيام العمل غير مفهومة (مثل: الأحد، الإثنين أو 1,2 أو الكل)");
        var cons = Consumption(G("consumption"));
        if (G("consumption") is null) issues.Add("طريقة الاستهلاك مطلوبة"); else if (cons is null) issues.Add("طريقة الاستهلاك: مجموعة أو رحلة أو مجموعة مخصصة");

        (int Id, string Name)? man = null; (int, int Id, string Name)? model = null;
        if (G("manufacturer") is { } mv)
        {
            var p = IdName(mv);
            man = L.Manufacturers.Cast<(int Id, string Name)?>().FirstOrDefault(m => p.Id > 0 ? m!.Value.Id == p.Id : Arabic.Fold(m!.Value.Name) == Arabic.Fold(p.Name));
            if (man is null) issues.Add("الشركة المصنعة غير موجودة في القائمة");
        }
        if (G("model") is { } mo)
        {
            if (G("manufacturer") is null) issues.Add("اختر الشركة المصنعة قبل الموديل");
            else if (man is { } mm)
            {
                var p = IdName(mo);
                model = L.Models.Cast<(int, int, string)?>().FirstOrDefault(x => x!.Value.Item1 == mm.Id && (p.Id > 0 ? x.Value.Item2 == p.Id : Arabic.Fold(x.Value.Item3) == Arabic.Fold(p.Name)));
                if (model is null) issues.Add("الموديل لا يتبع الشركة المصنعة المختارة");
            }
        }
        var color = G("color"); if (color?.Length > 50) issues.Add("اللون طويل");

        var vin = (G("vin") ?? "").Replace(" ", "").ToUpperInvariant();
        if (vin.Length == 0) issues.Add("رقم الهيكل مطلوب");
        else if (!Vin().IsMatch(vin)) issues.Add("رقم الهيكل 17 حرفًا من الأرقام والحروف الإنجليزية (عدا I و O و Q)");
        var internalNo = G("internalNo");
        int? year = null; if (G("year") is { } y) { if (int.TryParse(Arabic.LatinDigits(y), out var yy) && yy >= 1950 && yy <= DateTime.UtcNow.Year + 1) year = yy; else issues.Add("سنة الصنع 4 أرقام"); }
        decimal? tank = Dec(G("tank"), "سعة الخزان", issues), rate = Dec(G("rate"), "معدل استهلاك الوقود", issues);
        long? odo = null; if (G("odometer") is { } o) { if (long.TryParse(Arabic.LatinDigits(o).Replace(",", ""), out var oo) && oo >= 0) odo = oo; else issues.Add("قراءة العداد عدد صحيح"); }
        bool qr = false; if (G("qr") is { } q) { var yn = YesNo(q); if (yn is null) issues.Add("تفعيل رمز QR: نعم أو لا"); else qr = yn.Value; }

        if (string.IsNullOrEmpty(branchId)) issues.Add("الفرع غير محدد");

        NewVehicle? v = issues.Count == 0
            ? new NewVehicle(branchId!, code!, nameAr, nameEn, num, [.. letters!], display, type!, fuel!, days!, cons!, man?.Id, man?.Name, model?.Id, model?.Name, color, vin, internalNo, year, tank, rate, odo, qr)
            : null;
        return new Checked(v, issues, display, plateKey, fuel);
    }

    [GeneratedRegex(@"^\d{1,4}$")] private static partial Regex PlateDigits();
    [GeneratedRegex(@"^[A-HJ-NPR-Z0-9]{17}$")] private static partial Regex Vin();

    static readonly Dictionary<string, string> LetterEn = new() { ["A"] = "أ", ["B"] = "ب", ["J"] = "ح", ["D"] = "د", ["R"] = "ر", ["S"] = "س", ["X"] = "ص", ["T"] = "ط", ["E"] = "ع", ["G"] = "ق", ["K"] = "ك", ["L"] = "ل", ["Z"] = "م", ["N"] = "ن", ["H"] = "ه", ["U"] = "و", ["V"] = "ي" };
    public static string? Letter(string? v)
    {
        if (v is null) return null;
        v = v.Trim();
        if (v is "-" or "—" or "–" or "ـ") return "-";
        if (LetterEn.TryGetValue(v.ToUpperInvariant(), out var a)) return a;
        v = v.Replace("هـ", "ه").Replace("ى", "ي").Replace("ا", "أ").Replace("إ", "أ").Replace("آ", "أ");
        return Lists.Letters.Contains(v) && v != "-" ? v : null;
    }
    static readonly Dictionary<string, string> TypeEn = new(StringComparer.OrdinalIgnoreCase) { ["bus"] = "حافلة", ["private"] = "خصوصي", ["transport"] = "نقل", ["taxi"] = "أجرة", ["truck"] = "شاحنة", ["van"] = "فان", ["motorcycle"] = "دراجة بخارية", ["heavy equipment"] = "معدات ثقيلة", ["private transport"] = "نقل خاص", ["diplomatic"] = "دبلوماسي", ["tanker"] = "تانكر" };
    static string? Pick(string? v, string[] list, Dictionary<string, string> en)
    {
        if (v is null) return null;
        if (en.TryGetValue(v.Trim(), out var a)) return a;
        return list.FirstOrDefault(x => Arabic.Fold(x) == Arabic.Fold(v));
    }
    public static string? Fuel(string? v)
    {
        if (v is null) return null;
        var f = Arabic.Fold(Arabic.LatinDigits(v)).Replace(" ", "").ToLowerInvariant();
        return f switch
        {
            "91" or "بنزين91" or "gasoline91" => "gasoline91",
            "95" or "بنزين95" or "gasoline95" => "gasoline95",
            "98" or "بنزين98" or "gasoline98" => "gasoline98",
            "ديزل" or "diesel" or "سولار" => "diesel",
            _ => FuelNames.ContainsKey(v) ? v : null
        };
    }
    public static string? Consumption(string? v)
    {
        if (v is null) return null;
        var f = Arabic.Fold(v).Replace(" ", "").ToLowerInvariant();
        return f switch { "مجموعه" or "group" => "group", "رحله" or "trip" => "trip", "مجموعهمخصصه" or "customgroup" or "custom_group" => "custom_group", _ => null };
    }
    /// <summary>«الأحد، الإثنين» أو «1,2» أو «الكل» ← [1،2] (1 = الأحد)</summary>
    public static int[]? Days(string? v)
    {
        if (v is null) return null;
        var t = Arabic.Fold(Arabic.LatinDigits(v)).Trim().ToLowerInvariant();
        if (t is "الكل" or "كل الايام" or "all" or "كل يوم") return [1, 2, 3, 4, 5, 6, 7];
        string[] ar = ["احد", "اثنين", "ثلاثاء", "اربعاء", "خميس", "جمعه", "سبت"];
        string[] en = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"];
        var res = new SortedSet<int>();
        foreach (var part in t.Split([',', '،', ';', '؛', '/', '-', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = part.StartsWith("ال") ? part[2..] : part;
            p = p.Replace("الاثنين", "اثنين").Replace("إثنين", "اثنين");
            int d;
            if (int.TryParse(p, out d) && d is >= 1 and <= 7) { res.Add(d); continue; }
            var i = Array.FindIndex(ar, x => p == x || p == Arabic.Fold(x));
            if (i < 0) i = Array.FindIndex(en, x => p.StartsWith(x));
            if (i < 0) return null;
            res.Add(i + 1);
        }
        return res.Count == 0 ? null : [.. res];
    }
    static bool? YesNo(string v) => Arabic.Fold(v).Trim().ToLowerInvariant() switch { "نعم" or "yes" or "true" or "1" => true, "لا" or "no" or "false" or "0" => false, _ => null };
    static decimal? Dec(string? v, string name, List<string> issues)
    {
        if (v is null) return null;
        if (decimal.TryParse(Arabic.LatinDigits(v).Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) && d > 0) return d;
        issues.Add($"{name} رقم أكبر من صفر"); return null;
    }
    /// <summary>قيمة من الملف بصيغة نموذج التصحيح (أيام ← أرقام، وقود وطريقة استهلاك ← رموز)</summary>
    public static string? ForForm(string key, string? v) => v is null ? null : key switch
    {
        "workDays" => Days(v) is { } d ? string.Join(",", d) : v,
        "fuel" => Fuel(v) ?? v,
        "consumption" => Consumption(v) ?? v,
        _ => v
    };
    public static string DaysText(int[] days) => days.Length == 7 ? "كل الأيام" : string.Join("، ", days.Select(d => DayNames[d - 1]));
}
