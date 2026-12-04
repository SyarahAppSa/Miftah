using System.Text.Json;
using System.Text.RegularExpressions;
using MiftahBiz.Api.Auth;
using MiftahBiz.Api.Data;
using MiftahBiz.Api.Infra;
using MiftahBiz.Api.Syarah;

namespace MiftahBiz.Api.Services;

/// <summary>
/// خدمات بوابة الشركات الأخرى من مفتاح: كل خدمة في PortalCatalog تُقرأ من سيارة آب بهوية الموظف ونطاقه، وتُعرض جدولًا
/// بملخص وتنزيل Excel. الكتابة (إضافة سائق، حظر/إلغاء حظر محطة، تذكرة دعم) بمعاينة ثم اعتماد ثم تنفيذ بمفتاح منع تكرار.
/// </summary>
public class PortalService(MiftahDb db, ISyarahClient syarah, Requests requests, Controls controls, AuditLog audit, TimeProvider clock)
{
    public const int MaxShown = 200;
    static readonly Dictionary<string, string> PermNames = new()
    {
        ["vehicles.view"] = "عرض المركبات", ["drivers.view"] = "عرض السائقين", ["drivers.manage"] = "إدارة السائقين", ["stations.manage"] = "حظر المحطات",
        ["trips.view"] = "سجل الرحلات", ["invoices.view"] = "الفواتير والاشتراك", ["users.view"] = "عرض المستخدمين", ["support.create"] = "الدعم", ["reports.view"] = "التقارير"
    };

    async Task<PSvc> GuardAsync(UserCtx u, string key, CancellationToken ct)
    {
        var s = PortalCatalog.Find(key) ?? throw new AppError(404, "unknown_service", "خدمة غير معروفة.");
        if (!await controls.FeatureAsync("portal", ct)) throw new AppError(503, "feature_off", "خدمات البوابة الأخرى متوقفة مؤقتًا في مفتاح. افتحها من البوابة مباشرة.");
        if (s.Perm is not null && !u.Can(s.Perm)) throw new AppError(403, "forbidden", $"صلاحيتك في سيارة آب لا تشمل «{PermNames.GetValueOrDefault(s.Perm, s.Name)}».");
        if (s.CompanyOnly && u.Scope is not null) throw new AppError(403, "out_of_scope", $"«{s.Name}» على مستوى الشركة، وصلاحيتك محصورة في فروع محددة.");
        return s;
    }

    (DateOnly F, DateOnly T) Period(PSvc s, DateOnly? from, DateOnly? to)
    {
        var today = Riyadh.Today(clock);
        var t = to ?? today; if (t > today) t = today;
        var f = from ?? (s.DefaultFrom == "year" ? new DateOnly(t.Year, 1, 1) : new DateOnly(t.Year, t.Month, 1));
        if (f > t) throw new AppError(422, "invalid_period", "بداية الفترة بعد نهايتها.");
        if (t.DayNumber - f.DayNumber > 366) throw new AppError(422, "invalid_period", "أقصى فترة سنة واحدة.");
        return (f, t);
    }

    record Fetched(PSvc S, DateOnly? F, DateOnly? T, string? Branch, string? Q, List<JsonElement> Rows);
    async Task<Fetched> FetchAsync(UserCtx u, PSvc s, DateOnly? from, DateOnly? to, string? branch, string? q, CancellationToken ct)
    {
        DateOnly? f = null, t = null;
        if (s.Period) (f, t) = Period(s, from, to);
        string? b = null;
        if (s.Branch) { b = u.BranchFor(branch); if (b == "main") b = null; }
        q = s.Search && !string.IsNullOrWhiteSpace(q) ? q.Trim()[..Math.Min(40, q.Trim().Length)] : null;
        var query = new List<KeyValuePair<string, string?>> { new("from", f is null ? null : Riyadh.D(f.Value)), new("to", t is null ? null : Riyadh.D(t.Value)), new("branchId", b), new("q", q) };
        JsonElement e;
        try { e = await syarah.GetJsonAsync(u.UserId, u.CompanyId, s.Path, query, ct); }
        catch (SyarahUnavailableException ex) { throw new AppError(503, "syarah_unavailable", ex.Message + ". أعد المحاولة بعد قليل."); }
        catch (SyarahRuleException ex) { throw new AppError(ex.Status == 403 ? 403 : 422, ex.Code, ex.Message); }
        return new(s, f, t, b, q, e.ValueKind == JsonValueKind.Array ? e.EnumerateArray().ToList() : [e]);
    }

