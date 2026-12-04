using System.Globalization;
using System.Text.RegularExpressions;
using MiftahBiz.Api.Infra;
using MiftahBiz.Api.Syarah;

namespace MiftahBiz.Api.Assist;

/// <summary>
/// طلب منظم: ما يحتاجه الخادم لتنفيذ الخدمة. يُنتج من القواعد (بلا نموذج) أو من النموذج، وفي الحالتين يتحقق الخادم منه قبل التنفيذ.
/// </summary>
public record Intent
{
    public string? Service { get; init; }          // statement | report | schedule | vehicles | wallets | transfer | help
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public string? PeriodLabel { get; init; }
    public string? Branch { get; init; }           // رقم فرع | all | main | null (غير مذكور)
    public string? BranchText { get; init; }       // اسم الفرع كما ورد، إن لم يُعرف
    public string? Frequency { get; init; }        // now | daily | weekly | monthly
    public string? Channel { get; init; }          // email | whatsapp
    public string? Time { get; init; }             // HH:mm بتوقيت الرياض
    public int? DayOfWeek { get; init; }
    public string? PortalKey { get; init; }        // خدمة من خدمات البوابة الأخرى (PortalCatalog)
    public string? Plate { get; init; }            // لوحة مركبة لتقرير مركبة واحدة
    public bool AskVehicle { get; init; }          // طلب تقرير مركبة بلا لوحة: نسأل عنها
    public bool Confident { get; init; }
    public string? Why { get; init; }               // سبب عدم الثقة
}

public static partial class IntentParser
{
    static readonly string[] Months = ["يناير", "فبراير", "مارس", "ابريل", "مايو", "يونيو", "يوليو", "اغسطس", "سبتمبر", "اكتوبر", "نوفمبر", "ديسمبر"];
    static readonly string[] Levant = ["كانون الثاني", "شباط", "اذار", "نيسان", "ايار", "حزيران", "تموز", "اب", "ايلول", "تشرين الاول", "تشرين الثاني", "كانون الاول"];
    static readonly string[] Days = ["الاحد", "الاثنين", "الثلاثاء", "الاربعاء", "الخميس", "الجمعه", "السبت"];

    public static Intent Parse(string text, IReadOnlyList<Branch> branches, DateOnly today)
    {
        var q = " " + Arabic.Fold(text) + " ";
        // خدمات البوابة الأخرى بعباراتها الخاصة أولًا («مجموعات الاستهلاك» ليست تقرير استهلاك، و«تقرير الكيلومتر» ليس تقرير الوقود)
        string? portalKey = null;
        if (!Has(q, "اضف|ضيف|اضافه") || Has(q, "سائق|سواق"))
            foreach (var s in MiftahBiz.Api.Services.PortalCatalog.All)
                if (s.Words is not null && Has(q, s.Words)) { portalKey = s.Key; break; }
        string? service = portalKey is not null ? "portal" :
            Has(q, "وزع|توزيع|حول رصيد|حول من|انقل رصيد|نقل رصيد") ? "transfer" :
            Has(q, "كشف") ? "statement" :
            Has(q, "تقرير|استهلاك|صرفنا|كم صرف|كم عبينا|لترات|تعبيات|تعبئات") ?
                (Has(q, "جدول|يومي|اسبوعي|شهري|كل يوم|كل اسبوع|كل شهر|كل احد|كل اثنين|بشكل دوري|اوقف|وقف التقرير|عدل الجدول") ? "schedule" : "report") :
            Has(q, "مركب|سيار|اضف|ضيف|اضافه|اكسل|excel|ملف") ? "vehicles" :
            Has(q, "رصيد|محفظ|ارصده") ? "wallets" :
            Has(q, "مساعد|وش تقدر|ايش تقدر|وش تسوي|كيف استخدم|هلا|السلام|مرحبا|اهلا") ? "help" : null;

        var (from, to, label, periodWords) = Period(q, today);
        var (branch, branchText) = BranchOf(q, branches);
        string? freq = Has(q, "يومي|كل يوم|يوميا") ? "daily" : Has(q, "اسبوعي|كل اسبوع|اسبوعيا|كل احد|كل اثنين|كل سبت") ? "weekly" : Has(q, "شهري|كل شهر|شهريا|اول كل شهر") ? "monthly" : Has(q, "فوري|الحين|الان|حالا") ? "now" : null;
        string? channel = Has(q, "واتس|واتساب|whatsapp") ? "whatsapp" : Has(q, "ايميل|بريد|الايميل|email|mail") ? "email" : null;
        int? dow = null;
        for (var i = 0; i < Days.Length; i++) if (q.Contains(" " + Days[i] + " ") || q.Contains(" يوم " + Days[i].Replace("ال", "") + " ") || q.Contains("كل " + Days[i].Replace("ال", ""))) dow = i;
        var time = TimeOf(q);

        // تقرير مركبة واحدة: «كم استهلاك السيارة ح ك ص 1755» أو «تقرير المركبة 1755»
        string? plate = null; var askVehicle = false;
        if (service is "report" or "schedule" || (service is "vehicles" && Has(q, "كم|استهلاك|صرف")))
        {
            plate = PlateOf(q);
            var vehicleWords = Has(q, " سياره| السياره| مركبه| المركبه| لوحه| اللوحه| سيارتي| السيارات هذي");
            if (plate is not null || vehicleWords && !Has(q, "السيارات|المركبات|سياراتنا|مركباتنا"))
            {
                if (service == "vehicles") service = "report";
                askVehicle = plate is null;
            }
        }
        if (service == "portal") plate = PlateOf(q); // بحث باللوحة داخل الخدمة (معاملات الوقود، الرحلات، المركبات…)
        if (askVehicle && service == "report") service = "schedule"; // يفتح النموذج على «مركبة محددة» ويسأل عن اللوحة

        string? why = null;
        if (service is null) why = "لم تُعرف الخدمة";
        else if (periodWords && from is null && service is not ("schedule" or "vehicles" or "wallets" or "transfer" or "help" or "portal")) why = "عبارة فترة غير مفهومة";
        else if (branchText is not null && branch is null) why = "فرع غير معروف";
        return new Intent { Service = service, From = from, To = to, PeriodLabel = label, Branch = branch, BranchText = branchText, Frequency = freq, Channel = channel, Time = time, DayOfWeek = dow, Plate = plate, PortalKey = portalKey, AskVehicle = askVehicle, Confident = why is null, Why = why };
    }

