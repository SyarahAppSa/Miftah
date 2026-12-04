// «مفتاح | اسم الشركة» داخل بوابة الشركات: محادثة + بطاقات خدمة بثلاث حالات واضحة: معاينة ← قيد التنفيذ ← محفوظة
import { $, $$, esc, num, sar, when, day, api, setToken, toast, busy, opts } from '/common.js';
const BOT_MODE = new URLSearchParams(location.search).get('mode') === 'bot';

const log = $('#log');
let me = null;
const FUEL = { gasoline91: 'بنزين 91', gasoline95: 'بنزين 95', diesel: 'ديزل' };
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
  bot(`<p>هلا ${esc(first)} 👋 أنا <b>${esc(me.assistantName)}</b>. اختر خدمة أو اكتب طلبك بالطريقة اللي تناسبك.</p>
    <div class="quick">
      <button data-act="statement">${ICON.statement}استخرج كشف حساب</button>
      <button data-act="report">${ICON.report}جدول تقرير</button>
      <button data-act="vehicles">${ICON.vehicles}أضف مركبات</button>
    </div>`);
}
// وضع البوت (صفحة مستقلة بملء الشاشة): زر الإغلاق يصبح «خروج»
if (BOT_MODE) { const c = $('#close'); c.textContent = 'خروج'; c.setAttribute('aria-label', 'تسجيل الخروج'); c.classList.add('txt'); }
$('#close').addEventListener('click', () => parent.postMessage(BOT_MODE ? 'miftah:logout' : 'miftah:close', '*'));

// ---------------- الرسائل ----------------
function bot(html, cls = '') {
  const d = document.createElement('div'); d.className = 'msg bot ' + cls; d.innerHTML = html; log.appendChild(d);
  wire(d); d.scrollIntoView({ block: 'start', behavior: 'smooth' }); return d;
}
function mine(text) { const d = document.createElement('div'); d.className = 'msg me'; d.textContent = text; log.appendChild(d); d.scrollIntoView({ block: 'end' }); }
function typing() { const d = document.createElement('div'); d.className = 'typing'; d.textContent = 'مفتاح يجهّز طلبك…'; log.appendChild(d); return d; }