    static object? Cell(JsonElement row, PCol c)
    {
        if (!row.TryGetProperty(c.Key, out var v) || v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        return c.Fmt switch
        {
            "money" or "num" or "pct" => v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : decimal.TryParse(v.GetString(), out var d) ? d : null,
            "int" => v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : null,
            "datetime" => v.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(v.GetString(), out var dt) ? dt : null,
            "date" => v.ValueKind == JsonValueKind.String && DateOnly.TryParse(v.GetString(), out var da) ? da : null,
            "fuel" => v.GetString() switch { "gasoline91" => "بنزين 91", "gasoline95" => "بنزين 95", "gasoline98" => "بنزين 98", "diesel" => "ديزل", var x => x },
            _ => v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString()
        };
    }

    /// <summary>الصفوف الأعلى في عمود Hot (أو لمعاملات الوقود: تعبئات أعلى المركبات لترات) — تُلوَّن بالأصفر</summary>
    static HashSet<int> HotRows(PSvc s, List<JsonElement> rows)
    {
        if (s.Hot is null || rows.Count < 2) return [];
        var col = s.Cols.First(c => c.Key == s.Hot);
        if (s.Key == "fuel_tx")
        {
            var byPlate = rows.Select((r, i) => (i, plate: Cell(r, s.Cols.First(c => c.Key == "plate")) as string, l: Cell(r, col) as decimal? ?? 0)).Where(x => x.plate is not null).ToList();
            var top = byPlate.GroupBy(x => x.plate).OrderByDescending(g => g.Sum(x => x.l)).Take(ExcelKit.HotCount(byPlate.Select(x => x.plate).Distinct().Count())).Select(g => g.Key).ToHashSet();
            return byPlate.Where(x => top.Contains(x.plate)).Select(x => x.i).ToHashSet();
        }
        var n = ExcelKit.HotCount(rows.Count);
        return rows.Select((r, i) => (i, v: Cell(r, col) as decimal? ?? decimal.MinValue)).Where(x => x.v > 0).OrderByDescending(x => x.v).Take(n).Select(x => x.i).ToHashSet();
    }

    public async Task<object> ViewAsync(UserCtx u, Request r, string key, DateOnly? from, DateOnly? to, string? branch, string? q, CancellationToken ct)
    {
        var s = await GuardAsync(u, key, ct);
        Fetched x;
        try { x = await FetchAsync(u, s, from, to, branch, q, ct); }
        catch (AppError e) { requests.Fail(r, "fetch_" + key, e.Message); await db.SaveChangesAsync(ct); throw; }
        r.ParamsJson = Json.S(new { service = key, from = x.F, to = x.T, branch = x.Branch, q = x.Q });
        requests.MarkUseful(r, r.CreatedAt);
        requests.Complete(r, null, new { service = key, rows = x.Rows.Count });
        await db.SaveChangesAsync(ct);
        var hot = HotRows(s, x.Rows);
        var sums = s.Cols.Where(c => c.Sum).Select(c => new { key = c.Key, label = c.Label, fmt = c.Fmt, value = x.Rows.Sum(r0 => Cell(r0, c) as decimal? ?? 0) });
        return new
        {
            type = "portal_table", request = Requests.View(r),
            service = new { s.Key, s.Name, group = PortalCatalog.Groups.First(g => g.Key == s.Group).Name, s.Intro, s.HotNote, s.Period, s.Branch, s.Search, s.Empty },
            filters = new { from = x.F, to = x.T, branch = x.Branch ?? "all", q = x.Q },
            branches = s.Branch ? (u.Scope is null ? u.Branches.Prepend(new Branch("all", "كل الشركة", "")) : u.Branches) : null,
            columns = s.Cols.Select(c => new { c.Key, c.Label, c.Fmt }),
            rows = x.Rows.Take(MaxShown).Select((row, i) => new
            {
                cells = s.Cols.Select(c => Cell(row, c)), hot = hot.Contains(i),
                id = row.TryGetProperty("id", out var id) ? id.ToString() : null,
                banned = row.TryGetProperty("banned", out var bn) && bn.ValueKind == JsonValueKind.True
            }),
            total = x.Rows.Count, sums, hotCount = hot.Count,
            actions = (s.Actions ?? []).Where(a => u.Can(a.Perm)).Select(a => new { a.Key, a.Label, a.Kind, a.RowWhen }),
            form = (s.Actions ?? []).Any(a => a.Key == "add_driver" && u.Can(a.Perm)) ? new { branches = u.Branches } : null
        };
    }

