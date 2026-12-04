namespace MiftahBiz.Api.Services;

/// <summary>عمود في جدول خدمة: المفتاح في رد سيارة آب، العنوان، والتنسيق (text|money|num|int|date|datetime|pct|badge)</summary>
public record PCol(string Key, string Label, string Fmt = "text", bool Sum = false, double Width = 14);
/// <summary>إجراء كتابة على خدمة: نموذج (form) أو زر على الصف (row)</summary>
public record PAction(string Key, string Label, string Kind, string Perm, string? RowWhen = null);
/// <summary>
/// خدمة من القائمة الجانبية لبوابة الشركات. Path = مسار واجهة سيارة آب v1 تحت /companies/{cid}/.
/// Period = تقبل فترة، Branch = تقبل فرعًا، Search = بحث بنص (لوحة/اسم)، Hot = العمود الذي يُرتب به الأعلى ويُلوَّن بالأصفر.
/// </summary>
public record PSvc(string Key, string Group, string Name, string Path, string? Perm, PCol[] Cols, bool Period = false, bool Branch = false, bool Search = false,
    string? Hot = null, string? HotNote = null, string? Intro = null, string? Empty = null, PAction[]? Actions = null, string? Words = null, bool CompanyOnly = false, string DefaultFrom = "month");

public static class PortalCatalog
{
    public record Group(string Key, string Name, string Icon);
    /// <summary>بنفس ترتيب القائمة الجانبية في بوابة الشركات</summary>
    public static readonly Group[] Groups =
    [
        new("vehicles", "المركبات", "car"), new("drivers", "السائقين", "driver"), new("stations", "حظر محطة وقود", "pump"), new("trips", "الرحلات", "route"),
        new("invoices", "الفواتير", "invoice"), new("reports", "التقارير", "report"), new("users", "المستخدمين", "user"), new("locations", "مواقع سيارة آب", "pin"),
        new("blog", "المدونات", "blog"), new("support", "الدعم والمساعدة", "help"), new("subscription", "اشتراك الباقة", "card"), new("offers", "العروض", "offer"),
    ];