    static bool Has(string q, string alternatives) => Regex.IsMatch(q, "(" + Arabic.FoldLetters(alternatives) + ")");

    public static (DateOnly? From, DateOnly? To, string? Label, bool PeriodWords) Period(string q, DateOnly today)
    {
        var yesterday = today.AddDays(-1);
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        bool untilYesterday = Has(q, "(لين|الى|حتى|لغايه|لغاية|إلى) ?(امس|البارحه)");
        var periodWords = Has(q, @" من | لين | الى | حتى | لغايه |شهر|اسبوع| يوم |ايام|سنه|ربع|فصل|نص |نصف|موسم|\d");

        // تاريخان صريحان: من 2026-11-01 الى 2026-11-15 أو 1/11 الى 15/11
        var dates = DateRe().Matches(q).Select(m => ParseDate(m.Value, today)).Where(d => d is not null).Select(d => d!.Value).ToList();
        if (dates.Count >= 2) return (dates[0], dates[1], $"من {Riyadh.D(dates[0])} إلى {Riyadh.D(dates[1])}", true);
        if (dates.Count == 1 && Has(q, "من")) return (dates[0], untilYesterday ? yesterday : today, $"من {Riyadh.D(dates[0])} حتى {(untilYesterday ? "أمس" : "اليوم")}", true);

        if (Has(q, "الشهر الماضي|الشهر اللي فات|الشهر الي فات|الشهر السابق|الشهر المنصرم|اخر شهر|الشهر القبل|شهر الماضي"))
        {
            var s = monthStart.AddMonths(-1);
            return (s, monthStart.AddDays(-1), "الشهر الماضي", true);
        }
        if (Has(q, "هذا الشهر|الشهر الحالي|الشهر ذا|ذا الشهر|هالشهر|بدايه الشهر|اول الشهر|بداية الشهر"))
        {
            var end = untilYesterday ? yesterday : today;
            if (end < monthStart) end = monthStart;
            return (monthStart, end, untilYesterday ? "من بداية الشهر حتى أمس" : "من بداية الشهر حتى اليوم", true);
        }
        var weekStart = today.AddDays(-(int)today.DayOfWeek); // الأحد
        if (Has(q, "الاسبوع الماضي|الاسبوع اللي فات|الاسبوع الي فات|الاسبوع السابق|اخر اسبوع"))
            return (weekStart.AddDays(-7), weekStart.AddDays(-1), "الأسبوع الماضي", true);
        if (Has(q, "هذا الاسبوع|الاسبوع الحالي|هالاسبوع"))
            return (weekStart, untilYesterday ? yesterday : today, "هذا الأسبوع", true);
        var lastN = LastNRe().Match(q);
        if (lastN.Success && int.TryParse(lastN.Groups[1].Value, out var n) && n is > 0 and <= 366)
            return (today.AddDays(-n + 1), today, $"آخر {n} يوم", true);
        if (Has(q, "بدايه السنه|هذي السنه|هذه السنه|السنه الحاليه|هالسنه"))
            return (new DateOnly(today.Year, 1, 1), untilYesterday ? yesterday : today, "من بداية السنة", true);
        if (Has(q, "السنه الماضيه|السنه اللي فاتت"))
            return (new DateOnly(today.Year - 1, 1, 1), new DateOnly(today.Year - 1, 12, 31), "السنة الماضية", true);
        for (var i = 0; i < 12; i++)
        {
            var mm = MonthNumRe().Match(q);
            if (q.Contains(" " + Months[i] + " ") || q.Contains(" " + Levant[i] + " ") || (mm.Success && int.Parse(mm.Groups[1].Value) == i + 1))
            {
                var year = i + 1 > today.Month ? today.Year - 1 : today.Year;
                var ym = YearRe().Match(q); if (ym.Success) year = int.Parse(ym.Value);
                var s = new DateOnly(year, i + 1, 1); var e = s.AddMonths(1).AddDays(-1);
                if (e > today) e = today;
                return (s, e, $"شهر {i + 1}/{year}", true);
            }
        }
        if (Has(q, " اليوم ") && !Has(q, "يوم ")) return (today, today, "اليوم", true);
        if (Has(q, " امس | البارحه ") && !untilYesterday) return (yesterday, yesterday, "أمس", true);
        if (Has(q, " اليوم ")) return (today, today, "اليوم", true);
        return (null, null, null, periodWords && Has(q, @" من | لين | الى | حتى |\d|ربع|فصل|نص السنه|نصف|موسم"));
    }

