// «مفتاح | اسم الشركة» داخل بوابة الشركات: محادثة + بطاقات خدمة بثلاث حالات واضحة: معاينة ← قيد التنفيذ ← محفوظة
import { $, $$, esc, num, sar, when, day, api, setToken, toast, busy, opts } from '/common.js';
const BOT_MODE = new URLSearchParams(location.search).get('mode') === 'bot';

const log = $('#log');
let me = null;
const FUEL = { gasoline91: 'بنزين 91', gasoline95: 'بنزين 95', gasoline98: 'بنزين 98', diesel: 'ديزل' };
const PERIOD = { daily: 'يومي', weekly: 'أسبوعي', monthly: 'شهري' };
const ICON = {
  statement: '<svg viewBox="0 0 24 24"><path d="M7 3h8l4 4v14H7z"/><path d="M9 12h8M9 16h8M9 8h4"/></svg>',
  report: '<svg viewBox="0 0 24 24"><path d="M4 20V10M10 20V4M16 20v-7M22 20H2"/></svg>',
  vehicles: '<svg viewBox="0 0 24 24"><path d="M3 13l2-6h14l2 6v5h-3v-2H6v2H3z"/><circle cx="7.5" cy="13.5" r="1"/><circle cx="16.5" cy="13.5" r="1"/></svg>'
};

// ---------------- الجلسة ----------------
async function start() {
  const url = new URL(location.href);
  const code = url.searchParams.get('code');
  try {
    if (code) {
      history.replaceState(null, '', BOT_MODE ? '/app/?mode=bot' : '/app/');
      const r = await api('POST', '/api/session/exchange', { code });
      sessionStorage.setItem('mft', r.token); setToken(r.token); me = r.me;
    } else {
      const t = sessionStorage.getItem('mft');
      if (!t) throw new Error('افتح مفتاح من بوابة الشركات.');
      setToken(t); me = await api('GET', '/api/me');
    }
  } catch (e) {
    $('#who').textContent = 'تعذر التحقق';
    bot(`<p>${esc(e.message)}</p><div class="actions"><button class="primary" id="relaunch">أعد الفتح</button></div>`, 'err');
    $('#relaunch')?.addEventListener('click', () => parent.postMessage('miftah:relaunch', '*'));
    return;
  }
  $('#title').textContent = me.assistantName;
  document.title = me.assistantName;
  $('#who').textContent = `${me.user.name} · ${me.user.role}`;
  if (!me.pilot) { bot(`<p>مفتاح غير مفعّل لشركتك حاليًا. التجربة متاحة لعدد محدود من الشركات.</p>`); return; }
  $('#q').disabled = false; $('#send').disabled = false;
  const first = me.user.name.split(' ')[0];
  $('#menu').hidden = false;
  const w = bot(`<p>هلا ${esc(first)} 👋 أنا <b>${esc(me.assistantName)}</b>. اختر خدمة أو اكتب طلبك بالطريقة اللي تناسبك.</p>
    <div class="quick">
      <button data-go-act="statement">${ICON.statement}استخرج كشف حساب</button>
      <button data-go-act="report">${ICON.report}جدول تقرير</button>
      <button data-go-act="vehicles">${ICON.vehicles}أضف مركبات</button>
    </div>
    <p class="sub" style="margin-top:12px">وكل خدمات بوابة الشركات:</p>${menuHtml(me.menu)}`);
  area = 'menu';
}
// وضع البوت (صفحة مستقلة بملء الشاشة): زر الإغلاق يصبح «خروج»
if (BOT_MODE) { const c = $('#close'); c.textContent = 'خروج'; c.setAttribute('aria-label', 'تسجيل الخروج'); c.classList.add('txt'); }
$('#menu').addEventListener('click', showMenu);
$('#close').addEventListener('click', () => parent.postMessage(BOT_MODE ? 'miftah:logout' : 'miftah:close', '*'));

// ---------------- الرسائل ----------------
function bot(html, cls = '') {
  const d = document.createElement('div'); d.className = 'msg bot ' + cls; d.innerHTML = html; log.appendChild(d);
  wire(d); d.scrollIntoView({ block: 'start', behavior: 'smooth' }); return d;
}
function mine(text) { const d = document.createElement('div'); d.className = 'msg me'; d.textContent = text; log.appendChild(d); d.scrollIntoView({ block: 'end' }); return d; }
function typing() { const d = document.createElement('div'); d.className = 'typing'; d.textContent = 'مفتاح يجهّز طلبك…'; log.appendChild(d); return d; }

// الخدمة المعروضة الآن: إذا انتقل العميل لخدمة أخرى (من القائمة أو بالكتابة) تُزال بطاقات الخدمة السابقة ويُفتح الجديد مباشرة
let area = null;
const AREA = { statement: 'statement', report: 'report', schedule_form: 'report', schedule_preview: 'report', schedule_saved: 'report', report_sent: 'report',
  import_start: 'vehicles', import: 'vehicles', wallets: 'wallets', transfer_form: 'wallets', transfer_preview: 'wallets', transfer_status: 'wallets' };
const areaOf = c => c.type?.startsWith('portal_') ? 'portal:' + (c.service?.key || c.service) : AREA[c.type] || null;
async function ask(body, label) {
  const mark = label ? mine(label) : null;
  const t = typing();
  try {
    const c = await api('POST', '/api/chat', body);
    const a = areaOf(c);
    if (a && area && a !== area && mark) { while (mark.previousSibling) mark.previousSibling.remove(); }
    if (a) area = a;
    render(c);
  }
  catch (e) { fail(e); }
  finally { t.remove(); }
}
function fail(e) {
  if (e.status === 401) { bot(`<p>${esc(e.message)}</p><div class="actions"><button class="primary" onclick="parent.postMessage('miftah:relaunch','*')">أعد الفتح</button></div>`, 'err'); return; }
  bot(`<p>${esc(e.message)}</p>`, 'err');
}

$('#composer').addEventListener('submit', e => {
  e.preventDefault();
  const q = $('#q'); const text = q.value.trim(); if (!text) return;
  q.value = ''; q.style.height = '';
  ask({ text }, text);
});
$('#q').addEventListener('keydown', e => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); $('#composer').requestSubmit(); } });
$('#q').addEventListener('input', e => { e.target.style.height = 'auto'; e.target.style.height = Math.min(120, e.target.scrollHeight) + 'px'; });

// أزرار مشتركة داخل البطاقات
function wire(root) {
  $$('[data-act]', root).forEach(b => b.addEventListener('click', () => ask({ action: b.dataset.act }, b.textContent.trim())));
  wireMenu(root);
  $$('[data-say]', root).forEach(b => b.addEventListener('click', () => ask({ text: b.dataset.say }, b.dataset.say)));
}

function state(r) {
  if (!r) return '';
  const label = {
    preview: 'معاينة — لم يُنفّذ بعد', queued: 'قيد التنفيذ', running: 'قيد التنفيذ',
    completed: r.kind === 'statement' || r.kind === 'report_now' || r.kind === 'wallets' ? 'مكتمل — من نظام سيارة آب' : 'محفوظة',
    partial: 'اكتملت جزئيًا', failed: 'متعثرة', cancelled: 'ملغاة'
  }[r.status] || r.statusLabel;
  const ref = r.syarahRef ? ` · ${r.kind === 'report_schedule' ? 'رقم الجدول' : r.kind === 'statement' ? 'مرجع الكشف' : 'رقم العملية'} ${esc(r.syarahRef)}` : '';
  return `<div class="state ${esc(r.status)}" data-testid="state"><span class="dot"></span>${esc(label)}${ref}</div><span class="muted mini"> · طلب ${esc(r.ref)}</span>`;
}