    public static readonly PSvc[] All =
    [
        new("fleet", "vehicles", "المركبات", "fleet", "vehicles.view",
            [new("plate", "اللوحة"), new("code", "رمز المركبة"), new("vehicleType", "النوع", Width: 10), new("fuelType", "الوقود", "fuel", Width: 10), new("branch", "الفرع"), new("group", "مجموعة الاستهلاك", Width: 18), new("driver", "السائق", Width: 16), new("status", "الحالة", "badge", Width: 10), new("source", "أضيفت من", Width: 10)],
            Search: true, Intro: "مركبات شركتك في سيارة آب. ابحث باللوحة أو الرمز، أو اطلب «تقرير المركبة» لأي وحدة.", Words: "مركباتي|قائمه المركبات|قائمه السيارات|سياراتي|كم مركبه|كم سياره عندي|عرض المركبات"),
        new("groups", "vehicles", "مجموعات الاستهلاك", "consumption-groups", "vehicles.view",
            [new("name", "المجموعة", Width: 22), new("branch", "الفرع"), new("vehicles", "المركبات", "int", true, 9), new("monthlyLimit", "الحد الشهري", "money", true), new("usedThisMonth", "المستهلك هذا الشهر", "money", true, 16), new("remaining", "المتبقي", "money", true), new("usedPct", "نسبة الاستهلاك", "pct", Width: 12)],
            Hot: "usedPct", HotNote: "باللون الأصفر: المجموعات الأقرب لحدها الشهري", Words: "مجموعات الاستهلاك|مجموعه الاستهلاك|المجموعات"),
        new("moves", "vehicles", "سجل نقل المركبات", "vehicle-moves", "vehicles.view",
            [new("at", "التاريخ", "datetime", Width: 17), new("plate", "المركبة"), new("from", "من فرع"), new("to", "إلى فرع"), new("by", "بواسطة", Width: 16)],
            Period: true, DefaultFrom: "year", Empty: "لا توجد عمليات نقل في الفترة.", Words: "سجل نقل المركبات|نقل المركبات|نقل مركبه|نقل السيارات"),
        new("limits", "vehicles", "سجل معاملات حدود العمليات", "limit-changes", "vehicles.view",
            [new("at", "التاريخ", "datetime", Width: 17), new("target", "المركبة / المجموعة", Width: 20), new("kind", "نوع الحد", Width: 20), new("branch", "الفرع"), new("oldValue", "قبل", "money"), new("newValue", "بعد", "money"), new("change", "التغيير", "money"), new("by", "بواسطة", Width: 16)],
            Period: true, DefaultFrom: "year", Empty: "لا توجد تغييرات على الحدود في الفترة.", Words: "حدود العمليات|معاملات حدود|سجل الحدود|حد العمليه|الحدود"),
        new("drivers", "drivers", "السائقين", "drivers", "drivers.view",
            [new("name", "السائق", Width: 18), new("phone", "الجوال", Width: 16), new("plate", "المركبة"), new("branch", "الفرع"), new("status", "الحالة", "badge", Width: 10), new("createdAt", "أضيف", "date", Width: 12)],
            Branch: true, Search: true, Actions: [new("add_driver", "أضف سائق", "form", "drivers.manage")], Words: "السائقين|سائق|السواق|سواق|درايفر"),
        new("stations_ban", "stations", "حظر محطة وقود", "stations", "stations.manage",
            [new("name", "المحطة", Width: 28), new("city", "المدينة", Width: 12), new("brand", "الشبكة", Width: 12), new("banStatus", "الحالة", "badge", Width: 10), new("banReason", "سبب الحظر", Width: 22)],
            Search: true, Intro: "المحطات المحظورة لا تقبل تعبئة مركبات شركتك. الحظر والإلغاء بمعاينة واعتماد.",
            Actions: [new("ban", "احظر", "row", "stations.manage", "banned=false"), new("unban", "ألغِ الحظر", "row", "stations.manage", "banned=true")], Words: "حظر محطه|احظر محطه|المحطات المحظوره|منع محطه|حظر"),
        new("trips", "trips", "سجل رحلات المركبات", "trips", "trips.view",
            [new("startAt", "البداية", "datetime", Width: 17), new("plate", "المركبة"), new("driver", "السائق", Width: 16), new("from", "من", Width: 20), new("to", "إلى", Width: 20), new("km", "المسافة (كم)", "num", true, 12), new("minutes", "المدة (دقيقة)", "int", true, 12), new("branch", "الفرع")],
            Period: true, Branch: true, Search: true, Hot: "km", HotNote: "باللون الأصفر: أطول الرحلات", Words: "رحلات|الرحلات|سجل الرحلات|رحله"),
        new("monthly", "invoices", "عمليات الاستهلاك الشهري", "invoices/monthly", "invoices.view",
            [new("invoiceNo", "رقم الفاتورة", Width: 18), new("month", "الشهر", Width: 10), new("fills", "التعبئات", "int", true, 10), new("liters", "اللترات", "num", true), new("net", "قبل الضريبة", "money", true), new("vat", "ضريبة 15%", "money", true), new("total", "الإجمالي", "money", true), new("status", "الحالة", "badge", Width: 10)],
            Period: true, DefaultFrom: "year", CompanyOnly: true, Hot: "total", HotNote: "باللون الأصفر: الأشهر الأعلى صرفًا", Words: "عمليات الاستهلاك الشهري|الاستهلاك الشهري|فاتوره الشهر|فواتير الشهر|الفواتير الشهريه"),
        new("tax", "invoices", "فواتير الزكاة", "invoices/tax", "invoices.view",
            [new("invoiceNo", "رقم الفاتورة", Width: 14), new("issuedAt", "تاريخ الإصدار", "datetime", Width: 17), new("reference", "مرجع الشحن"), new("buyerVat", "الرقم الضريبي", Width: 18), new("net", "قبل الضريبة", "money", true), new("vat", "ضريبة 15%", "money", true), new("total", "الإجمالي", "money", true), new("status", "الحالة", "badge", Width: 18)],
            Period: true, DefaultFrom: "year", CompanyOnly: true, Words: "فواتير الزكاه|فاتوره ضريبيه|الفواتير الضريبيه|فواتير الضريبه|الزكاه"),
        new("odometer", "reports", "تقرير الكيلومتر", "reports/odometer", "reports.view",
            [new("plate", "المركبة"), new("code", "الرمز"), new("branch", "الفرع"), new("startKm", "عداد البداية", "int", Width: 12), new("endKm", "عداد النهاية", "int", Width: 12), new("km", "المسافة (كم)", "int", true, 12), new("liters", "اللترات", "num", true), new("kmPerLiter", "كم/لتر", "num", Width: 9), new("litersPer100", "لتر/100كم", "num", Width: 11), new("costPerKm", "تكلفة الكيلو", "num", Width: 11)],
            Period: true, Branch: true, Hot: "litersPer100", HotNote: "باللون الأصفر: الأعلى استهلاكًا لكل 100 كم", Words: "الكيلومتر|كيلومتر|العداد|عداد|الممشى|المسافه|كم مشت"),
        new("stations_total", "reports", "إجمالي استهلاك الوقود في المحطات", "reports/stations", "reports.view",
            [new("station", "المحطة", Width: 28), new("city", "المدينة", Width: 12), new("fills", "التعبئات", "int", true, 10), new("vehicles", "المركبات", "int", Width: 10), new("liters", "اللترات", "num", true), new("amount", "المبلغ (ريال)", "money", true), new("share", "الحصة", "pct", Width: 9)],
            Period: true, Branch: true, Hot: "liters", HotNote: "باللون الأصفر: المحطات الأعلى استهلاكًا", Words: "استهلاك المحطات|اجمالي استهلاك الوقود|حسب المحطه|المحطات الاكثر|في المحطات"),
        new("fuel_tx", "reports", "معاملات الوقود", "fuel-transactions", "reports.view",
            [new("at", "التاريخ", "datetime", Width: 17), new("reference", "المرجع", Width: 12), new("plate", "المركبة"), new("driver", "السائق", Width: 16), new("station", "المحطة", Width: 26), new("fuel", "الوقود", Width: 10), new("liters", "اللترات", "num", true), new("price", "سعر اللتر", "num", Width: 9), new("amount", "المبلغ (ريال)", "money", true), new("branch", "الفرع")],
            Period: true, Branch: true, Search: true, Hot: "liters", HotNote: "باللون الأصفر: تعبئات أعلى المركبات استهلاكًا", Words: "معاملات الوقود|عمليات التعبئه|التعبئات|حركات الوقود"),
        new("users", "users", "المستخدمين", "users", "users.view",
            [new("name", "الاسم", Width: 18), new("role", "الدور", Width: 16), new("email", "البريد", Width: 22), new("branches", "الفروع", Width: 18), new("permissions", "الصلاحيات", "int", Width: 10), new("status", "الحالة", "badge", Width: 10)],
            Intro: "إضافة المستخدمين وتعديل صلاحياتهم تبقى من البوابة (بإجراء التحقق فيها) — مفتاح يعرضها فقط.", Words: "المستخدمين|المستخدمون|مستخدمين|الموظفين|من عنده صلاحيه"),
        new("locations", "locations", "مواقع سيارة آب", "stations", null,
            [new("name", "المحطة", Width: 28), new("city", "المدينة", Width: 12), new("brand", "الشبكة", Width: 12), new("fuels", "الوقود المتوفر", Width: 26), new("hours", "الدوام", Width: 12), new("services", "الخدمات", Width: 16), new("banStatus", "لشركتك", "badge", Width: 10)],
            Search: true, Words: "مواقع سياره اب|المواقع|اقرب محطه|المحطات المتاحه|محطات سياره اب|وين المحطات"),
        new("blog", "blog", "المدونات", "blog", null,
            [new("title", "العنوان", Width: 44), new("category", "التصنيف", Width: 14), new("publishedAt", "التاريخ", "date", Width: 12), new("minutes", "دقائق القراءة", "int", Width: 12)],
            Words: "المدونات|المدونه|مقالات|مقال"),
        new("support", "support", "الدعم والمساعدة", "support-tickets", "support.create",
            [new("reference", "رقم التذكرة", Width: 14), new("subject", "الموضوع", Width: 34), new("status", "الحالة", "badge", Width: 10), new("at", "التاريخ", "datetime", Width: 17)],
            Intro: "اكتب مشكلتك وأفتح لك تذكرة دعم في سيارة آب برقم متابعة.", Empty: "ما عندك تذكرات سابقة.",
            Actions: [new("ticket", "افتح تذكرة دعم", "form", "support.create")], Words: "الدعم|دعم فني|مساعده|عندي مشكله|تذكره|اشتكي|شكوى"),
        new("subscription", "subscription", "اشتراك الباقة", "subscription", "invoices.view",
            [new("plan", "الباقة", Width: 16), new("vehicles", "المركبات المسجلة", "int", Width: 14), new("maxVehicles", "حد الباقة", "int", Width: 10), new("remainingVehicles", "المتبقي", "int", Width: 10), new("price", "السعر (ريال)", "money", Width: 12), new("period", "الدفع", Width: 8), new("renewsOn", "التجديد", "date", Width: 12), new("status", "الحالة", "badge", Width: 10)],
            CompanyOnly: true, Words: "اشتراك الباقه|الباقه|اشتراكي|الاشتراك|تجديد"),
        new("offers", "offers", "العروض", "offers", null,
            [new("title", "العرض", Width: 34), new("partner", "الشريك", Width: 16), new("discount", "الخصم", Width: 14), new("validUntil", "ساري حتى", "date", Width: 12), new("terms", "الشروط", Width: 26)],
            Words: "العروض|عروض|خصومات|خصم"),
    ];