    public async Task<(byte[] Bytes, string Name)> ExcelAsync(UserCtx u, string key, DateOnly? from, DateOnly? to, string? branch, string? q, CancellationToken ct)
    {
        var s = await GuardAsync(u, key, ct);
        var x = await FetchAsync(u, s, from, to, branch, q, ct);
        var hot = HotRows(s, x.Rows);
        using var wb = new ClosedXML.Excel.XLWorkbook();
        var ws = ExcelKit.Sheet(wb, s.Name.Length > 31 ? s.Name[..31] : s.Name);
        var cols = s.Cols.Select(c => new ExcelKit.Col(c.Label, c.Width, c.Fmt switch { "money" or "num" => ExcelKit.Money, "int" => ExcelKit.Int, "pct" => ExcelKit.Pct, "date" => ExcelKit.Day, "datetime" => ExcelKit.When, _ => null }, c.Sum)).ToArray();
        var scope = x.Branch is null ? (u.Scope is null ? "كل الشركة" : string.Join("، ", u.Branches.Select(b => b.Name))) : u.ScopeLabel(x.Branch);
        var meta = $"{u.S.CompanyName}  ·  {scope}{(x.F is null ? "" : $"  ·  الفترة {Riyadh.D(x.F.Value)} إلى {Riyadh.D(x.T!.Value)}")}{(x.Q is null ? "" : $"  ·  بحث: {x.Q}")}  ·  أُنشئ {Riyadh.Fmt(clock.GetUtcNow())}  ·  المصدر: نظام سيارة آب";
        var row = ExcelKit.Header(ws, cols.Length, s.Name, meta);
        if (hot.Count > 0 && s.HotNote is not null) row = ExcelKit.Note(ws, row, cols.Length, s.HotNote + ".", ExcelKit.HotSoft) + 1;
        ExcelKit.Table(ws, row, cols, x.Rows.Select(r0 => s.Cols.Select(c => Cell(r0, c)).ToArray()).ToList(), hot: i => hot.Contains(i));
        await audit.WriteAsync(u.UserId, "customer", "portal.download", key, u.CompanyId, detail: $"{x.Rows.Count} صف", ct: ct);
        return (ExcelKit.Save(wb), $"{key}-{Riyadh.D(Riyadh.Today(clock))}.xlsx");
    }

    // ---------------- الإجراءات: معاينة ← اعتماد ← تنفيذ ----------------
    public record ActionInput(string Service, string Action, Dictionary<string, string?>? Input);
    record Planned(string Title, List<string[]> Lines, string Method, string Path, object? Body, string? Note);

