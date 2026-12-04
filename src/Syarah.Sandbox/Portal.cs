using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace Syarah.Sandbox;

/// <summary>صفحات بوابة الشركات التجريبية. مفتاح يُركّب فيها بسطر واحد: &lt;script src="{مفتاح}/embed.js" data-launch="/portal/miftah/launch"&gt;</summary>
public static class Portal
{
    static string H(object? v) => WebUtility.HtmlEncode(v?.ToString() ?? "");
    static string N(decimal v) => v.ToString("#,0.00", CultureInfo.InvariantCulture);
    public static string Sign(string secret, string uid) => Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(uid)))[..32];

    public static async Task<string> NewLaunchCodeAsync(SandboxDb db, string uid)
    {
        var code = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        db.LaunchCodes.Add(new LaunchCode { Code = code, UserId = uid, ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(2) });
        await db.SaveChangesAsync();
        return code;
    }

    const string Head = """
<!doctype html><html lang="ar" dir="rtl"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<meta name="theme-color" content="#24124a"><title>بوابة الشركات — سيارة آب</title><link rel="stylesheet" href="/brand.css"><link rel="stylesheet" href="/portal.css"></head>
""";

    public static string LoginPage(List<PortalUser> users, Dictionary<string, string> companies, bool bot = false) => Head + $"""
<body><div class="banner test">بيئة اختبار سيارة آب — بيانات اصطناعية</div>
<main style="max-width:520px">
<div class="hero"><h1>{(bot ? "مفتاح — مساعد الشركات" : "بوابة الشركات")}</h1><p>{(bot ? "ادخل بحساب شركتك في سيارة آب ليفتح لك مفتاح مباشرة" : "سيارة آب — إدارة وقود أسطولك")}</p></div>
<form class="card" method="post" action="/login{(bot ? "?next=bot" : "")}">
<h2>تسجيل الدخول</h2>
<label for="u">البريد أو رقم المستخدم</label><input id="u" name="user" autocomplete="username" required>
<label for="p">كلمة المرور</label><input id="p" name="password" type="password" autocomplete="current-password" required>
<p class="row" style="margin-top:12px"><button class="primary" type="submit">دخول</button></p>
</form>
<div class="card"><h3>حسابات التجربة (كلمة المرور: {Seed.DemoPassword})</h3>
{string.Concat(users.Select(u => $"<form method='post' action='/login{(bot ? "?next=bot" : "")}' class='svc'><input type='hidden' name='user' value='{H(u.Id)}'><input type='hidden' name='password' value='{Seed.DemoPassword}'><span><b>{H(u.Name)}</b> <span class='muted'>· {H(u.Role)} · {H(companies[u.CompanyId])}</span></span><button class='small' data-user='{H(u.Id)}'>دخول</button></form>"))}
</div></main></body></html>
""";

    // صفحة البوت: مفتاح بملء الشاشة لمستخدم البوابة المسجّل، بلا واجهة البوابة حوله
    public static string BotPage(Company co) => Head.Replace("<title>بوابة الشركات — سيارة آب</title>", $"<title>مفتاح | {H(co.Name)}</title>") + """
<body style="margin:0;height:100dvh;background:#f5f3fb">
<p id="m" style="font:15px 'Readex Pro',sans-serif;color:#5e5679;padding:32px;text-align:center">جاري فتح مفتاح…</p>
<script>
function go(){fetch('/portal/miftah/launch',{method:'POST',credentials:'same-origin',headers:{'X-Requested-With':'miftah'}})
.then(function(r){if(r.status===401){location.href='/login?next=bot';throw 0}if(!r.ok)throw new Error(r.status);return r.json()})
.then(function(d){var f=document.createElement('iframe');f.src=d.url+'&mode=bot';f.title='مفتاح';f.allow='clipboard-write';
f.style.cssText='border:0;width:100%;height:100dvh;display:block';document.body.innerHTML='';document.body.appendChild(f)})
.catch(function(e){if(e!==0)document.getElementById('m').textContent='تعذر فتح مفتاح. حدّث الصفحة وحاول مرة ثانية.'})}
addEventListener('message',function(e){if(e.data==='miftah:relaunch')go();if(e.data==='miftah:logout'){var l=document.createElement('form');l.method='post';l.action='/logout';document.body.appendChild(l);l.submit()}});
go();
</script>
</body></html>
""";

    public static string Layout(PortalUser u, Company co, string active, string body, string miftahUrl)
    {
        string Item(string key, string href, string label, string icon) => $"<a class='item{(key == active ? " on" : "")}' href='{href}'><span class='ic'><svg viewBox='0 0 24 24'>{icon}</svg></span><span class='lb'>{label}</span></a>";
        return Head + $"""
<body class="admin">
<div class="banner test">بيئة اختبار سيارة آب — بيانات اصطناعية</div>
<div class="shell">
<aside id="side"><div class="side-head"><a class="brand" href="/"><span class="brand-ar">سيارة آب</span><span class="brand-en">SyarahApp</span><span class="brand-sub">بوابة الشركات</span></a></div>
<nav id="nav">
{Item("home", "/", "الرئيسية", "<path d='M4 11l8-7 8 7v8a1 1 0 0 1-1 1h-4v-6H9v6H5a1 1 0 0 1-1-1z'/>")}
{Item("statement", "/statement", "كشف الحساب", "<path d='M7 3h8l4 4v14H7z'/><path d='M9 12h8M9 16h8M9 8h4'/>")}
{Item("vehicles", "/vehicles", "المركبات", "<path d='M3 13l2-6h14l2 6v5h-3v-2H6v2H3z'/><circle cx='7.5' cy='13.5' r='1'/><circle cx='16.5' cy='13.5' r='1'/>")}
<div class="sep"></div>
<form method="post" action="/logout"><button class="item" type="submit"><span class="ic"><svg viewBox="0 0 24 24"><path d="M15 4h4v16h-4M10 8l-4 4 4 4M6 12h10"/></svg></span><span class="lb">خروج</span></button></form>
</nav></aside>
<div class="main">
<header class="bar"><h1 id="co-name">{H(co.Name)}</h1>
<div id="who"><span class="chip"><span class="avatar">{H(u.Name[..1])}</span><span><b>{H(u.Name)}</b><small>{H(u.Role)}</small></span></span></div></header>
<main id="app">{body}</main></div></div>
<script src="{H(miftahUrl)}/embed.js" data-launch="/portal/miftah/launch" data-company="{H(co.Name)}" defer></script>
</body></html>
""";
    }

    public static string Home(PortalUser u, Company co, object wallets)
    {
        var list = ((System.Collections.IEnumerable)wallets).Cast<dynamic>().ToList();
        return $"""
<div class="hero"><h1>أهلًا {H(u.Name)}</h1><p>اطلب كشف الحساب أو جدول تقرير أو أضف مركبات من «مفتاح» في أسفل الصفحة.</p></div>
<div class="grid">{string.Concat(list.Select(w => $"<div class='stat'><span>{H(w.name)}</span><b>{N((decimal)w.balance)} <small class='muted'>ريال</small></b></div>"))}</div>
""";
    }

    public static string StatementPage(DateOnly f, DateOnly t, string? branch, List<Branch> branches, PortalLedger.Summary s, bool all) => $"""
<form class="card row" method="get" action="/statement">
<div><label for="from">من</label><input id="from" type="date" name="from" value="{f:yyyy-MM-dd}"></div>
<div><label for="to">إلى</label><input id="to" type="date" name="to" value="{t:yyyy-MM-dd}"></div>
<div><label for="branch">النطاق</label><select id="branch" name="branch">{(all ? "<option value=''>كل الشركة</option><option value='main'" + (branch == "main" ? " selected" : "") + ">المحفظة الرئيسية</option>" : "")}{string.Concat(branches.Select(b => $"<option value='{b.Id}' {(b.Id == branch ? "selected" : "")}>{H(b.Name)}</option>"))}</select></div>
<div style="align-self:flex-end"><button class="primary">عرض</button></div></form>
<div class="grid" id="portal-totals">
<div class="stat"><span>الرصيد الافتتاحي</span><b data-k="opening">{N(s.OpeningBalance)}</b></div>
<div class="stat"><span>إجمالي الدائن</span><b data-k="credits">{N(s.TotalCredits)}</b></div>
<div class="stat"><span>إجمالي المدين</span><b data-k="debits">{N(s.TotalDebits)}</b></div>
<div class="stat"><span>الرصيد الختامي</span><b data-k="closing">{N(s.ClosingBalance)}</b></div>
<div class="stat"><span>عدد الحركات</span><b data-k="count">{s.Count}</b></div></div>
<div class="card tablewrap"><table><thead><tr><th>المرجع</th><th>التاريخ</th><th>البيان</th><th>دائن</th><th>مدين</th></tr></thead><tbody>
{string.Concat(s.Lines.Take(200).Select(l => $"<tr><td>{H(l.Ref)}</td><td>{l.At.ToOffset(Riyadh.Offset):yyyy-MM-dd HH:mm}</td><td>{H(l.Description)}</td><td>{(l.Credit > 0 ? N(l.Credit) : "")}</td><td>{(l.Debit > 0 ? N(l.Debit) : "")}</td></tr>"))}
</tbody></table>{(s.Lines.Count > 200 ? "<p class='muted'>يعرض أول 200 حركة</p>" : "")}</div>
""";

    public static string VehiclesPage(List<Vehicle> list, Dictionary<string, string> branches) => $"""
<div class="card"><h2>المركبات ({list.Count})</h2><div class="tablewrap"><table id="vehicles"><thead><tr><th>اللوحة</th><th>الرمز</th><th>النوع</th><th>الفرع</th><th>الوقود</th><th>رقم الهيكل</th><th>المصدر</th><th>أضيفت</th></tr></thead><tbody>
{string.Concat(list.Select(v => $"<tr data-plate='{H(v.Plate)}'><td>{H(v.PlateDisplay)}</td><td>{H(v.Code)}</td><td>{H(v.VehicleType)}</td><td>{H(branches.GetValueOrDefault(v.BranchId))}</td><td>{H(v.FuelType)}</td><td dir='ltr'>{H(v.Vin)}</td><td>{(v.Source == "miftah" ? "<span class='pill brand'>مفتاح</span>" : "البوابة")}</td><td>{v.CreatedAt.ToOffset(Riyadh.Offset):yyyy-MM-dd}</td></tr>"))}
</tbody></table></div></div>
""";
}
