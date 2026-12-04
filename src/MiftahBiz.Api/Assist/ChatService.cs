using MiftahBiz.Api.Auth;
using MiftahBiz.Api.Data;
using MiftahBiz.Api.Infra;
using MiftahBiz.Api.Services;

namespace MiftahBiz.Api.Assist;

public record ChatInput(string? Text, string? Action);

/// <summary>
/// نقطة دخول المحادثة: الأزرار السريعة تنفذ مباشرة بلا نموذج، والنص يمر على قواعد اللهجة أولًا، والنموذج فقط عند الحاجة.
/// النموذج يُرجع طلبًا منظمًا، والخادم يتحقق من الفترة والفرع والصلاحية قبل أي تنفيذ.
/// </summary>
public class ChatService(MiftahDb db, Requests requests, AiRouter ai, StatementService statements, ReportService reports, ImportService imports, TransferService transfers, DriverService drivers)
{
    static readonly string[] Chips = ["استخرج كشف حساب", "تقرير استهلاك", "أضف مركبات", "أضف سائق", "عدّل الرصيد"];

    public async Task<object> HandleAsync(UserCtx u, ChatInput input, CancellationToken ct)
    {
        if (!u.Company.PilotEnabled)
            return Text("مفتاح غير مفعّل لشركتك حاليًا. التجربة متاحة لعدد محدود من الشركات، وسيتواصل معكم فريق سيارة آب عند التفعيل.", []);
        var text = input.Text?.Trim();
        if (string.IsNullOrEmpty(text) && string.IsNullOrEmpty(input.Action)) throw new AppError(400, "empty", "اكتب طلبك أو اختر خدمة.");
        if (text?.Length > 500) throw new AppError(422, "too_long", "الرسالة طويلة، اختصرها في سطر أو سطرين.");
        var today = Riyadh.Today();

        Intent intent; string resolvedBy; string source;
        Request? r = null;
        if (!string.IsNullOrEmpty(input.Action))
        {
            source = "button"; resolvedBy = "button";
            intent = input.Action switch
            {
                "vehicle_report" => new Intent { Service = "schedule", AskVehicle = true, Confident = true },
                "statement" => new Intent { Service = "statement", Confident = true },
                "report" => new Intent { Service = "schedule", Confident = true },
                "report_now" => new Intent { Service = "report", Confident = true },
                "vehicles" => new Intent { Service = "vehicles", Confident = true },
                "wallets" => new Intent { Service = "wallets", Confident = true },
                "driver" => new Intent { Service = "driver", Confident = true },
                "transfer" => new Intent { Service = "transfer", Confident = true },
                _ => throw new AppError(400, "bad_action", "خدمة غير معروفة")
            };
        }
        else
        {
            source = "text";
            intent = IntentParser.Parse(text!, u.Branches, today);
            resolvedBy = "rules";
            if (!intent.Confident && intent.Why == "فرع غير معروف")
            {
                // الفرع خارج فروع المستخدم: لا فائدة من النموذج (لا يضيف فروعًا) — رد مباشر بفروعه المتاحة
                r = await requests.NewAsync(u, "chat", source, text, "rules", ct);
                requests.MarkUseful(r, r.CreatedAt); requests.Complete(r, null, null);
                await db.SaveChangesAsync(ct);
                return Text($"ما لقيت فرع «{intent.BranchText}» ضمن فروعك. فروعك المتاحة: {string.Join("، ", u.Branches.Select(b => b.Name))}.", u.Branches.Select(b => $"كشف حساب {b.Name} الشهر الماضي").ToArray(), r);
            }
            if (!intent.Confident)
            {
                r = await requests.NewAsync(u, "chat", source, text, "ai", ct);
                var o = await ai.ExtractAsync(text!, u.Branches, today, u.Company, r.Id, ct);
                r.AiProvider = o.Provider; r.AiCostSar = o.CostSar;
                if (o.Intent is not null) { intent = o.Intent; resolvedBy = "ai"; }
                else
                {
                    r.ResolvedBy = o.Provider is null ? "none" : "ai";
                    requests.MarkUseful(r, r.CreatedAt); requests.Complete(r, null, new { skipped = o.Skipped });
                    await db.SaveChangesAsync(ct);
                    var msg = o.Clarify ?? (intent.Why == "فرع غير معروف" ? $"ما لقيت فرع «{intent.BranchText}» ضمن فروعك. اختر من القائمة أو اكتب اسم المدينة." :
                        intent.Service is not null ? "ما فهمت الفترة المطلوبة. جرّب مثلًا: «الشهر الماضي» أو «من بداية الشهر لين أمس» أو «من 1/11 إلى 15/11»." :
                        Offer);
                    if (intent.Service is null && o.Clarify is not null) msg = o.Clarify + "\n" + Offer; // طلب خارج الخدمات الخمس: يعرف العميل ما يقدمه مفتاح
                    return Text(msg, Chips, r);
                }
            }
        }

        var kind = intent.Service switch
        {
            "statement" => "statement", "report" => "report_now", "schedule" => "report_schedule", "vehicles" => "vehicles_import",
            "wallets" => "wallets", "transfer" => "transfer", "driver" => "driver_add", _ => "chat"
        };
        if (r is null) r = await requests.NewAsync(u, kind, source, text, resolvedBy, ct);
        else { r.Kind = kind; r.ResolvedBy = resolvedBy; await db.SaveChangesAsync(ct); }
        try
        {
            switch (intent.Service)
            {
                case "statement":
                    return await statements.RunAsync(u, r, intent.From, intent.To, intent.Branch, intent.PeriodLabel ?? (intent.From is null ? "الشهر الماضي" : null), ct);
                case "report":
                    return await reports.NowAsync(u, r, intent.From, intent.To, intent.Branch, intent.PeriodLabel ?? (intent.From is null ? "من بداية الشهر حتى اليوم" : null), ct, intent.Plate);
                case "schedule":
                {
                    var form = await reports.FormAsync(u, intent, ct);
                    r.Status = "preview"; requests.MarkUseful(r, r.CreatedAt); await db.SaveChangesAsync(ct);
                    return new { type = "schedule_form", request = Requests.View(r), form, existing = await reports.ListAsync(u, ct) };
                }
                case "vehicles":
                {
                    var start = await imports.StartAsync(u, ct);
                    r.Status = "preview"; requests.MarkUseful(r, r.CreatedAt); await db.SaveChangesAsync(ct);
                    return new { type = "import_start", request = Requests.View(r), start };
                }
                case "wallets":
                    return await transfers.WalletsAsync(u, r, ct);
                case "driver":
                    return await drivers.FormAsync(u, r, ct);
                case "transfer":
                {
                    var w = await transfers.WalletsAsync(u, r, ct);
                    r.Status = "preview"; r.CompletedAt = null; await db.SaveChangesAsync(ct);
                    return new { type = "transfer_form", request = Requests.View(r), wallets = w };
                }
                default:
                    requests.MarkUseful(r, r.CreatedAt); requests.Complete(r, null, null); await db.SaveChangesAsync(ct);
                    return Text($"هلا {u.S.UserName.Split(' ')[0]}، أنا مفتاح. " + Offer, Chips, r);
            }
        }
        catch (AppError e)
        {
            if (r.Status is "running" or "preview") { requests.Fail(r, "validate", e.Message); await db.SaveChangesAsync(ct); }
            throw;
        }
    }

    const string Offer = "أقدر أساعدك في خمس خدمات: كشف الحساب، وتقرير الاستهلاك (للشركة أو فرع أو مركبة برقم لوحتها)، وإضافة المركبات، وإضافة سائق، وتعديل الرصيد بين المحفظة الرئيسية والفروع. باقي خدمات سيارة آب من البوابة مباشرة.";
    static object Text(string message, string[] chips, Request? r = null) => new { type = "text", message, chips, request = r is null ? null : Requests.View(r) };
}