    async Task<Planned> PlanAsync(UserCtx u, ActionInput a, CancellationToken ct)
    {
        var s = await GuardAsync(u, a.Service, ct);
        var act = (s.Actions ?? []).FirstOrDefault(x => x.Key == a.Action) ?? throw new AppError(400, "bad_action", "إجراء غير معروف لهذه الخدمة.");
        if (!u.Can(act.Perm)) throw new AppError(403, "forbidden", $"صلاحيتك في سيارة آب لا تشمل «{PermNames.GetValueOrDefault(act.Perm, act.Label)}».");
        var i = a.Input ?? [];
        string? V(string k, int max = 200) => i.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim()[..Math.Min(max, v.Trim().Length)] : null;
        switch (a.Action)
        {
            case "add_driver":
            {
                var name = V("name", 60) ?? throw new AppError(422, "name_required", "اكتب اسم السائق.");
                if (name.Length < 3) throw new AppError(422, "name_required", "اسم السائق قصير.");
                var phone = Regex.Replace(Arabic.LatinDigits(V("phone", 20) ?? ""), "[^0-9]", "");
                if (phone.StartsWith("05")) phone = "966" + phone[1..];
                if (!Regex.IsMatch(phone, "^9665\\d{8}$")) throw new AppError(422, "phone_invalid", "رقم الجوال غير صحيح. مثال: 0551234567");
                var branch = u.BranchFor(V("branchId", 20));
                if (branch is null or "main") throw new AppError(422, "branch_required", "اختر فرع السائق.");
                string? vehicleId = null, plate = null;
                if (V("plate", 20) is { } p)
                {
                    var fleet = await syarah.GetJsonAsync(u.UserId, u.CompanyId, "fleet", [new("q", p), new("branchId", branch)], ct);
                    var hits = fleet.EnumerateArray().Where(v => v.GetProperty("branchId").GetString() == branch).ToList();
                    if (hits.Count != 1) throw new AppError(422, "plate_unknown", hits.Count == 0 ? $"ما لقيت مركبة «{p}» في {u.ScopeLabel(branch)}." : "أكثر من مركبة تطابق اللوحة، اكتبها كاملة بالحروف.");
                    vehicleId = hits[0].GetProperty("id").GetString(); plate = hits[0].GetProperty("plate").GetString();
                }
                return new("إضافة سائق", [["الاسم", name], ["الجوال", "+" + phone[..5] + "•••" + phone[^3..]], ["الفرع", u.ScopeLabel(branch)], ["المركبة", plate ?? "بدون مركبة الآن"]],
                    "POST", "drivers", new { branchId = branch, name, phone = "+" + phone, vehicleId }, "بيانات دخول السائق يرسلها نظام سيارة آب له برسالة نصية — لا تمر على مفتاح.");
            }
            case "ban" or "unban":
            {
                if (!int.TryParse(V("stationId", 10), out var sid)) throw new AppError(422, "station_required", "اختر المحطة.");
                var all = await syarah.GetJsonAsync(u.UserId, u.CompanyId, "stations", [], ct);
                var st = all.EnumerateArray().FirstOrDefault(x => x.GetProperty("id").GetInt32() == sid);
                if (st.ValueKind == JsonValueKind.Undefined) throw new AppError(404, "station_unknown", "المحطة غير موجودة.");
                var banned = st.GetProperty("banned").GetBoolean(); var name = st.GetProperty("name").GetString()!;
                if (a.Action == "ban" && banned) throw new AppError(409, "already_banned", $"«{name}» محظورة مسبقًا.");
                if (a.Action == "unban" && !banned) throw new AppError(409, "not_banned", $"«{name}» غير محظورة.");
                var reason = V("reason", 120);
                return a.Action == "ban"
                    ? new("حظر محطة وقود", [["المحطة", name], ["المدينة", st.GetProperty("city").GetString()!], ["السبب", reason ?? "بدون سبب"]], "POST", "station-bans", new { stationId = sid, reason }, "بعد الحظر لن تقبل هذه المحطة تعبئة أي مركبة من مركبات شركتك.")
                    : new("إلغاء حظر محطة", [["المحطة", name], ["المدينة", st.GetProperty("city").GetString()!]], "DELETE", $"station-bans/{sid}", null, "بعد الإلغاء تقبل المحطة تعبئة مركباتك من جديد.");
            }
            case "ticket":
            {
                var subject = V("subject", 120) ?? throw new AppError(422, "subject_required", "اكتب عنوان المشكلة.");
                var body = V("body", 2000) ?? throw new AppError(422, "body_required", "اكتب تفاصيل المشكلة.");
                if (subject.Length < 3 || body.Length < 5) throw new AppError(422, "too_short", "وضّح المشكلة أكثر قليلًا.");
                return new("تذكرة دعم", [["الموضوع", subject], ["التفاصيل", body.Length > 160 ? body[..160] + "…" : body]], "POST", "support-tickets", new { subject, body }, "يتابعها فريق دعم سيارة آب ويرد عليك برقم التذكرة.");
            }
            default: throw new AppError(400, "bad_action", "إجراء غير معروف.");
        }
    }