async function ask(body, label) {
  if (label) mine(label);
  const t = typing();
  try { render(await api('POST', '/api/chat', body)); }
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
  const t = c.totals;
  const d = bot(`${state(c.request)}
    <h3>تقرير الاستهلاك — ${esc(c.scope.label)}</h3><div class="sub">${esc(c.period.label)}</div>
    <div class="kv" data-testid="report">
      <div><span>إجمالي الصرف (ريال)</span><b>${sar(t.totalAmount)}</b></div>
      <div><span>اللترات</span><b>${num(t.totalLiters)}</b></div>
      <div><span>عدد التعبئات</span><b>${num(t.fillCount, 0)}</b></div>
      <div><span>أعلى فرع</span><b>${esc(t.topBranch?.name || '—')}</b><span>${t.topBranch ? sar(t.topBranch.amount) + ' ريال' : ''}</span></div>
      <div class="wide"><span>أعلى مركبة استهلاكًا</span><b>${esc(t.topVehicle?.plate || '—')}</b><span>${t.topVehicle ? num(t.topVehicle.liters) + ' لتر · ' + t.topVehicle.count + ' تعبئة' : ''}</span></div>
    </div>
    ${c.byBranch?.length > 1 ? `<details><summary>حسب الفرع</summary><table class="mini">${c.byBranch.map(b => `<tr><td>${esc(b.name)}</td><td>${sar(b.amount)} ريال</td><td>${num(b.liters)} لتر</td></tr>`).join('')}</table></details>` : ''}
    <div class="actions">${c.canSchedule ? `<button class="small" data-act="report">جدوله دوريًا</button><button class="small snd">أرسله الآن</button>` : ''}</div>`);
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
  const dflt = editing ? { frequency: editing.schedule.frequency, time: editing.schedule.time, dayOfWeek: editing.schedule.dayOfWeek, dayOfMonth: editing.schedule.dayOfMonth, channel: editing.schedule.channel, branch: editing.schedule.branch } : f.defaults;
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
      <div class="actions"><button class="primary">${editing ? 'احفظ التعديل' : 'معاينة'}</button></div>
    </form>
    ${existing?.schedules?.length ? `<details><summary>جداولك الحالية (${existing.schedules.length})</summary>${existing.schedules.map(schedRow).join('')}</details>` : ''}`);
  const form = d.querySelector('.sf');
  const sync = () => {
    const fr = form.frequency.value; const now = fr === 'now';
    d.querySelector('.when').style.display = now ? 'none' : '';
    d.querySelector('.dow').style.display = fr === 'weekly' ? '' : 'none';
    d.querySelector('.dom').style.display = fr === 'monthly' ? '' : 'none';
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
    if (form.frequency.value === 'now') return busy(btn, async () => render(await api('POST', '/api/reports/now', { branch: form.branch.value })));
    const input = {
      frequency: form.frequency.value, time: form.time.value, dayOfWeek: +form.dayOfWeek.value, dayOfMonth: +form.dayOfMonth.value,
      channel: form.querySelector('[name=channel]:checked')?.value, recipientIds: $$('[name=rc]:checked', form).map(x => +x.value), branch: form.branch.value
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
function importStart(c) {
  const st = c.start || c;
  const max = st.maxRows || 200, maxManual = st.maxManual || 20;
  const d = bot(`${state(c.request)}<h3>إضافة مركبات</h3>
    <div class="seg" role="tablist"><button type="button" class="on" data-m="x" role="tab" aria-selected="true">من ملف Excel</button><button type="button" data-m="m" role="tab" aria-selected="false">يدويًا</button></div>
    <form class="up"><p class="sub">ارفع ملفك كما هو، حتى <b>${max}</b> مركبة في الملف. أطابق الأعمدة وأعرض لك الصفوف الصحيحة والمكررة واللي تحتاج تصحيح قبل أي حفظ.</p>
    <input type="file" name="file" accept=".xlsx,.csv" required aria-label="ملف المركبات">
    <div class="actions"><button class="primary">ارفع وراجع</button><a class="btn small" href="/api/imports/template.xlsx" download>نموذج جاهز</a></div></form>
    <form class="man" hidden><p class="sub">لمركبة أو أكثر بدون ملف (حتى ${maxManual}). تراجعها قبل الحفظ.</p>
    <div class="mrows"></div>
    <div class="actions"><button type="button" class="small add">+ مركبة أخرى</button><button class="primary">راجع قبل الحفظ</button></div></form>`);
  const up = d.querySelector('.up'), man = d.querySelector('.man'), rows = d.querySelector('.mrows');
  d.querySelectorAll('.seg button').forEach(b => b.addEventListener('click', () => {
    d.querySelectorAll('.seg button').forEach(x => { x.classList.toggle('on', x === b); x.setAttribute('aria-selected', x === b); });
    up.hidden = b.dataset.m !== 'x'; man.hidden = b.dataset.m !== 'm';
    if (!man.hidden && !rows.children.length) addRow();
  }));
  const branchOpts = `<option value="">اختر الفرع</option>${(st.branches || []).map(x => `<option value="${esc(x.id)}" ${x.id === st.defaultBranch ? 'selected' : ''}>${esc(x.name)}</option>`).join('')}`;
  function renumber() { [...rows.children].forEach((r, i) => { r.querySelector('.n').textContent = `مركبة ${i + 1}`; r.querySelector('.rm').hidden = rows.children.length === 1; }); d.querySelector('.add').disabled = rows.children.length >= maxManual; }
  function addRow() {
    if (rows.children.length >= maxManual) return;
    const r = document.createElement('fieldset'); r.className = 'mrow';
    r.innerHTML = `<legend><span class="n"></span><button type="button" class="rm" aria-label="حذف المركبة">✕</button></legend>
      <div class="row2"><div><label>رقم اللوحة</label><input data-f="plate" required placeholder="مثل: أ ب ج 1234" autocomplete="off"></div>
      <div><label>الفرع</label><select data-f="branchId" required>${branchOpts}</select></div></div>
      <div class="row2"><div><label>نوع الوقود</label><select data-f="fuelType">${opts(FUEL, 'gasoline91')}</select></div>
      <div><label>حد الوقود (ريال)</label><input data-f="limitAmount" type="number" min="1" max="20000" value="1000" required></div></div>
      <div class="row2"><div><label>دورة الحد</label><select data-f="limitPeriod">${opts(PERIOD, 'monthly')}</select></div>
      <div><label>الطراز <span class="muted">(اختياري)</span></label><input data-f="make" placeholder="مثل: تويوتا هايلكس"></div></div>`;
    r.querySelector('.rm').addEventListener('click', () => { r.remove(); renumber(); });
    rows.appendChild(r); renumber(); r.querySelector('[data-f=plate]').focus();
  }
  d.querySelector('.add').addEventListener('click', addRow);
  man.addEventListener('submit', async e => {
    e.preventDefault();
    const vehicles = [...rows.children].map(r => { const o = {}; r.querySelectorAll('[data-f]').forEach(i => o[i.dataset.f] = i.value.trim() || null); o.limitAmount = o.limitAmount ? Number(o.limitAmount) : null; return o; });
    await busy(e.submitter, async () => { const res = await api('POST', '/api/imports/manual', { requestId: c.request.id, vehicles }); done(`أرسلت ${vehicles.length} مركبة للمعاينة أدناه.`); render(res); });
  });
  up.addEventListener('submit', async e => {
    e.preventDefault();
    const fd = new FormData(e.target); fd.append('requestId', c.request.id);
    await busy(e.target.querySelector('button'), async () => { const res = await api('POST', '/api/imports', fd); done('رُفع الملف — المعاينة أدناه.'); render(res); });
  });
  function done(msg) { d.querySelector('.seg').remove(); up.remove(); man.outerHTML = `<p class="muted">${esc(msg)}</p>`; }
}
const ROWST = { valid: 'صحيحة', duplicate: 'مكررة في الملف', exists: 'موجودة مسبقًا', invalid: 'تحتاج تصحيح', queued: 'في الطابور', sending: 'جاري الحفظ', saved: 'محفوظة', failed: 'متعثرة' };
function importCard(c, el) {
  const b = c.batch; const draft = b.status === 'draft'; const running = b.status === 'running';
  const cnt = k => c.counts[k] || 0;
  const branchSel = (v) => `<select data-f="branchId"><option value="">—</option>${c.branches.map(x => `<option value="${x.id}" ${x.id === v ? 'selected' : ''}>${esc(x.name)}</option>`).join('')}</select>`;
  const html = `${state(c.request)}<h3>${b.fileName === 'إضافة يدوية' ? 'مركبات مضافة يدويًا' : `مركبات من «${esc(b.fileName)}»`}</h3>
    <div class="row" style="gap:6px">${['valid', 'duplicate', 'exists', 'invalid', 'queued', 'sending', 'saved', 'failed'].filter(k => cnt(k)).map(k => `<span class="pill ${k === 'valid' || k === 'saved' ? 'ok' : k === 'invalid' || k === 'failed' ? 'err' : k === 'queued' || k === 'sending' ? 'brand' : 'warn'}" data-c="${k}">${ROWST[k]}: ${cnt(k)}</span>`).join('')}</div>
    ${draft ? `<details><summary>مطابقة الأعمدة والقيم الافتراضية</summary><form class="map">
      ${Object.entries(c.fields).map(([k, v]) => `<div class="row2"><label>${esc(v)}</label><select name="${k}"><option value="-1">— غير موجود —</option>${b.headers.map((h, i) => `<option value="${i}" ${b.mapping[k] === i ? 'selected' : ''}>${esc(h)}</option>`).join('')}</select></div>`).join('')}
      <p class="sub">للصفوف اللي ما فيها قيمة:</p>
      <div class="row2"><div><label>الوقود</label><select name="dFuel">${opts(FUEL, b.defaults.fuelType)}</select></div><div><label>دورة الحد</label><select name="dPeriod">${opts(PERIOD, b.defaults.limitPeriod)}</select></div></div>
      <div class="row2"><div><label>الحد (ريال)</label><input type="number" name="dAmount" min="1" max="20000" value="${b.defaults.limitAmount ?? ''}"></div><div><label>الفرع</label><select name="dBranch"><option value="">—</option>${c.branches.map(x => `<option value="${x.id}" ${x.id === b.defaults.branchId ? 'selected' : ''}>${esc(x.name)}</option>`).join('')}</select></div></div>
      <div class="actions"><button class="small">طبّق</button></div></form></details>` : ''}
    ${(draft && cnt('valid')) || running ? `<div class="sub">${draft ? 'سيُحفظ' : 'يُحفظ الآن'}: ${c.summary.byBranch.map(x => `${esc(x.branch)} ${x.count}`).join('، ')} · ${c.summary.byFuel.map(x => `${esc(x.fuel)} ${x.count}`).join('، ')} · ${c.summary.byLimit.map(x => `${esc(x.limit)} (${x.count})`).join('، ')}</div>` : ''}
    <div class="tablewrap"><table class="mini rows"><thead><tr><th>#</th><th>اللوحة</th><th>الفرع</th><th>الوقود</th><th>الحد</th><th>الحالة</th></tr></thead><tbody>
    ${c.rows.map(r => {
      const editable = (draft && r.status !== 'saved') || (r.status === 'failed' && !r.retryable);
      const fix = editable && (r.status === 'invalid' || r.status === 'failed' || r.status === 'duplicate');
      return `<tr data-row="${r.id}"><td>${r.rowNo}</td>
        <td>${fix ? `<input data-f="plate" value="${esc(r.plate)}" aria-label="اللوحة">` : esc(r.plate)}</td>
        <td>${fix ? branchSel(r.branchId) : esc(r.branch || '—')}</td>
        <td>${fix ? `<select data-f="fuelType"><option value="">—</option>${opts(FUEL, r.fuel)}</select>` : esc(r.fuelName || '—')}</td>
        <td>${fix ? `<input data-f="limitAmount" type="number" value="${r.limit ?? ''}" style="width:80px">` : (r.limit ? num(r.limit) + ' / ' + (PERIOD[r.period] || '') : '—')}</td>
        <td class="st-${r.status}">${ROWST[r.status]}${r.syarahVehicleId ? ` <b>${esc(r.syarahVehicleId)}</b>` : ''}${r.operationRef ? `<br><span class="muted">${esc(r.operationRef)}</span>` : ''}${r.issues || r.error ? `<br><span class="muted">${esc(r.issues || r.error)}</span>` : ''}${fix ? `<br><button class="small fx">احفظ التصحيح</button>` : ''}</td></tr>`;
    }).join('')}</tbody></table></div>
    <div class="actions">
      ${draft ? `<button class="primary go" ${cnt('valid') ? '' : 'disabled'}>اعتمد وأضف ${cnt('valid')} مركبة</button><button class="no">إلغاء</button>` : ''}
      ${!draft && !running && c.rows.some(r => r.status === 'failed' && r.retryable) ? `<button class="primary rt">أعد محاولة المتعثرة</button>` : ''}
    </div>`;
  const d = el || bot('');
  d.innerHTML = html;
  const reload = async () => importCard(await api('GET', `/api/imports/${b.id}`), d);
  d.querySelector('.map')?.addEventListener('submit', e => {
    e.preventDefault(); const f = e.target; const mapping = {};
    Object.keys(c.fields).forEach(k => { const v = +f[k].value; if (v >= 0) mapping[k] = v; });
    busy(f.querySelector('button'), async () => importCard(await api('PUT', `/api/imports/${b.id}/mapping`, { mapping, defaults: { fuelType: f.dFuel.value, limitPeriod: f.dPeriod.value, limitAmount: f.dAmount.value ? +f.dAmount.value : null, branchId: f.dBranch.value || null } }), d));
  });
  $$('.fx', d).forEach(btn => btn.addEventListener('click', () => {
    const tr = btn.closest('tr'); const body = {};
    $$('[data-f]', tr).forEach(x => { if (x.value !== '') body[x.dataset.f] = x.dataset.f === 'limitAmount' ? +x.value : x.value; });
    busy(btn, async () => importCard(await api('PATCH', `/api/imports/${b.id}/rows/${tr.dataset.row}`, body), d));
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