function render(c) {
  switch (c.type) {
    case 'text': return bot(`${c.request ? '' : ''}<p>${esc(c.message)}</p>${c.chips?.length ? `<div class="chips">${c.chips.map(x => `<button data-say="${esc(x)}">${esc(x)}</button>`).join('')}</div>` : ''}`);
    case 'statement': return statement(c);
    case 'report': return report(c);
    case 'schedule_form': return scheduleForm(c.form, c.request, c.existing);
    case 'schedule_preview': return schedulePreview(c);
    case 'schedule_saved': return bot(`${state(c.request)}<h3>تم حفظ الجدول</h3><p>${esc(c.schedule.schedule.text)} على ${esc(c.schedule.schedule.channelName)}.</p><p class="sub">الإرسال القادم: <b>${esc(c.schedule.nextRunLocal)}</b></p><div class="actions"><button id="x" class="small">جداولي</button></div>`, '').querySelector('#x').addEventListener('click', showSchedules);
    case 'import_start': return importStart(c);
    case 'import': return importCard(c);
    case 'wallets': return wallets(c);
    case 'portal_table': return portalTable(c);
    case 'portal_preview': return portalPreview(c);
    case 'portal_done': return portalDone(c);
    case 'transfer_form': return transferForm(c);
    case 'transfer_preview': return transferPreview(c);
    case 'transfer_status': return bot(`${state(c.request)}<h3>توزيع الرصيد</h3>${c.request.status === 'completed' ? `<p>نُفّذ في سيارة آب. رقم الحركة <b>${esc(c.request.syarahRef)}</b></p>` : `<p>${esc(c.request.error || 'قيد التنفيذ، سنتحقق من النتيجة.')}</p>`}`);
    default: return bot(`<p>${esc(JSON.stringify(c))}</p>`);
  }
}

// ---------------- كشف الحساب ----------------
function statement(c) {
  const t = c.totals;
  const branchOpts = (c.branches || []).map(b => `<option value="${esc(b.id)}" ${b.id === c.scope.id ? 'selected' : ''}>${esc(b.name)}</option>`).join('');
  const d = bot(`${state(c.request)}
    <h3>كشف حساب ${esc(c.scope.label)}</h3>
    <div class="sub">الفترة: <b>${esc(c.period.label)}</b> (${esc(c.period.from)} → ${esc(c.period.to)})</div>
    <div class="kv" data-testid="totals">
      <div><span>الرصيد الافتتاحي</span><b data-k="opening">${sar(t.openingBalance)}</b></div>
      <div><span>الرصيد الختامي</span><b data-k="closing">${sar(t.closingBalance)}</b></div>
      <div><span>إجمالي الدائن</span><b data-k="credits">${sar(t.totalCredits)}</b></div>
      <div><span>إجمالي المدين</span><b data-k="debits">${sar(t.totalDebits)}</b></div>
      <div><span>عدد الحركات</span><b data-k="count">${num(t.count, 0)}</b></div>
      <div><span>لترات التعبئة</span><b>${num(t.liters)}</b></div>
    </div>
    <div class="${c.reconciled ? 'check' : 'check no'}" data-testid="reconciled">${c.reconciled ? '✓ الأرقام متسقة مع سيارة آب (5 فحوص مطابقة)' : '✗ عدم اتساق في أرقام الكشف — أُبلغ الدعم'}</div>
    <details><summary>فحوص المطابقة</summary>${c.checks.map(k => `<div class="${k.ok ? 'check' : 'check no'}">${k.ok ? '✓' : '✗'} ${esc(k.name)} <span class="muted">${esc(k.detail)}</span></div>`).join('')}</details>
    <details><summary>معاينة الحركات (${num(c.lineCount, 0)})</summary><div class="tablewrap"><table class="mini"><thead><tr><th>التاريخ</th><th>البيان</th><th>دائن</th><th>مدين</th></tr></thead><tbody>
      ${c.lines.slice(0, 40).map(l => `<tr><td>${day(l.at)}</td><td>${esc(l.description)}</td><td>${l.credit ? sar(l.credit) : ''}</td><td>${l.debit ? sar(l.debit) : ''}</td></tr>`).join('')}
    </tbody></table>${c.lineCount > 40 ? `<p class="muted mini">يعرض أول 40 حركة — الكشف الكامل في ملف Excel.</p>` : ''}</div></details>
    <details><summary>غيّر الفترة أو النطاق</summary><form class="chg"><div class="row2"><div><label>من</label><input type="date" name="from" value="${esc(c.period.from)}" required></div><div><label>إلى</label><input type="date" name="to" value="${esc(c.period.to)}" required></div></div>
      <label>النطاق</label><select name="branch">${branchOpts}</select><div class="actions"><button class="primary small">اعرض الكشف</button></div></form></details>
    <div class="actions">${c.canDownload ? `<button class="primary dl">تنزيل Excel</button>` : `<span class="muted mini">التنزيل غير متاح بصلاحيتك الحالية</span>`}</div>`);
  d.querySelector('.chg').addEventListener('submit', async e => {
    e.preventDefault(); const f = new FormData(e.target);
    const btn = e.target.querySelector('button');
    await busy(btn, async () => render(await api('POST', '/api/statement', { from: f.get('from'), to: f.get('to'), branch: f.get('branch') })));
  });
  d.querySelector('.dl')?.addEventListener('click', e => busy(e.target, async () => {
    const q = new URLSearchParams({ from: c.period.from, to: c.period.to }); if (c.scope.id !== 'all') q.set('branch', c.scope.id);
    const res = await api('GET', '/api/statement.xlsx?' + q, undefined, { blob: true });
    const a = document.createElement('a'); a.href = URL.createObjectURL(await res.blob()); a.download = `كشف-${c.period.from}-${c.period.to}.xlsx`; a.click();
    toast('تم تنزيل الكشف');
  }));
}