    static DateOnly? ParseDate(string s, DateOnly today)
    {
        if (DateOnly.TryParseExact(s, "yyyy-M-d", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
        var p = s.Split('/');
        if (p.Length >= 2 && int.TryParse(p[0], out var day) && int.TryParse(p[1], out var mon) && mon is >= 1 and <= 12 && day is >= 1 and <= 31)
        {
            var y = p.Length == 3 && int.TryParse(p[2], out var yy) ? (yy < 100 ? 2000 + yy : yy) : today.Year;
            try { var r = new DateOnly(y, mon, Math.Min(day, DateTime.DaysInMonth(y, mon))); if (p.Length < 3 && r > today) r = r.AddYears(-1); return r; } catch { return null; }
        }
        return null;
    }

    static (string? Id, string? Text) BranchOf(string q, IReadOnlyList<Branch> branches)
    {
        if (Has(q, "كل الفروع|جميع الفروع|الشركه كلها|الشركه كامله|كامل الشركه|كل الشركه")) return ("all", null);
        if (Has(q, "المحفظه الرئيسيه|الحساب الرئيسي")) return ("main", null);
        foreach (var b in branches)
        {
            var name = Arabic.Fold(b.Name).Replace("فرع ", "").Trim();
            var city = Arabic.Fold(b.City);
            if (q.Contains(" " + name + " ") || q.Contains(" " + city + " ") || q.Contains("فرع " + name) || q.Contains("ب" + name + " ") || q.Contains("ب" + city + " ")) return (b.Id, null);
        }
        var m = BranchWordRe().Match(q);
        return m.Success ? (null, m.Groups[1].Value) : (null, null);
    }

    /// <summary>لوحة في النص: حروف مفردة (1-3) ثم أرقام (1-4)، أو أرقام بعد كلمة سيارة/مركبة/لوحة. التواريخ والأوقات والمدد لا تُعد لوحة</summary>
    public static string? PlateOf(string q)
    {
        var m = PlateLettersRe().Match(q);
        if (m.Success) return m.Groups[1].Value.Trim() + " " + m.Groups[2].Value;
        var n = PlateAfterWordRe().Match(q);
        return n.Success ? n.Groups[1].Value : null;
    }

    static string? TimeOf(string q)
    {
        var m = TimeRe().Match(q);
        if (!m.Success) return null;
        var first = m.Groups[1].Success;
        var h = int.Parse(m.Groups[first ? 1 : 3].Value);
        var mg = m.Groups[first ? 2 : 4];
        var min = mg.Success ? int.Parse(mg.Value) : 0;
        var tail = q[(m.Index + m.Length)..];
        if (Regex.IsMatch(tail, "^ ?(مساء|المسا|مسا|العصر|بالليل|الليل|م )") && h < 12) h += 12;
        if (h > 23 || min > 59) return null;
        return $"{h:00}:{min:00}";
    }

    [GeneratedRegex(@"(?<= )((?:[ء-ي] ){1,3})(\d{1,4})(?![\d/:-])")] private static partial Regex PlateLettersRe();
    [GeneratedRegex(@"(?:سياره|مركبه|لوحه|لوحتها|رقم) (?:رقم |لوحتها |اللي لوحتها |لوحه |اللوحه )?(\d{1,4})(?![\d/:-])(?! ?(يوم|ايام|اسبوع|شهر|ساعه))")] private static partial Regex PlateAfterWordRe();
    [GeneratedRegex(@"\d{4}-\d{1,2}-\d{1,2}|\d{1,2}/\d{1,2}(?:/\d{2,4})?")] private static partial Regex DateRe();
    [GeneratedRegex(@"اخر (\d{1,3}) ?(يوم|ايام)")] private static partial Regex LastNRe();
    [GeneratedRegex(@"شهر (\d{1,2})(?!\d)")] private static partial Regex MonthNumRe();
    [GeneratedRegex(@"20\d\d")] private static partial Regex YearRe();
    [GeneratedRegex(@"فرع ([^\s]+)")] private static partial Regex BranchWordRe();
    [GeneratedRegex(@"(?:الساعه|ساعه|الساعة) ?(\d{1,2})(?::(\d{2}))?|(?<!\d)(\d{1,2})(?::(\d{2}))? ?(?=الصبح|صباحا|الصباح|ص |مساء|المسا|العصر)")] private static partial Regex TimeRe();
}