    public record MItem(string Key, string Name, string? Act, bool Ok);
    /// <summary>عناصر القائمة: خدمات مفتاح الأصلية (كشف، تقرير، إضافة مركبات) + خدمات البوابة الأخرى، مرتبة كما في البوابة</summary>
    public static object Menu(Func<string?, bool> can) => new
    {
        main = new[] { new MItem("statement", "كشف الحساب", "statement", can("statement.view")), new MItem("report", "تقارير الاستهلاك وجدولتها", "report", can("reports.view")), new MItem("vehicles_add", "إضافة مركبات", "vehicles", can("vehicles.create")) },
        groups = Groups.Select(g =>
        {
            var items = new List<MItem>();
            if (g.Key == "reports") items.Add(new("vehicle_report", "استهلاك المركبة", "vehicle_report", can("reports.view")));
            items.AddRange(All.Where(s => s.Group == g.Key).Select(s => new MItem(s.Key, s.Name, null, can(s.Perm))));
            if (g.Key == "vehicles") items.Add(new("vehicles_add", "إضافة مركبات (Excel، صورة، يدوي)", "vehicles", can("vehicles.create")));
            if (g.Key == "reports") items.Add(new("report", "تقرير الاستهلاك وجدولته", "report", can("reports.view")));
            return new { g.Key, g.Name, g.Icon, items };
        })
    };

    public static PSvc? Find(string key) => All.FirstOrDefault(s => s.Key == key);
}