// ---------------- التقارير ----------------
function report(c) {
  const t = c.totals; const v = c.vehicle;
  const FUELN = { gasoline91: 'بنزين 91', gasoline95: 'بنزين 95', gasoline98: 'بنزين 98', diesel: 'ديزل' };
  const d = bot(`${state(c.request)}
    <h3>تقرير الاستهلاك — ${esc(c.scope.label)}</h3><div class="sub">${esc(c.period.label)} (${esc(c.period.from)} → ${esc(c.period.to)})</div>
    ${v ? `<div class="vcard" data-testid="vehicle"><b class="plate-chip">${esc(v.plateDisplay)}</b><span>${esc(v.code || '')}</span><span>${esc(v.vehicleType || '')}</span><span>${esc(FUELN[v.fuelType] || v.fuelType)}</span><span>${esc(v.branchName || v.branchId)}</span></div>` : ''}
    <div class="kv" data-testid="report">
      <div><span>إجمالي الصرف (ريال)</span><b>${sar(t.totalAmount)}</b></div>
      <div><span>اللترات</span><b>${num(t.totalLiters)}</b></div>
      <div><span>عدد التعبئات</span><b>${num(t.fillCount, 0)}</b></div>
      ${v ? `<div><span>متوسط التعبئة (لتر)</span><b>${num(c.avgLitersPerFill)}</b></div>
      <div class="wide"><span>آخر تعبئة</span><b>${c.fills?.length ? esc(day(c.fills[0].at)) : '—'}</b><span>${c.fills?.length ? esc(c.fills[0].station || '') : ''}</span></div>`
      : `<div><span>أعلى فرع</span><b>${esc(t.topBranch?.name || '—')}</b><span>${t.topBranch ? sar(t.topBranch.amount) + ' ريال' : ''}</span></div>
      <div class="wide"><span>أعلى مركبة استهلاكًا</span><b>${esc(t.topVehicle?.plate || '—')}</b><span>${t.topVehicle ? num(t.topVehicle.liters) + ' لتر · ' + t.topVehicle.count + ' تعبئة' : ''}</span></div>`}
    </div>
    ${v ? (c.fills?.length ? `<details open><summary>التعبئات (${num(c.fillTotal, 0)})</summary><div class="tablewrap"><table class="mini"><thead><tr><th>التاريخ</th><th>المحطة</th><th>لتر</th><th>ريال</th></tr></thead><tbody>
      ${c.fills.slice(0, 30).map(x => `<tr><td>${day(x.at)}</td><td>${esc(x.station || '')}</td><td>${num(x.liters)}</td><td>${sar(x.amount)}</td></tr>`).join('')}</tbody></table></div></details>` : '<p class="muted">لا توجد تعبئات لهذه المركبة في الفترة.</p>') : ''}
    ${c.byBranch?.length > 1 ? `<details><summary>حسب الفرع</summary><table class="mini">${c.byBranch.map(b => `<tr><td>${esc(b.name)}</td><td>${sar(b.amount)} ريال</td><td>${num(b.liters)} لتر</td></tr>`).join('')}</table></details>` : ''}
    ${c.byVehicle?.length ? `<details><summary>أعلى المركبات استهلاكًا</summary><table class="mini">${c.byVehicle.map((b, i) => `<tr class="${i < 3 ? 'hot' : ''}"><td><button class="lnk" data-say="تقرير المركبة ${esc(b.plate)}">${esc(b.plate)}</button></td><td>${num(b.liters)} لتر</td><td>${sar(b.amount)} ريال</td></tr>`).join('')}</table></details>` : ''}
    <details><summary>تقرير آخر (فترة، فرع، أو مركبة)</summary><form class="chg"><div class="row2"><div><label>من</label><input type="date" name="from" value="${esc(c.period.from)}" required></div><div><label>إلى</label><input type="date" name="to" value="${esc(c.period.to)}" required></div></div>
      <label>رقم لوحة مركبة (اختياري)</label><input name="plate" value="${v ? esc(v.plateDisplay) : ''}" placeholder="مثل: ح ك ص 1755" autocomplete="off"><div class="actions"><button class="primary small">اعرض</button></div></form></details>
    <div class="actions"><button class="primary dl">تنزيل Excel</button>${c.canSchedule ? `<button class="small" data-act="report">جدوله دوريًا</button><button class="small snd">أرسله الآن</button>` : ''}</div>`);
  d.querySelector('.chg').addEventListener('submit', e => {
    e.preventDefault(); const f = new FormData(e.target); const plate = f.get('plate').trim();
    busy(e.target.querySelector('button'), async () => render(await api('POST', '/api/reports/now', { from: f.get('from'), to: f.get('to'), branch: plate ? 'vehicle' : (c.scope.id === 'vehicle' ? 'all' : c.scope.id), plate: plate || null })));
  });
  d.querySelector('.dl').addEventListener('click', e => busy(e.target, async () => {
    const q = new URLSearchParams({ from: c.period.from, to: c.period.to });
    if (v) q.set('plate', v.plateDisplay); else if (c.scope.id !== 'all') q.set('branch', c.scope.id);
    const res = await api('GET', '/api/report.xlsx?' + q, undefined, { blob: true });
    const a = document.createElement('a'); a.href = URL.createObjectURL(await res.blob());
    a.download = `تقرير-الاستهلاك-${v ? v.plateDisplay.split(' ').join('') + '-' : ''}${c.period.from}-${c.period.to}.xlsx`; a.click();
    toast('تم تنزيل التقرير');
  }));
  d.querySelector('.snd')?.addEventListener('click', async e => {
    const form = await busy(e.target, () => api('GET', '/api/schedules/form'));
    const box = document.createElement('div');
    box.innerHTML = `<label>القناة</label><div class="seg">${chan(form.channels, form.defaults.channel, 'sc')}</div><div class="rl"></div><div class="actions"><button class="primary small go">أرسل</button></div>`;
    e.target.closest('.actions').after(box);
    const draw = () => { const ch = box.querySelector('[name=sc]:checked').value; box.querySelector('.rl').innerHTML = recipients(form.recipients, ch); };
    box.querySelectorAll('[name=sc]').forEach(x => x.addEventListener('change', draw)); draw();
    box.querySelector('.go').addEventListener('click', ev => busy(ev.target, async () => {
      const ids = $$('[name=rc]:checked', box).map(x => +x.value);
      const r = await api('POST', `/api/reports/${c.request.id}/send`, { recipientIds: ids, channel: box.querySelector('[name=sc]:checked').value });
      box.innerHTML = `<div class="state queued"><span class="dot"></span>قيد الإرسال إلى ${r.recipients.map(x => esc(x.name)).join('، ')}</div>`;
    }));
  });
}
function chan(ch, sel, name = 'channel') {
  return [['email', 'الإيميل', ch.email], ['whatsapp', 'واتساب', ch.whatsapp]].map(([k, v, on]) =>
    `<label><input type="radio" name="${name}" value="${k}" ${k === sel && on ? 'checked' : ''} ${on ? '' : 'disabled'}><span>${v}${on ? '' : ' (غير مفعّل)'}</span></label>`).join('');
}
function recipients(list, channel, chosen = []) {
  const l = list.filter(r => r.channel === channel);
  if (!l.length) return `<p class="muted mini">لا يوجد مستلمون معتمدون لهذه القناة في سيارة آب.</p>`;
  return `<label>المستلمون المعتمدون في سيارة آب</label>` + l.map(r => `<label class="rcpt"><input type="checkbox" name="rc" value="${r.id}" ${r.verified ? '' : 'disabled'} ${chosen.includes(r.id) || (r.mine && r.verified && !chosen.length) ? 'checked' : ''}>${esc(r.name)} <span class="muted">${esc(r.address)}</span>${r.verified ? '' : ' <span class="pill warn">غير مؤكد</span>'}</label>`).join('');
}