    public async Task<object> PreviewAsync(UserCtx u, ActionInput a, CancellationToken ct)
    {
        var p = await PlanAsync(u, a, ct);
        var r = await requests.NewAsync(u, "portal_action", "button", null, "button", ct);
        r.Status = "preview"; r.ParamsJson = Json.S(a);
        requests.MarkUseful(r, r.CreatedAt);
        await db.SaveChangesAsync(ct);
        return new { type = "portal_preview", request = Requests.View(r), title = p.Title, lines = p.Lines, note = p.Note, service = a.Service };
    }

    public async Task<object> ConfirmAsync(UserCtx u, Request r, CancellationToken ct)
    {
        var a = Json.D<ActionInput>(r.ParamsJson) ?? throw new AppError(409, "bad_state", "الطلب غير صالح.");
        var retry = r.Status == "failed" && r.ErrorStep == "syarah_unavailable";
        if (r.Status != "preview" && !retry) throw new AppError(409, "not_preview", "هذا الطلب ليس بانتظار الاعتماد.");
        var p = await PlanAsync(u, a, ct); // تحقق ثانٍ لحظة الاعتماد: الصلاحية والحالة الآن
        await requests.ClaimAsync(r, r.Status, "running", ct);
        var key = "pa-" + r.Id.ToString("N");
        try
        {
            WriteResult res;
            var op = retry ? await syarah.OperationAsync(u.CompanyId, key, ct) : new OperationLookup(false, 0, null, default);
            res = op.Found ? new WriteResult(op.Status, op.OperationRef, op.Response, true)
                : await syarah.WriteJsonAsync(u.UserId, u.CompanyId, p.Method == "DELETE" ? HttpMethod.Delete : HttpMethod.Post, p.Path, p.Body, key, ct);
            if (res.Status is >= 200 and < 300)
            {
                var refNo = res.Result.TryGetProperty("ticketRef", out var tr) ? tr.GetString() : res.Result.TryGetProperty("driverId", out var di) ? di.GetString() : res.OperationRef;
                requests.Complete(r, refNo, res.Result);
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(u.UserId, "customer", $"portal.{a.Action}", r.Ref, u.CompanyId, detail: p.Title + " · " + string.Join(" · ", p.Lines.Take(2).Select(l => l[1])), ct: ct);
                return new { type = "portal_done", request = Requests.View(r), title = p.Title, lines = p.Lines, refNo, service = a.Service, message = a.Action switch
                {
                    "add_driver" => "أُضيف السائق في سيارة آب، وتصله بيانات الدخول برسالة نصية.",
                    "ban" => "حُظرت المحطة لمركبات شركتك.", "unban" => "أُلغي حظر المحطة.", _ => "فُتحت التذكرة، وبيتواصل معك فريق الدعم."
                } };
            }
            var msg = res.Result.TryGetProperty("message", out var m) ? m.GetString() ?? "رفض من سيارة آب" : "رفض من سيارة آب";
            requests.Fail(r, "rejected", msg);
            await db.SaveChangesAsync(ct);
            return new { type = "portal_done", request = Requests.View(r), title = p.Title, lines = p.Lines, refNo = (string?)null, service = a.Service, message = msg };
        }
        catch (SyarahUnavailableException e)
        {
            requests.Fail(r, "syarah_unavailable", e.Message + " — لم يتأكد التنفيذ. «أعد المحاولة» تتحقق أولًا ولا تكرر العملية.");
            await db.SaveChangesAsync(ct);
            return new { type = "portal_done", request = Requests.View(r), title = p.Title, lines = p.Lines, refNo = (string?)null, service = a.Service, message = r.Error, retry = true };
        }
    }
}