function scheduleForm(f, request, existing, editing) {
  const dflt = editing ? { frequency: editing.schedule.frequency, time: editing.schedule.time, dayOfWeek: editing.schedule.dayOfWeek, dayOfMonth: editing.schedule.dayOfMonth, channel: editing.schedule.channel, branch: editing.schedule.branch, plate: editing.schedule.plate } : f.defaults;
  const chosen = editing ? editing.recipients.map(r => r.id) : [];
  const d = bot(`${request ? state(request) : ''}<h3>${editing ? 'تعديل الجدول ' + esc(editing.ref) : 'تقرير الاستهلاك'}</h3>
    <form class="sf">
      <label>نوع التقرير</label>
      <div class="seg">${(editing ? [] : [['now', 'فوري']]).concat([['daily', 'يومي'], ['weekly', 'أسبوعي'], ['monthly', 'شهري']]).map(([k, v]) => `<label><input type="radio" name="frequency" value="${k}" ${k === dflt.frequency ? 'checked' : ''}><span>${v}</span></label>`).join('')}</div>
      <div class="when">
        <div class="row2"><div class="dow"><label>اليوم</label><select name="dayOfWeek">${f.days.map((x, i) => `<option value="${i}" ${i === dflt.dayOfWeek ? 'selected' : ''}>${x}</option>`).join('')}</select></div>
        <div class="dom"><label>يوم الشهر</label><input type="number" name="dayOfMonth" min="1" max="28" value="${dflt.dayOfMonth}"></div>
        <div><label>الساعة (توقيت الرياض)</label><input type="time" name="time" value="${esc(dflt.time)}"></div></div>
        <label>القناة</label><div class="seg">${chan(f.channels, dflt.channel)}</div>
        <div class="rl"></div>
      </div>
      <label>النطاق</label><select name="branch">${f.branches.map(b => `<option value="${esc(b.id)}" ${b.id === dflt.branch ? 'selected' : ''}>${esc(b.name)}</option>`).join('')}</select>
      <div class="pl"><label>رقم لوحة المركبة</label><input name="plate" value="${esc(dflt.plate || '')}" placeholder="مثل: ح ك ص 1755 أو 1755 فقط" autocomplete="off"></div>
      <div class="actions"><button class="primary">${editing ? 'احفظ التعديل' : 'معاينة'}</button></div>
    </form>
    ${existing?.schedules?.length ? `<details><summary>جداولك الحالية (${existing.schedules.length})</summary>${existing.schedules.map(schedRow).join('')}</details>` : ''}`);
  const form = d.querySelector('.sf');
  const sync = () => {
    const fr = form.frequency.value; const now = fr === 'now';
    d.querySelector('.when').style.display = now ? 'none' : '';
    d.querySelector('.dow').style.display = fr === 'weekly' ? '' : 'none';
    d.querySelector('.dom').style.display = fr === 'monthly' ? '' : 'none';
    const veh = form.branch.value === 'vehicle'; d.querySelector('.pl').hidden = !veh; form.plate.required = veh;
    if (veh && document.activeElement === form.branch) form.plate.focus();
    form.querySelector('button.primary').textContent = now ? 'اعرض التقرير' : editing ? 'احفظ التعديل' : 'معاينة';
    const ch = form.querySelector('[name=channel]:checked')?.value || 'email';
    const keep = $$('[name=rc]:checked', form).map(x => +x.value);
    d.querySelector('.rl').innerHTML = recipients(f.recipients, ch, keep.length ? keep : chosen);
  };
  form.addEventListener('change', e => { if (e.target.name !== 'rc') sync(); }); sync();
  wireSchedules(d);
  form.addEventListener('submit', async e => {
    e.preventDefault();
    const btn = form.querySelector('button.primary');
    const plate = form.branch.value === 'vehicle' ? form.plate.value.trim() : null;
    if (form.frequency.value === 'now') return busy(btn, async () => render(await api('POST', '/api/reports/now', { branch: form.branch.value, plate })));
    const input = {
      frequency: form.frequency.value, time: form.time.value, dayOfWeek: +form.dayOfWeek.value, dayOfMonth: +form.dayOfMonth.value,
      channel: form.querySelector('[name=channel]:checked')?.value, recipientIds: $$('[name=rc]:checked', form).map(x => +x.value), branch: form.branch.value, plate
    };
    await busy(btn, async () => {
      if (editing) { const s = await api('PATCH', `/api/schedules/${editing.id}`, { action: 'edit', input }); bot(`<div class="state completed"><span class="dot"></span>محفوظ · ${esc(s.ref)}</div><p>${esc(s.schedule.text)}. الإرسال القادم <b>${esc(s.nextRunLocal)}</b></p>`); }
      else render(await api('POST', '/api/schedules/preview', { requestId: request?.id, input }));
    });
  });
}
function schedRow(s) {
  return `<div class="svc" data-sid="${s.id}"><span><b>${esc(s.schedule.text)}</b><br><span class="muted mini">${esc(s.schedule.channelName)} · ${esc(s.schedule.scopeLabel)} · ${s.status === 'active' ? 'القادم ' + esc(s.nextRunLocal) : esc(s.statusName) + (s.pausedReason ? ' — ' + esc(s.pausedReason) : '')}</span></span>
    <span class="row">${s.status === 'active' ? `<button class="small" data-sa="pause">إيقاف</button>` : `<button class="small" data-sa="resume">تشغيل</button>`}<button class="small" data-sa="edit">تعديل</button><button class="small" data-sa="delete">حذف</button></span></div>`;
}
let lastSchedules = [];
function wireSchedules(root) {
  $$('[data-sa]', root).forEach(b => b.addEventListener('click', () => busy(b, async () => {
    const id = b.closest('[data-sid]').dataset.sid; const a = b.dataset.sa;
    if (a === 'edit') { const [f, l] = await Promise.all([api('GET', '/api/schedules/form'), api('GET', '/api/schedules')]); return scheduleForm(f, null, null, l.schedules.find(x => x.id === id)); }
    if (a === 'delete' && !confirm('حذف الجدول؟ لن تُرسل تقارير بعدها.')) return;
    const s = await api('PATCH', `/api/schedules/${id}`, { action: a });
    b.closest('[data-sid]').outerHTML = s.status === 'stopped' ? `<p class="muted mini">حُذف الجدول ${esc(s.ref)}</p>` : schedRow(s);
    wireSchedules(root);
    toast(a === 'pause' ? 'أُوقف الجدول' : a === 'resume' ? 'عاد الجدول للعمل' : 'تم');
  })));
}
async function showSchedules() {
  const l = await api('GET', '/api/schedules');
  const d = bot(`<h3>جداول التقارير</h3>${l.schedules.length ? l.schedules.map(schedRow).join('') : '<p class="muted">لا توجد جداول.</p>'}`);
  wireSchedules(d);
}
function schedulePreview(c) {
  const s = c.schedule;
  const d = bot(`${state(c.request)}<h3>جدول تقرير ${esc(s.frequencyName)}</h3>
    <p>${esc(s.text)} على <b>${esc(s.channelName)}</b> — ${esc(s.scopeLabel)}</p>
    <p class="sub">الإرسال القادم: <b data-testid="next-run">${esc(c.nextRunLocal)}</b> ويغطي ${esc(c.nextCovers.from)} → ${esc(c.nextCovers.to)}</p>
    <p class="sub">المستلمون: ${c.recipients.map(r => `${esc(r.name)} <span class="muted">${esc(r.address)}</span>`).join('، ')}</p>
    ${c.sample ? `<details open><summary>شكل التقرير (آخر فترة مكتملة ${esc(c.sample.from)} → ${esc(c.sample.to)})</summary><div class="kv"><div><span>الصرف</span><b>${sar(c.sample.totals.totalAmount)}</b></div><div><span>اللترات</span><b>${num(c.sample.totals.totalLiters)}</b></div><div><span>التعبئات</span><b>${c.sample.totals.fillCount}</b></div><div><span>أعلى فرع</span><b>${esc(c.sample.totals.topBranch?.name || '—')}</b></div></div></details>` : ''}
    <div class="actions"><button class="primary ok">اعتمد الجدول</button><button class="no">إلغاء</button></div>`);
  d.querySelector('.ok').addEventListener('click', e => busy(e.target, async () => { d.querySelector('.actions').remove(); render(await api('POST', `/api/requests/${c.request.id}/confirm`)); }));
  d.querySelector('.no').addEventListener('click', e => busy(e.target, async () => { await api('POST', `/api/requests/${c.request.id}/cancel`); d.querySelector('.actions').innerHTML = '<span class="muted">أُلغي — لم يُحفظ شيء.</span>'; d.querySelector('.state').className = 'state cancelled'; d.querySelector('.state').innerHTML = '<span class="dot"></span>ملغاة'; }));
}

// ---------------- المركبات ----------------
// حقول مركبة بنموذج سيارة آب — للإضافة اليدوية ولتصحيح صف
const DAYS_DEFAULT = '1,2,3,4,5';
let makersP = null;
const makers = () => (makersP ||= api('GET', '/api/imports/makers'));
function vehicleFields(F, branches, v = {}) {
  const sel = (k, list, cur, ph = 'اختر') => `<select data-f="${k}"><option value="">${ph}</option>${list.map(([val, lab]) => `<option value="${esc(val)}" ${String(val) === String(cur ?? '') ? 'selected' : ''}>${esc(lab)}</option>`).join('')}</select>`;
  const L = F.labels; const pairs = a => a.map(x => [x, x]);
  const fuelCur = v.fuel && !F.fuels[v.fuel] ? Object.keys(F.fuels).find(k => F.fuels[k].endsWith(v.fuel) || F.fuels[k] === v.fuel) : v.fuel;
  const consCur = v.consumption && !F.consumption[v.consumption] ? Object.keys(F.consumption).find(k => F.consumption[k] === v.consumption) : v.consumption;
  const days = new Set(String(v.workDays ?? DAYS_DEFAULT).split(',').map(x => x.trim()));
  const letter = k => sel(k, pairs(F.letters), v[k] ?? '', '—');
  return `
    ${branches.length > 1 || v.branch ? `<div><label>الفرع</label>${sel('branch', branches.map(x => [x.id, x.name]), v.branch, 'اختر الفرع')}</div>` : ''}
    <div class="row2"><div><label>${L.code}</label><input data-f="code" value="${esc(v.code ?? '')}" placeholder="مثل: V-001" autocomplete="off"></div>
      <div><label>${L.vin}</label><input data-f="vin" dir="ltr" maxlength="17" value="${esc(v.vin ?? '')}" placeholder="17 حرفًا ورقمًا" autocomplete="off" style="text-transform:uppercase"></div></div>
    <label>اللوحة <span class="muted">(الرقم ثم الحروف — اختر «-» للخانة الفارغة)</span></label>
    <div class="plate"><input data-f="plateNumber" inputmode="numeric" maxlength="4" value="${esc(v.plateNumber ?? '')}" placeholder="1234" aria-label="${L.plateNumber}">
      ${letter('l1')}${letter('l2')}${letter('l3')}</div>
    <div class="row2"><div><label>${L.vehicleType}</label>${sel('vehicleType', pairs(F.vehicleTypes), v.vehicleType)}</div>
      <div><label>${L.fuel}</label>${sel('fuel', Object.entries(F.fuels), fuelCur)}</div></div>
    <div class="row2"><div><label>${L.consumption}</label>${sel('consumption', Object.entries(F.consumption), consCur)}</div><div></div></div>
    <label>${L.workDays}</label>
    <div class="days" data-f="workDays">${F.days.map((d, i) => `<label class="chk"><input type="checkbox" value="${i + 1}" ${days.has(String(i + 1)) || v.workDays === 'الكل' ? 'checked' : ''}>${esc(d)}</label>`).join('')}</div>
    <details class="more"><summary>تفاصيل إضافية (اختياري)</summary>
      <div class="row2"><div><label>${L.nameAr}</label><input data-f="nameAr" value="${esc(v.nameAr ?? '')}"></div><div><label>${L.nameEn}</label><input data-f="nameEn" dir="ltr" value="${esc(v.nameEn ?? '')}"></div></div>
      <div class="row2"><div><label>${L.manufacturer}</label><select data-f="manufacturer" data-cur="${esc(v.manufacturer ?? '')}"><option value="">${v.manufacturer ? esc(v.manufacturer) : '—'}</option></select></div>
        <div><label>${L.model}</label><select data-f="model" data-cur="${esc(v.model ?? '')}"><option value="">${v.model ? esc(v.model) : '—'}</option></select></div></div>
      <div class="row2"><div><label>${L.color}</label><input data-f="color" value="${esc(v.color ?? '')}"></div><div><label>${L.internalNo}</label><input data-f="internalNo" value="${esc(v.internalNo ?? '')}"></div></div>
      <div class="row2"><div><label>${L.year}</label><input data-f="year" inputmode="numeric" maxlength="4" value="${esc(v.year ?? '')}"></div><div><label>${L.tank} (لتر)</label><input data-f="tank" inputmode="decimal" value="${esc(v.tank ?? '')}"></div></div>
      <div class="row2"><div><label>${L.rate}</label><input data-f="rate" inputmode="decimal" value="${esc(v.rate ?? '')}"></div><div><label>${L.odometer} (كم)</label><input data-f="odometer" inputmode="numeric" value="${esc(v.odometer ?? '')}"></div></div>
      <div class="row2"><div><label>${L.qr}</label>${sel('qr', [['لا', 'لا'], ['نعم', 'نعم']], v.qr ?? 'لا', '—')}</div><div></div></div>
    </details>`;
}
function wireVehicleFields(box) {
  const man = box.querySelector('[data-f=manufacturer]'), mod = box.querySelector('[data-f=model]');
  const fillModels = (M) => {
    const id = (man.value.match(/^(\d+)/) || [])[1]; const cur = mod.dataset.cur;
    mod.innerHTML = `<option value="">—</option>` + (M.models[id] || []).map(m => { const v = `${m.id} - ${m.name}`; return `<option value="${esc(v)}" ${v === cur ? 'selected' : ''}>${esc(m.name)}</option>`; }).join('');
  };
  box.querySelector('details.more')?.addEventListener('toggle', async e => {
    if (!e.target.open || man.dataset.loaded) return;
    man.dataset.loaded = '1';
    const M = await makers(); const cur = man.dataset.cur;
    man.innerHTML = `<option value="">—</option>` + M.manufacturers.map(m => { const v = `${m.id} - ${m.name}`; return `<option value="${esc(v)}" ${v === cur || m.name === cur ? 'selected' : ''}>${esc(m.name)}</option>`; }).join('');
    fillModels(M); man.addEventListener('change', () => { mod.dataset.cur = ''; fillModels(M); });
  });
}
function collectVehicle(box) {
  const o = {};
  box.querySelectorAll('[data-f]').forEach(x => {
    if (x.dataset.f === 'workDays') o.workDays = [...x.querySelectorAll('input:checked')].map(i => i.value).join(',');
    else if (x.dataset.f === 'manufacturer' || x.dataset.f === 'model') o[x.dataset.f] = x.value || x.dataset.cur || '';
    else o[x.dataset.f] = x.value.trim();
  });
  return o;
}

function importStart(c) {
  const st = c.start || c; const F = st.form; const branches = st.branches || [];
  const max = st.maxRows || 200, maxManual = st.maxManual || 20;
  const branchPick = branches.length > 1 ? `<label>الفرع اللي تنضاف له المركبات</label><select name="branchId" required><option value="">اختر الفرع</option>${branches.map(x => `<option value="${esc(x.id)}" ${x.id === st.defaultBranch ? 'selected' : ''}>${esc(x.name)}</option>`).join('')}</select>` : '';
  const d = bot(`${state(c.request)}<h3>إضافة مركبات</h3>
    <div class="seg" role="tablist"><button type="button" class="on" data-m="x" role="tab" aria-selected="true">من ملف Excel</button><button type="button" data-m="p" role="tab" aria-selected="false">من صورة الاستمارة</button><button type="button" data-m="m" role="tab" aria-selected="false">يدويًا</button></div>
    <form class="up">
      <ol class="steps"><li><a class="btn small" href="/api/imports/template.xlsx" download>حمّل نموذج سيارة آب</a></li>
        <li>عبّي المركبات في ورقة «Vehicles» — حتى <b>${max}</b> مركبة، ولا تغيّر أسماء الأعمدة.</li><li>ارفعه هنا، وأعرض لك الصحيحة والمكررة واللي تحتاج تصحيح قبل أي حفظ.</li></ol>
      ${branchPick}
      <input type="file" name="file" accept=".xlsx" required aria-label="ملف المركبات">
      <div class="actions"><button class="primary">ارفع وراجع</button></div></form>
    <form class="pho" hidden><p class="sub">صوّر رخصة السير (الاستمارة) أو ارفع صورتها — صورة لكل مركبة. أقرأ منها رقم الهيكل واللوحة والماركة والطراز والسنة واللون، وتراجعها وتكمّل الباقي قبل الحفظ. لا تُحفظ الصورة.</p>
      <input type="file" name="image" accept="image/jpeg,image/png,image/webp" multiple required aria-label="صور الاستمارات">
      <div class="actions"><button class="primary">اقرأ الصور</button></div><div class="phst" aria-live="polite"></div></form>
    <form class="man" hidden><p class="sub">لمركبة أو أكثر بدون ملف (حتى ${maxManual}). نفس حقول نموذج سيارة آب، وتراجعها قبل الحفظ.</p>
      <div class="mrows"></div>
      <div class="actions"><button type="button" class="small add">+ مركبة أخرى</button><button class="primary">راجع قبل الحفظ</button></div></form>`);
  const up = d.querySelector('.up'), man = d.querySelector('.man'), pho = d.querySelector('.pho'), rows = d.querySelector('.mrows');
  const showTab = m => {
    d.querySelectorAll('.seg button').forEach(x => { x.classList.toggle('on', x.dataset.m === m); x.setAttribute('aria-selected', x.dataset.m === m); });
    up.hidden = m !== 'x'; man.hidden = m !== 'm'; pho.hidden = m !== 'p';
  };
  d.querySelectorAll('.seg button').forEach(b => b.addEventListener('click', () => {
    showTab(b.dataset.m);
    if (!man.hidden && !rows.children.length) addRow();
  }));
  pho.addEventListener('submit', async e => {
    e.preventDefault();
    const files = [...pho.image.files].slice(0, maxManual); const stat = pho.querySelector('.phst'); let ok = 0; const fails = [];
    await busy(e.submitter, async () => {
      for (const [i, file] of files.entries()) {
        stat.textContent = `أقرأ الصورة ${i + 1} من ${files.length}…`;
        const fd = new FormData(); fd.append('image', file); fd.append('requestId', c.request.id);
        try {
          const r = await api('POST', '/api/imports/photo', fd);
          // أول صف فارغ يُستبدل، وإلا يُضاف صف جديد
          const empty = [...rows.children].find(x => !x.querySelector('[data-f=code]').value && !x.querySelector('[data-f=vin]').value);
          empty?.remove();
          addRow({ ...r.fields, branch: branches.length > 1 ? (st.defaultBranch || '') : undefined }, r.notes, file.name); ok++;
        } catch (err) { fails.push(`${file.name}: ${err.message}`); }
      }
    });
    stat.innerHTML = fails.map(f => `<p class="note">${esc(f)}</p>`).join('');
    if (ok) { showTab('m'); toast(`قرأت ${ok} ${ok === 1 ? 'استمارة' : 'استمارات'} — راجع الحقول وكمّل الناقص ثم «راجع قبل الحفظ».`); }
  });
  function renumber() { [...rows.children].forEach((r, i) => { r.querySelector('.n').textContent = `مركبة ${i + 1}`; r.querySelector('.rm').hidden = rows.children.length === 1; }); d.querySelector('.add').disabled = rows.children.length >= maxManual; }
  function addRow(pre, notes, photoName) {
    if (rows.children.length >= maxManual) return;
    const r = document.createElement('fieldset'); r.className = 'mrow' + (pre ? ' from-photo' : '');
    const vals = pre || { branch: branches.length > 1 ? (st.defaultBranch || '') : undefined };
    r.innerHTML = `<legend><span class="n"></span><button type="button" class="rm" aria-label="حذف المركبة">✕</button></legend>
      ${pre ? `<p class="photo-note">قرأت من صورة ${esc(photoName || 'الاستمارة')}: ${Object.keys(pre).filter(k => k !== 'branch' && F.labels[k]).map(k => esc(F.labels[k])).join('، ') || '—'}. <b>كمّل الباقي وراجع القيم.</b></p>${(notes || []).map(n => `<p class="note">${esc(n)}</p>`).join('')}` : ''}
      ${vehicleFields(F, branches, vals)}`;
    if (pre) Object.keys(pre).forEach(k => r.querySelector(`[data-f=${k}]`)?.classList.add('read'));
    if (pre && (pre.manufacturer || pre.model || pre.year || pre.color)) r.querySelector('details.more').open = true;
    r.querySelector('.rm').addEventListener('click', () => { r.remove(); renumber(); });
    wireVehicleFields(r);
    rows.appendChild(r); renumber(); r.querySelector('[data-f=code]').focus();
    if (pre && r.querySelector('details.more').open) r.querySelector('details.more').dispatchEvent(new Event('toggle'));
  }
  d.querySelector('.add').addEventListener('click', addRow);
  function done(msg) { d.querySelector('.seg').remove(); up.remove(); pho.remove(); man.outerHTML = `<p class="muted">${esc(msg)}</p>`; }
  man.addEventListener('submit', async e => {
    e.preventDefault();
    const vehicles = [...rows.children].map(collectVehicle);
    await busy(e.submitter, async () => { const res = await api('POST', '/api/imports/manual', { requestId: c.request.id, vehicles }); done(`أرسلت ${vehicles.length} مركبة للمعاينة أدناه.`); render(res); });
  });
  up.addEventListener('submit', async e => {
    e.preventDefault();
    const fd = new FormData(e.target); fd.append('requestId', c.request.id);
    await busy(e.target.querySelector('button.primary'), async () => { const res = await api('POST', '/api/imports', fd); done('رُفع الملف — المعاينة أدناه.'); render(res); });
  });
}
const ROWST = { valid: 'صحيحة', duplicate: 'مكررة', exists: 'موجودة مسبقًا', invalid: 'تحتاج تصحيح', queued: 'في الطابور', sending: 'جاري الحفظ', saved: 'محفوظة', failed: 'متعثرة' };
function importCard(c, el) {
  const b = c.batch; const draft = b.status === 'draft'; const running = b.status === 'running';
  const cnt = k => c.counts[k] || 0;
  const html = `${state(c.request)}<h3>${b.manual ? 'مركبات مضافة يدويًا' : `مركبات من «${esc(b.fileName)}»`}</h3>
    <div class="row" style="gap:6px">${['valid', 'duplicate', 'exists', 'invalid', 'queued', 'sending', 'saved', 'failed'].filter(k => cnt(k)).map(k => `<span class="pill ${k === 'valid' || k === 'saved' ? 'ok' : k === 'invalid' || k === 'failed' ? 'err' : k === 'queued' || k === 'sending' ? 'brand' : 'warn'}" data-c="${k}">${ROWST[k]}: ${cnt(k)}</span>`).join('')}</div>
    ${draft && !b.manual && c.branches.length > 1 ? `<form class="br row" style="gap:8px;align-items:end;margin-top:8px"><div style="flex:1"><label>الفرع اللي تنضاف له المركبات</label><select name="branchId"><option value="">اختر الفرع</option>${c.branches.map(x => `<option value="${esc(x.id)}" ${x.id === b.branchId ? 'selected' : ''}>${esc(x.name)}</option>`).join('')}</select></div><button class="small">طبّق</button></form>` : ''}
    ${c.driverRows ? `<p class="note">${c.driverRows} ${c.driverRows === 1 ? 'صف فيه' : 'صفوف فيها'} بيانات سائق: مفتاح يضيف المركبات فقط في هذه المرحلة، وأضف السائقين من البوابة. لم تُحفظ بيانات السائقين ولا كلمات مرورهم.</p>` : ''}
    ${(draft && cnt('valid')) || running ? `<div class="sub">${draft ? 'سيُحفظ' : 'يُحفظ الآن'}: ${c.summary.byBranch.map(x => `${esc(x.branch)} ${x.count}`).join('، ')} · ${c.summary.byType.map(x => `${esc(x.type)} ${x.count}`).join('، ')} · ${c.summary.byFuel.map(x => `${esc(x.fuel)} ${x.count}`).join('، ')}</div>` : ''}
    <div class="tablewrap"><table class="mini rows"><thead><tr><th>#</th><th>اللوحة</th><th>الرمز</th><th>النوع</th><th>الوقود</th><th>الفرع</th><th>الحالة</th></tr></thead><tbody>
    ${c.rows.map(r => `<tr data-row="${r.id}"><td>${r.rowNo}</td><td>${esc(r.plate || '—')}</td><td>${esc(r.code || '—')}</td><td>${esc(r.vehicleType || '—')}</td><td>${esc(r.fuelName || '—')}</td><td>${esc(r.branch || '—')}</td>
        <td class="st-${r.status}">${ROWST[r.status]}${r.syarahVehicleId ? ` <b>${esc(r.syarahVehicleId)}</b>` : ''}${r.operationRef ? `<br><span class="muted">${esc(r.operationRef)}</span>` : ''}${r.issues || r.error ? `<br><span class="muted">${esc(r.issues || r.error)}</span>` : ''}${r.input ? `<br><button class="small fx">صحّح</button>` : ''}</td></tr>`).join('')}</tbody></table></div>
    <div class="actions">
      ${draft ? `<button class="primary go" ${cnt('valid') ? '' : 'disabled'}>اعتمد وأضف ${cnt('valid')} مركبة</button><button class="no">إلغاء</button>` : ''}
      ${!draft && !running && c.rows.some(r => r.status === 'failed' && r.retryable) ? `<button class="primary rt">أعد محاولة المتعثرة</button>` : ''}
    </div>`;
  const d = el || bot('');
  d.innerHTML = html;
  const reload = async () => importCard(await api('GET', `/api/imports/${b.id}`), d);
  d.querySelector('.br')?.addEventListener('submit', e => { e.preventDefault(); busy(e.submitter, async () => importCard(await api('PUT', `/api/imports/${b.id}/branch`, { branchId: e.target.branchId.value || null }), d)); });
  $$('.fx', d).forEach(btn => btn.addEventListener('click', () => {
    const tr = btn.closest('tr'); const r = c.rows.find(x => String(x.id) === tr.dataset.row);
    if (tr.nextElementSibling?.classList.contains('fixrow')) { tr.nextElementSibling.remove(); return; }
    const fx = document.createElement('tr'); fx.className = 'fixrow';
    fx.innerHTML = `<td colspan="7"><form class="fixf">${vehicleFields(c.form, c.branches, r.input)}<div class="actions"><button class="primary small">احفظ التصحيح</button></div></form></td>`;
    tr.after(fx); wireVehicleFields(fx);
    fx.querySelector('form').addEventListener('submit', e => { e.preventDefault(); busy(e.submitter, async () => importCard(await api('PATCH', `/api/imports/${b.id}/rows/${r.id}`, collectVehicle(fx)), d)); });
  }));
  d.querySelector('.go')?.addEventListener('click', e => busy(e.target, async () => { importCard(await api('POST', `/api/imports/${b.id}/confirm`), d); }));
  d.querySelector('.no')?.addEventListener('click', e => busy(e.target, async () => { await api('POST', `/api/requests/${c.request.id}/cancel`); d.querySelector('.actions').innerHTML = '<span class="muted">أُلغيت الدفعة — لم يُحفظ شيء.</span>'; }));
  d.querySelector('.rt')?.addEventListener('click', e => busy(e.target, async () => importCard(await api('POST', `/api/imports/${b.id}/retry`), d)));
  if (running) setTimeout(() => reload().catch(() => setTimeout(reload, 3000)), 1200);
  return d;
}

// ---------------- الأرصدة والتوزيع (مرحلة التوسع) ----------------
function wallets(c) {
  return bot(`${state(c.request)}<h3>أرصدة المحافظ</h3><div class="kv">${c.wallets.map(w => `<div><span>${esc(w.name)}</span><b>${sar(w.balance)}</b></div>`).join('')}</div>${c.canTransfer ? `<div class="actions"><button class="small" data-say="وزع رصيد">وزّع رصيد</button></div>` : ''}`);
}
function transferForm(c) {
  const w = c.wallets.wallets;
  const sel = n => `<select name="${n}">${w.map(x => `<option value="${x.id}">${esc(x.name)} — ${sar(x.balance)}</option>`).join('')}</select>`;
  const d = bot(`${state(c.request)}<h3>توزيع رصيد</h3><form class="tf"><div class="row2"><div><label>من</label>${sel('from')}</div><div><label>إلى</label>${sel('to')}</div></div><label>المبلغ (ريال)</label><input type="number" name="amount" min="1" step="0.01" required><div class="actions"><button class="primary">معاينة</button></div></form>`);
  d.querySelector('.tf').to.selectedIndex = Math.min(1, w.length - 1);
  d.querySelector('.tf').addEventListener('submit', e => { e.preventDefault(); const f = e.target; busy(f.querySelector('button'), async () => render(await api('POST', '/api/transfers/preview', { requestId: c.request.id, from: f.from.value, to: f.to.value, amount: +f.amount.value }))); });
}
function transferPreview(c) {
  const d = bot(`${state(c.request)}<h3>معاينة التوزيع</h3><div class="kv">
    <div><span>المصدر</span><b>${esc(c.from.name)}</b><span>${sar(c.from.before)} ← ${sar(c.from.after)}</span></div>
    <div><span>الوجهة</span><b>${esc(c.to.name)}</b><span>${sar(c.to.before)} ← ${sar(c.to.after)}</span></div>
    <div class="wide"><span>المبلغ</span><b>${sar(c.amount)} ريال</b></div></div>
    <p class="sub">يُعاد التحقق من الرصيد والصلاحية لحظة التنفيذ عبر المسار المالي في سيارة آب.</p>
    <div class="actions"><button class="primary ok">أؤكد التوزيع</button><button class="no">إلغاء</button></div>`);
  d.querySelector('.ok').addEventListener('click', e => busy(e.target, async () => { d.querySelector('.actions').remove(); render(await api('POST', `/api/requests/${c.request.id}/confirm`)); }));
  d.querySelector('.no').addEventListener('click', e => busy(e.target, async () => { await api('POST', `/api/requests/${c.request.id}/cancel`); d.querySelector('.actions').innerHTML = '<span class="muted">أُلغي.</span>'; }));
}

start();

// ---------------- قائمة الخدمات (مثل القائمة الجانبية في بوابة الشركات) ----------------
const GICON = {
  car: ICON.vehicles, report: ICON.report,
  driver: '<svg viewBox="0 0 24 24"><circle cx="12" cy="7" r="4"/><path d="M4 21c1-4 4-6 8-6s7 2 8 6"/></svg>',
  pump: '<svg viewBox="0 0 24 24"><path d="M4 21V5a2 2 0 0 1 2-2h6a2 2 0 0 1 2 2v16M3 21h12M6 9h6M14 9l3 3v6a1.5 1.5 0 0 0 3 0V8l-3-3"/></svg>',
  route: '<svg viewBox="0 0 24 24"><circle cx="6" cy="18" r="2"/><circle cx="18" cy="6" r="2"/><path d="M8 18h7a3 3 0 0 0 0-6H9a3 3 0 0 1 0-6h7"/></svg>',
  invoice: '<svg viewBox="0 0 24 24"><path d="M6 3h12v18l-3-2-3 2-3-2-3 2z"/><path d="M9 8h6M9 12h6"/></svg>',
  user: '<svg viewBox="0 0 24 24"><circle cx="12" cy="8" r="4"/><path d="M4 21a8 8 0 0 1 16 0"/></svg>',
  pin: '<svg viewBox="0 0 24 24"><path d="M12 21s-7-6.5-7-12a7 7 0 0 1 14 0c0 5.5-7 12-7 12z"/><circle cx="12" cy="9" r="2.5"/></svg>',
  blog: '<svg viewBox="0 0 24 24"><path d="M5 4h14v16H5z"/><path d="M8 8h8M8 12h8M8 16h5"/></svg>',
  help: '<svg viewBox="0 0 24 24"><path d="M4 14v-2a8 8 0 0 1 16 0v2"/><path d="M4 14h3v5H4zM17 14h3v5h-3z"/></svg>',
  card: '<svg viewBox="0 0 24 24"><rect x="3" y="6" width="18" height="12" rx="2"/><path d="M7 12h10"/></svg>',
  offer: '<svg viewBox="0 0 24 24"><path d="M12 3l2.5 2.5H18v3.5L20.5 12 18 14.5V18h-3.5L12 20.5 9.5 18H6v-3.5L3.5 12 6 9.5V6h3.5z"/><path d="M9.5 14.5l5-5"/></svg>'
};
function menuHtml(m) {
  if (!m) return '';
  const item = x => x.ok
    ? `<button type="button" class="mi" ${x.act ? `data-go-act="${esc(x.act)}"` : `data-go="${esc(x.key)}"`}>${esc(x.name)}</button>`
    : `<button type="button" class="mi off" disabled title="صلاحيتك في سيارة آب لا تشمل هذه الخدمة">${esc(x.name)}</button>`;
  return `<nav class="svcmenu" aria-label="خدمات البوابة">${m.groups.map(g => g.items.length === 1 && g.items[0].name === g.name
    ? `<div class="mg one">${GICON[g.icon] || ''}${item(g.items[0])}</div>`
    : `<details class="mg"><summary>${GICON[g.icon] || ''}<span>${esc(g.name)}</span></summary><div class="mis">${g.items.map(item).join('')}</div></details>`).join('')}</nav>`;
}
function wireMenu(root) {
  $$('[data-go]', root).forEach(b => b.addEventListener('click', () => go({ action: 'portal:' + b.dataset.go }, b.textContent.trim())));
  $$('[data-go-act]', root).forEach(b => b.addEventListener('click', () => go({ action: b.dataset.goAct }, b.textContent.trim())));
}
// اختيار خدمة من القائمة أو الأزرار السريعة: صفحة جديدة مباشرة (تُزال بطاقات الخدمة السابقة)
function go(body, label) { clearLog(); area = null; ask(body, label); }
function clearLog() { log.replaceChildren(); }
function showMenu() {
  clearLog(); area = 'menu';
  bot(`<h3>الخدمات</h3><p class="sub">نفس خدمات بوابة الشركات — اختر الخدمة ومفتاح يسويها لك.</p>
    <div class="quick">
      <button data-go-act="statement">${ICON.statement}كشف الحساب</button>
      <button data-go-act="report">${ICON.report}تقارير الاستهلاك</button>
      <button data-go-act="vehicles">${ICON.vehicles}أضف مركبات</button>
    </div>${menuHtml(me?.menu)}`);
}

// ---------------- خدمة من البوابة: جدول + ملخص + Excel ----------------
const pct = v => (Number(v ?? 0) * 100).toLocaleString('en-US', { maximumFractionDigits: 1 }) + '%';
function fmtCell(v, f) {
  if (v === null || v === undefined || v === '') return '<span class="muted">—</span>';
  switch (f) {
    case 'money': return sar(v);
    case 'num': return num(v);
    case 'int': return num(v, 0);
    case 'pct': return pct(v);
    case 'date': return esc(String(v).slice(0, 10));
    case 'datetime': return esc(when(v));
    case 'badge': return `<span class="pill ${/محظور|موقوف|مفتوحة/.test(v) ? 'warn' : /نشط|فعّال|مسموحة|صادرة|مُبلّغة|مغلقة/.test(v) ? 'ok' : 'brand'}">${esc(v)}</span>`;
    default: return esc(v);
  }
}
function portalTable(c) {
  const s = c.service, f = c.filters;
  const rowActs = c.actions.filter(a => a.kind === 'row'), formActs = c.actions.filter(a => a.kind === 'form');
  const filters = s.period || s.branch || s.search ? `<form class="pf">
      ${s.period ? `<div class="row2"><div><label>من</label><input type="date" name="from" value="${esc(f.from)}"></div><div><label>إلى</label><input type="date" name="to" value="${esc(f.to)}"></div></div>` : ''}
      ${s.branch && c.branches ? `<label>الفرع</label><select name="branch">${c.branches.map(b => `<option value="${esc(b.id)}" ${b.id === f.branch ? 'selected' : ''}>${esc(b.name)}</option>`).join('')}</select>` : ''}
      ${s.search ? `<label>بحث</label><input name="q" value="${esc(f.q || '')}" placeholder="${s.key === 'drivers' ? 'اسم السائق أو لوحة المركبة' : s.key === 'stations_ban' || s.key === 'locations' ? 'اسم المحطة أو المدينة' : 'رقم اللوحة أو الرمز'}" autocomplete="off">` : ''}
      <div class="actions"><button class="primary small">اعرض</button></div></form>` : '';
  const sums = c.sums.length && c.total > 1 ? `<div class="kv">${c.sums.map(x => `<div><span>${esc(x.label)}</span><b>${fmtCell(x.value, x.fmt === 'int' ? 'int' : x.fmt)}</b></div>`).join('')}<div><span>العدد</span><b>${num(c.total, 0)}</b></div></div>` : '';
  const head = `<tr>${c.columns.map(k => `<th>${esc(k.label)}</th>`).join('')}${rowActs.length ? '<th></th>' : ''}</tr>`;
  const body = c.rows.map(r => `<tr class="${r.hot ? 'hot' : ''}" data-id="${esc(r.id || '')}">${r.cells.map((v, i) => `<td>${fmtCell(v, c.columns[i].fmt)}</td>`).join('')}${rowActs.length ? `<td>${rowActs.filter(a => a.rowWhen === 'banned=' + r.banned).map(a => `<button class="small ra" data-a="${esc(a.key)}">${esc(a.label)}</button>`).join('')}</td>` : ''}</tr>`).join('');
  const d = bot(`${state(c.request)}<div class="crumb">${esc(s.group)}${s.group !== s.name ? ' ‹ ' + esc(s.name) : ''}</div><h3>${esc(s.name)}</h3>
    ${s.intro ? `<p class="sub">${esc(s.intro)}</p>` : ''}
    ${filters ? `<details ${f.q ? 'open' : ''}><summary>${s.period ? `الفترة ${esc(f.from)} → ${esc(f.to)}` : 'بحث وتصفية'}${s.branch ? ' · ' + esc(c.branches?.find(b => b.id === f.branch)?.name || '') : ''}${f.q ? ' · «' + esc(f.q) + '»' : ''}</summary>${filters}</details>` : ''}
    ${formActs.map(a => `<div class="actions"><button class="primary small fa" data-a="${esc(a.key)}">${esc(a.label)}</button></div><div class="fbox" data-for="${esc(a.key)}"></div>`).join('')}
    ${sums}
    ${c.hotCount && s.hotNote ? `<p class="note hotnote">${esc(s.hotNote)}</p>` : ''}
    ${c.total ? `<div class="tablewrap"><table class="mini ptab"><thead>${head}</thead><tbody>${body}</tbody></table></div>${c.total > c.rows.length ? `<p class="muted mini">يعرض ${num(c.rows.length, 0)} من ${num(c.total, 0)} — الكل في ملف Excel.</p>` : ''}` : `<p class="muted">${esc(s.empty || 'لا توجد بيانات.')}</p>`}
    <div class="actions">${c.total ? `<button class="dl">تنزيل Excel</button>` : ''}<button class="small back">كل الخدمات</button></div>`);
  d.querySelector('.back').addEventListener('click', showMenu);
  d.querySelector('.pf')?.addEventListener('submit', e => {
    e.preventDefault(); const fd = new FormData(e.target);
    busy(e.target.querySelector('button'), async () => render(await api('POST', '/api/portal/' + s.key, { from: fd.get('from') || null, to: fd.get('to') || null, branch: fd.get('branch') || null, q: fd.get('q') || null })));
  });
  d.querySelector('.dl')?.addEventListener('click', e => busy(e.target, async () => {
    const q = new URLSearchParams(); if (f.from) q.set('from', f.from); if (f.to) q.set('to', f.to); if (s.branch && f.branch && f.branch !== 'all') q.set('branch', f.branch); if (f.q) q.set('q', f.q);
    const res = await api('GET', `/api/portal/${s.key}.xlsx?` + q, undefined, { blob: true });
    const a = document.createElement('a'); a.href = URL.createObjectURL(await res.blob()); a.download = `${s.name}${f.from ? '-' + f.from + '-' + f.to : ''}.xlsx`; a.click();
    toast('تم التنزيل');
  }));
  // إجراء على صف (حظر / إلغاء حظر محطة)
  $$('.ra', d).forEach(b => b.addEventListener('click', () => {
    const tr = b.closest('tr'); const id = tr.dataset.id; const a = b.dataset.a;
    tr.parentElement.querySelector('tr.fixrow')?.remove();
    const fx = document.createElement('tr'); fx.className = 'fixrow';
    fx.innerHTML = `<td colspan="${c.columns.length + 1}"><form class="rf">${a === 'ban' ? `<label>سبب الحظر (اختياري)</label><input name="reason" maxlength="120" placeholder="مثل: أسعار أعلى من المتفق عليه">` : ''}<div class="actions"><button class="primary small">راجع قبل التنفيذ</button><button type="button" class="small x">إلغاء</button></div></form></td>`;
    tr.after(fx);
    fx.querySelector('.x').addEventListener('click', () => fx.remove());
    fx.querySelector('form').addEventListener('submit', e => { e.preventDefault(); busy(e.submitter, async () => { render(await api('POST', '/api/portal-actions/preview', { service: s.key, action: a, input: { stationId: id, reason: e.target.reason?.value || null } })); fx.remove(); }); });
  }));
  // إجراء بنموذج (إضافة سائق، تذكرة دعم)
  $$('.fa', d).forEach(b => b.addEventListener('click', () => {
    const box = d.querySelector(`.fbox[data-for="${b.dataset.a}"]`); if (box.innerHTML) { box.innerHTML = ''; return; }
    box.innerHTML = b.dataset.a === 'add_driver' ? `<form class="af"><div class="row2"><div><label>اسم السائق</label><input name="name" required maxlength="60"></div><div><label>الجوال</label><input name="phone" required inputmode="tel" placeholder="05xxxxxxxx" dir="ltr"></div></div>
        <div class="row2"><div><label>الفرع</label><select name="branchId" required>${(c.form?.branches || []).map(x => `<option value="${esc(x.id)}">${esc(x.name)}</option>`).join('')}</select></div><div><label>لوحة المركبة (اختياري)</label><input name="plate" placeholder="مثل: ح ك ص 1755"></div></div>
        <p class="note">بيانات دخول السائق يرسلها نظام سيارة آب له برسالة نصية — لا تمر على مفتاح.</p><div class="actions"><button class="primary small">راجع قبل الإضافة</button></div></form>`
      : `<form class="af"><label>الموضوع</label><input name="subject" required maxlength="120" placeholder="مثل: تعبئة مرفوضة في محطة"><label>التفاصيل</label><textarea name="body" required rows="3" maxlength="2000"></textarea><div class="actions"><button class="primary small">راجع قبل الإرسال</button></div></form>`;
    box.querySelector('form').addEventListener('submit', e => {
      e.preventDefault(); const input = Object.fromEntries(new FormData(e.target));
      busy(e.submitter, async () => { render(await api('POST', '/api/portal-actions/preview', { service: s.key, action: b.dataset.a, input })); box.innerHTML = ''; });
    });
    box.querySelector('input,textarea').focus();
  }));
}
function portalPreview(c) {
  const d = bot(`${state(c.request)}<h3>${esc(c.title)}</h3>
    <div class="kv">${c.lines.map(([k, v]) => `<div class="wide"><span>${esc(k)}</span><b>${esc(v)}</b></div>`).join('')}</div>
    ${c.note ? `<p class="note">${esc(c.note)}</p>` : ''}
    <div class="actions"><button class="primary ok">اعتمد ونفّذ في سيارة آب</button><button class="no">إلغاء</button></div>`);
  d.querySelector('.ok').addEventListener('click', e => busy(e.target, async () => { d.querySelector('.actions').remove(); render(await api('POST', `/api/requests/${c.request.id}/confirm`)); }));
  d.querySelector('.no').addEventListener('click', e => busy(e.target, async () => { await api('POST', `/api/requests/${c.request.id}/cancel`); d.querySelector('.actions').innerHTML = '<span class="muted">أُلغي — لم يُنفّذ شيء.</span>'; d.querySelector('.state').className = 'state cancelled'; d.querySelector('.state').innerHTML = '<span class="dot"></span>ملغاة'; }));
}
function portalDone(c) {
  const ok = c.request.status === 'completed';
  const d = bot(`${state(c.request)}<h3>${esc(c.title)}</h3><p>${esc(c.message || '')}</p>${ok && c.refNo ? `<p class="sub">الرقم في سيارة آب: <b>${esc(c.refNo)}</b></p>` : ''}
    <div class="actions">${c.retry ? '<button class="primary rt">أعد المحاولة</button>' : ''}<button class="small again">اعرض ${esc(c.service === 'drivers' ? 'السائقين' : c.service === 'support' ? 'تذكراتي' : 'المحطات')}</button></div>`);
  d.querySelector('.rt')?.addEventListener('click', e => busy(e.target, async () => { d.querySelector('.actions').remove(); render(await api('POST', `/api/requests/${c.request.id}/confirm`)); }));
  d.querySelector('.again').addEventListener('click', e => busy(e.target, async () => render(await api('POST', '/api/portal/' + c.service, {}))));
}
