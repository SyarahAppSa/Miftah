// بوابة أدمن «مفتاح للشركات»: قرار التوسع، الشركات، الطلبات، التكاملات، الطوارئ، الذكاء، الرسائل، التدقيق.
// الدعم يرى بيانات مختصرة (أسماء مختصرة، عناوين مقنّعة، دون نصوص الطلبات)، والإجراءات الحساسة لمدير التجربة بسبب إلزامي.
import { $, $$, esc, num, sar, when, api, toast, busy } from '/common.js';

const app = $('#app'), dlg = $('#dlg');
let me = null, cfg = { testEnvironment: false }, timer = null;
const isAdmin = () => me?.role === 'admin';
const SERVICES = { statement: 'كشف الحساب', reports: 'التقارير', vehicles: 'إضافة المركبات', drivers: 'إضافة سائق', transfers: 'تعديل الرصيد' };
const ST = { completed: 'ok', partial: 'warn', failed: 'err', queued: 'brand', running: 'brand', preview: '', cancelled: '' };
const RESOLVED = { button: 'زر', rules: 'قواعد', ai: 'نموذج', none: 'لم يُفهم' };
const ICON = {
  overview: '<rect x="4" y="4" width="6.5" height="6.5" rx="2"/><rect x="13.5" y="4" width="6.5" height="6.5" rx="3.25"/><rect x="4" y="13.5" width="6.5" height="6.5" rx="3.25"/><rect x="13.5" y="13.5" width="6.5" height="6.5" rx="2"/>',
  companies: '<path d="M4 20V6l8-3v17M12 9h8v11M7 9h2M7 13h2M7 17h2M15 13h2M15 17h2M3 20h18"/>',
  requests: '<path d="M7 3.5h7l4.5 4.5v11a2 2 0 0 1-2 2h-9.5a2 2 0 0 1-2-2v-13.5a2 2 0 0 1 2-2z"/><path d="M14 3.5V8h4.5M8.5 12.5h7M8.5 16h5"/>',
  integrations: '<path d="M9 7V3M15 7V3M7 7h10v4a5 5 0 0 1-10 0zM12 16v5"/>',
  controls: '<path d="M12 3 3.5 19h17z"/><path d="M12 10v4M12 16.5v.5"/>',
  ai: '<rect x="5" y="7" width="14" height="11" rx="3"/><path d="M12 3v4M9 12h.01M15 12h.01M9.5 15h5"/>',
  outbox: '<rect x="3.5" y="5.5" width="17" height="13" rx="2.5"/><path d="m4.5 7 7.5 6 7.5-6"/>',
  inbox: '<path d="M4 13h4l2 3h4l2-3h4M5 5h14l1 8v6H4v-6z"/>',
  audit: '<path d="M7 3.5h10a2 2 0 0 1 2 2v13a2 2 0 0 1-2 2h-10a2 2 0 0 1-2-2v-13a2 2 0 0 1 2-2z"/><path d="M9 8.5h6M9 12h6M9 15.5h3.5"/>',
};
const svg = k => `<svg viewBox="0 0 24 24" aria-hidden="true">${ICON[k]}</svg>`;
const TITLES = { overview: 'قرار التجربة والتكلفة', companies: 'الشركات والخدمات', requests: 'تتبع الطلبات', integrations: 'صحة التكاملات والجداول', controls: 'الطوارئ', ai: 'إعدادات الذكاء الاصطناعي', outbox: 'الرسائل الصادرة', inbox: 'صندوق الاختبار', audit: 'سجل التدقيق' };
const ms = v => v == null ? '—' : v < 1000 ? `${num(v, 0)}ms` : `${num(v / 1000, 1)} ث`;
const pct = v => v == null ? '—' : `${num(v, 1)}%`;
const money = v => v == null ? '—' : `${num(v, 4)} ريال`;
const pill = (cls, t) => `<span class="pill ${cls || ''}">${esc(t)}</span>`;

async function route() {
  clearInterval(timer);
  const [, page = 'overview', id] = (location.hash || '#/overview').split('?')[0].split('/');
  try {
    if (!me) { me = await api('GET', '/api/admin/me').catch(e => { if (e.status === 401) return null; throw e; }); if (!me) return login(); }
    nav(page);
    app.innerHTML = '<p class="muted">جاري التحميل…</p>';
    const pages = { overview, companies, requests: () => id ? requestView(id) : requests(), integrations, controls, ai: aiPage, outbox, inbox, audit };
    await (pages[page] || overview)();
  } catch (e) { if (e.status === 401) { me = null; return login(); } app.innerHTML = `<div class="card"><div class="note err">${esc(e.message)}</div></div>`; }
}
window.addEventListener('hashchange', route);

function nav(page) {
  document.body.classList.remove('out');
  const items = ['overview', 'companies', 'requests', 'integrations', 'controls', 'ai', 'outbox', ...(cfg.testEnvironment ? ['inbox'] : []), 'audit'];
  $('#nav').innerHTML = items.map(k => `<a class="item ${page === k ? 'on' : ''}" href="#/${k}" ${page === k ? 'aria-current="page"' : ''}><span class="ic">${svg(k)}</span><span class="lb">${TITLES[k]}</span></a>`).join('');
  $('#title').textContent = TITLES[page] || 'الإدارة';
  $('#who').innerHTML = `<span class="chip"><span class="avatar">${esc(me.name.trim()[0] || '؟')}</span><span><b>${esc(me.name)}</b><small>${me.role === 'admin' ? 'مدير التجربة' : 'دعم (بيانات مختصرة)'}</small></span></span><button id="lo" class="small">خروج</button>`;
  $('#lo').onclick = async () => { await api('POST', '/api/admin/logout'); me = null; login(); };
  document.body.classList.remove('menu');
}
$('#burger').onclick = () => document.body.classList.toggle('menu');
$('#scrim').onclick = () => document.body.classList.remove('menu');
$('#collapse').onclick = () => { document.body.classList.toggle('mini'); localStorage.setItem('mfb-mini', document.body.classList.contains('mini') ? '1' : ''); };
if (localStorage.getItem('mfb-mini')) document.body.classList.add('mini');

function login() {
  document.body.classList.add('out'); $('#title').textContent = 'دخول الموظفين'; $('#nav').innerHTML = ''; $('#who').innerHTML = '';
  app.innerHTML = `<section class="card" style="max-width:480px;margin:auto"><h2>دخول فريق مفتاح</h2>
    <form id="lf"><label for="sid">رقم الموظف</label><input id="sid" required autocomplete="username"><label for="key">مفتاح الدخول</label><input id="key" type="password" required autocomplete="current-password"><div style="margin-top:12px"><button class="primary">دخول</button></div></form>
    ${cfg.testLogin ? `<h3>بيئة الاختبار</h3><div class="row"><button class="small" data-s="ADM-1">مدير التجربة</button><button class="small" data-s="SUP-1">موظف دعم</button></div>` : ''}</section>`;
  const done = async (p) => { me = p ? await api('GET', '/api/admin/me') : null; if (!location.hash) location.hash = '#/overview'; route(); };
  $('#lf').onsubmit = e => { e.preventDefault(); busy(e.submitter, async () => { await api('POST', '/api/admin/login', { id: $('#sid').value, key: $('#key').value }); await done(true); }); };
  $$('[data-s]', app).forEach(b => b.onclick = () => busy(b, async () => { await api('POST', '/api/admin/test-login', { id: b.dataset.s }); await done(true); }));
}

// سبب إلزامي لكل إجراء حساس، مع نص الأثر إن وجد
function confirmReason(title, impact, danger) {
  dlg.innerHTML = `<form method="dialog"><h2 style="margin-top:0">${esc(title)}</h2>${impact ? `<div class="note warn">${esc(impact)}</div>` : ''}
    <label for="rsn">السبب (يُسجَّل في التدقيق)</label><textarea id="rsn" rows="2" required minlength="4"></textarea>
    <div class="row" style="margin-top:12px"><button class="${danger ? 'danger' : 'primary'}" value="ok">تنفيذ</button><button value="cancel" formnovalidate>إلغاء</button></div></form>`;
  dlg.showModal();
  return new Promise(res => dlg.onclose = () => res(dlg.returnValue === 'ok' ? $('#rsn').value.trim() : null));
}

// ---------------- قرار التجربة ----------------
async function overview() {
  const days = +(new URLSearchParams(location.hash.split('?')[1] || '').get('days') || 14);
  const o = await api('GET', `/api/admin/overview?days=${days}`);
  const t = o.totals;
  const pilots = o.companies.filter(c => c.pilotEnabled);
  const decCls = d => d === 'يوصى بالتوسع' ? 'ok' : d === 'غير مفعلة' ? '' : d === 'بيانات غير كافية' ? 'brand' : 'warn';
  app.innerHTML = `
  <div class="row" style="justify-content:space-between;margin-bottom:10px"><p class="muted" style="margin:0">آخر ${days} يومًا · ${pilots.length} شركة في التجربة</p>
    <div class="row">${[7, 14, 30].map(d => `<a class="btn small ${d === days ? 'primary' : ''}" href="#/overview?days=${d}">${d} يوم</a>`).join('')}</div></div>
  <div class="grid">
    <div class="stat"><b data-testid="accuracy">${pct(t.accuracyPct)}</b><span>الدقة (أدنى قيمة: مطابقة الكشوف، حفظ المركبات، إرسال التقارير)</span></div>
    <div class="stat"><b>${num(t.minutesSaved, 1)} د</b><span>وقت موفّر مقابل خط الأساس اليدوي</span></div>
    <div class="stat"><b>${money(t.costPerCompletedSar)}</b><span>تكلفة الطلب المكتمل (ذكاء + رسائل)</span></div>
    <div class="stat"><b>${pct(t.withoutModelPct)}</b><span>حُلّ بلا نموذج (أزرار + قواعد اللهجة)</span></div>
    <div class="stat"><b>${ms(t.firstUsefulP50Ms)}</b><span>أول رد مفيد (الوسيط) · p90 ${ms(t.firstUsefulP90Ms)}</span></div>
    <div class="stat"><b>${num(t.completed, 0)} من ${num(t.requests, 0)}</b><span>طلبات مكتملة · ${num(t.failed, 0)} متعثرة · ${num(t.inProgress, 0)} قيد التنفيذ</span></div>
  </div>
  <section class="card" style="margin-top:14px"><h2>حسب الشركة</h2><div class="tablewrap"><table class="stack"><thead><tr>
    <th>الشركة</th><th>القرار</th><th>الدقة</th><th>وقت موفّر</th><th>تكلفة ذكاء</th><th>تكلفة رسائل</th><th>تكلفة/مكتمل</th><th>الشهر / السقف</th><th>بلا نموذج</th><th>أول رد</th><th>مكتمل</th></tr></thead><tbody>
    ${o.companies.map(c => { const s = c.stats; const capPct = c.costCapSar > 0 ? 100 * s.monthCostSar / c.costCapSar : 0; return `<tr>
      <td data-l="الشركة"><b>${esc(c.name)}</b><br><span class="muted mini">${esc(c.id)}</span></td>
      <td data-l="القرار">${pill(decCls(c.decision), c.decision)}</td>
      <td data-l="الدقة">${pct(s.accuracyPct)}</td><td data-l="وقت موفّر">${num(s.minutesSaved, 1)} د</td>
      <td data-l="ذكاء">${money(s.aiCostSar)}</td><td data-l="رسائل">${money(s.msgCostSar)}</td><td data-l="تكلفة/مكتمل">${money(s.costPerCompletedSar)}</td>
      <td data-l="الشهر / السقف"><span class="${capPct >= 100 ? 'st-failed' : capPct >= 80 ? 'st-invalid' : ''}">${num(s.monthCostSar, 2)} من ${num(c.costCapSar, 0)}</span></td>
      <td data-l="بلا نموذج">${pct(s.withoutModelPct)}</td><td data-l="أول رد">${ms(s.firstUsefulP50Ms)}</td>
      <td data-l="مكتمل"><a href="#/requests?company=${esc(c.id)}">${num(s.completed, 0)} من ${num(s.requests, 0)}</a></td></tr>`; }).join('')}
  </tbody></table></div>
  <p class="muted mini">القرار لكل شركة: «يوصى بالتوسع» عند ≥5 طلبات مكتملة، ودقة ≥ الحد المضبوط، وتكلفة الشهر تحت السقف، ووقت موفّر موجب. خط الأساس اليدوي (دقائق): ${Object.entries(o.baselineMinutes).map(([k, v]) => `${esc(k)} ${v}`).join(' · ')}</p></section>`;
  timer = setInterval(() => { if (!dlg.open && location.hash.startsWith('#/overview')) overview().catch(() => {}); }, 30000);
}

// ---------------- الشركات ----------------
async function companies() {
  const o = await api('GET', '/api/admin/overview');
  app.innerHTML = `${isAdmin() ? '' : '<div class="note">عرض فقط — التعديل لمدير التجربة.</div>'}
  <div class="grid">${o.companies.map(c => `<section class="card" data-c="${esc(c.id)}">
    <div class="row" style="justify-content:space-between"><h2 style="margin:0">${esc(c.name)}</h2>${pill(c.pilotEnabled ? 'ok' : '', c.pilotEnabled ? 'التجربة مفعّلة' : 'غير مفعّلة')}</div>
    <p class="muted mini">${esc(c.id)} · تكلفة الشهر ${num(c.stats.monthCostSar, 2)} ريال</p>
    <form class="cf">
      <label class="rcpt"><input type="checkbox" name="pilot" ${c.pilotEnabled ? 'checked' : ''}> تفعيل التجربة لهذه الشركة</label>
      <label>الخدمات المفعّلة</label>${Object.entries(SERVICES).map(([k, v]) => `<label class="rcpt"><input type="checkbox" name="svc" value="${k}" ${c.services.split(',').includes(k) ? 'checked' : ''}> ${v}</label>`).join('')}
      <div class="row2"><div><label>سقف التكلفة الشهري (ريال)</label><input type="number" name="cap" min="0" step="1" value="${c.costCapSar}"></div><div></div></div>
      <label class="rcpt"><input type="checkbox" name="ai" ${c.allowAi ? 'checked' : ''}> السماح بالنموذج للنص الحر</label>
      <label class="rcpt"><input type="checkbox" name="fb" ${c.allowAiFallback ? 'checked' : ''}> السماح بالمزود الاحتياطي عند الفشل</label>
      ${isAdmin() ? '<div class="actions"><button class="primary small">حفظ</button></div>' : ''}
    </form></section>`).join('')}</div>`;
  if (!isAdmin()) $$('input', app).forEach(i => i.disabled = true);
  $$('.cf', app).forEach(f => f.onsubmit = async e => {
    e.preventDefault(); const id = f.closest('[data-c]').dataset.c;
    const reason = await confirmReason('تعديل إعدادات الشركة', f.pilot.checked ? null : 'إيقاف التجربة يمنع موظفي الشركة من استخدام مفتاح فورًا. الجداول والطلبات المحفوظة تبقى.');
    if (!reason) return;
    await busy(e.submitter, () => api('PATCH', `/api/admin/companies/${id}`, { pilotEnabled: f.pilot.checked, services: $$('[name=svc]:checked', f).map(x => x.value), costCapSar: +f.cap.value, allowAi: f.ai.checked, allowAiFallback: f.fb.checked, reason }));
    toast('حُفظ وسُجّل في التدقيق'); companies();
  });
}

// ---------------- الطلبات ----------------
async function requests() {
  const qs = new URLSearchParams(location.hash.split('?')[1] || '');
  const list = await api('GET', '/api/admin/requests?' + qs);
  const f = (k, v, t) => `<a class="btn small ${qs.get(k) === v || (!v && !qs.get(k)) ? 'primary' : ''}" href="#/requests?${new URLSearchParams({ ...Object.fromEntries(qs), [k]: v })}">${t}</a>`;
  app.innerHTML = `<div class="row" style="margin-bottom:10px;gap:6px">${f('status', '', 'الكل')}${f('status', 'attention', 'تحتاج متابعة')}${f('status', 'failed', 'متعثرة')}${f('status', 'queued', 'في الطابور')}${f('status', 'completed', 'مكتملة')}</div>
  <section class="card"><div class="tablewrap"><table class="stack"><thead><tr><th>الطلب</th><th>الشركة</th><th>المستخدم</th><th>النوع</th><th>الحالة</th><th>فُهم عبر</th><th>مرجع سيارة آب</th><th>التكلفة</th><th>الوقت</th></tr></thead><tbody>
  ${list.map(r => `<tr><td data-l="الطلب"><a href="#/requests/${r.id}">${esc(r.ref)}</a></td><td data-l="الشركة">${esc(r.company || r.companyId)}</td><td data-l="المستخدم">${esc(r.user)}</td>
    <td data-l="النوع">${esc(r.kindName)}</td><td data-l="الحالة">${pill(ST[r.status], r.statusLabel)}${r.error ? `<br><span class="muted mini">${esc(r.errorStep || '')}: ${esc(r.error)}</span>` : ''}</td>
    <td data-l="فُهم عبر">${esc(RESOLVED[r.resolvedBy] || r.resolvedBy)}${r.aiProvider ? ` (${esc(r.aiProvider)})` : ''}</td><td data-l="المرجع">${esc(r.syarahRef || '—')}</td>
    <td data-l="التكلفة">${r.cost ? num(r.cost, 4) : '0'}</td><td data-l="الوقت">${when(r.createdAt)}</td></tr>`).join('') || '<tr><td colspan="9" class="muted">لا طلبات</td></tr>'}
  </tbody></table></div></section>`;
  timer = setInterval(() => { if (!dlg.open && location.hash.startsWith('#/requests') && !location.hash.match(/requests\/[0-9a-f-]{36}/)) requests().catch(() => {}); }, 15000);
}
async function requestView(id) {
  const d = await api('GET', `/api/admin/requests/${id}`); const r = d.request;
  app.innerHTML = `<p><a href="#/requests">← كل الطلبات</a></p>
  <div class="grid">
    <section class="card"><h2>${esc(r.ref)} — ${esc(r.kindName)}</h2>
      <div class="svc"><span>الحالة</span>${pill(ST[r.status], r.statusLabel)}</div>
      <div class="svc"><span>الشركة / المستخدم</span><span>${esc(r.companyId)} · ${esc(r.user)}</span></div>
      ${r.input ? `<div class="svc"><span>نص العميل</span><span>${esc(r.input)}</span></div>` : ''}
      <div class="svc"><span>فُهم عبر</span><span>${esc(RESOLVED[r.resolvedBy] || r.resolvedBy)}${r.aiProvider ? ' · ' + esc(r.aiProvider) : ''}</span></div>
      <div class="svc"><span>مرجع سيارة آب</span><b>${esc(r.syarahRef || '—')}</b></div>
      <div class="svc"><span>أول رد مفيد</span><span>${ms(r.firstUsefulMs)}</span></div>
      <div class="svc"><span>تكلفة الذكاء / الرسائل</span><span>${money(r.aiCostSar)} / ${money(r.msgCostSar)}</span></div>
      ${r.reconciled != null ? `<div class="svc"><span>مطابقة الكشف</span>${pill(r.reconciled ? 'ok' : 'err', r.reconciled ? 'متطابق' : 'غير متطابق')}</div>` : ''}
      ${r.error ? `<div class="note err">تعثر في خطوة <b>${esc(r.errorStep || '—')}</b>: ${esc(r.error)}</div>` : ''}
      <div class="note ${d.retry.can ? 'warn' : ''}"><b>الخطوة التالية:</b> ${esc(d.retry.what)}${d.retry.step ? ` <span class="muted">(${esc(d.retry.step)})</span>` : ''}</div>
      ${d.retry.can ? `<div class="actions"><button class="primary" id="rt">أعد المحاولة من حيث توقف</button></div>` : ''}
    </section>
    <section class="card"><h2>المسار من البداية للنتيجة</h2><ol class="tl">${d.timeline.map(t => `<li class="${t.ok ? 'done' : 'bad'}"><b>${esc(t.step)}</b> <span class="muted mini">${when(t.at)}</span><br><span class="muted">${esc(t.detail)}</span></li>`).join('')}</ol></section>
  </div>
  ${d.rows.length ? `<section class="card"><h2>صفوف المركبات (${d.rows.length})</h2><div class="tablewrap"><table class="mini"><thead><tr><th>#</th><th>اللوحة</th><th>الفرع</th><th>الحالة</th><th>المحاولات</th><th>سيارة آب</th><th>ملاحظة</th></tr></thead><tbody>
    ${d.rows.map(x => `<tr><td>${x.rowNo}</td><td>${esc(x.plate)}</td><td>${esc(x.branchId || '—')}</td><td class="st-${esc(x.status)}">${esc(x.status)}${x.retryable ? ' ↻' : ''}</td><td>${x.attempts}</td><td>${esc(x.syarahVehicleId || '')} <span class="muted">${esc(x.operationRef || '')}</span></td><td class="muted">${esc(x.issues || x.error || '')}</td></tr>`).join('')}</tbody></table></div></section>` : ''}
  ${d.schedule ? `<section class="card"><h2>الجدول ${esc(d.schedule.ref)}</h2><p>${esc(d.schedule.frequency)} ${esc(d.schedule.timeOfDay)} · ${esc(d.schedule.channel)} · ${pill(d.schedule.status === 'active' ? 'ok' : 'warn', d.schedule.status)} · القادم ${esc(d.schedule.nextRun)}${d.schedule.pausedReason ? ` · ${esc(d.schedule.pausedReason)}` : ''}</p>
    ${d.runs.length ? `<table class="mini"><thead><tr><th>الفترة</th><th>الحالة</th><th>محاولات</th><th>خطأ</th><th>الإنجاز</th></tr></thead><tbody>${d.runs.map(x => `<tr><td>${esc(x.periodKey)}</td><td>${esc(x.status)}</td><td>${x.attempts}</td><td class="muted">${esc(x.error || '')}</td><td>${when(x.doneAt)}</td></tr>`).join('')}</tbody></table>` : '<p class="muted">لم يُشغّل بعد.</p>'}</section>` : ''}
  ${d.messages.length ? `<section class="card"><h2>الرسائل</h2><table class="mini"><tbody>${d.messages.map(m => `<tr><td>${esc(m.channel)}</td><td>${esc(m.to)}</td><td>${esc(m.status)}</td><td>${num(m.costSar, 4)} ريال</td><td>${when(m.sentAt)}</td><td class="muted">${esc(m.error || '')}</td></tr>`).join('')}</tbody></table></section>` : ''}`;
  $('#rt') && ($('#rt').onclick = async () => {
    const reason = await confirmReason('إعادة المحاولة', d.retry.what); if (!reason) return;
    const x = await api('POST', `/api/admin/requests/${id}/retry`, { reason }); toast(x.result); requestView(id);
  });
}

// ---------------- التكاملات ----------------
async function integrations() {
  const d = await api('GET', '/api/admin/integrations');
  const s = d.schedules;
  app.innerHTML = `<div class="grid">
    <section class="card"><div class="row" style="justify-content:space-between"><h2 style="margin:0">صحة التكاملات</h2><button class="small" id="hc">افحص الآن</button></div>
      ${d.checks.map(h => `<div class="svc"><div><b>${esc(h.name)}</b><div class="muted mini">${esc(h.detail || '')}${h.ms != null ? ` · ${num(h.ms, 0)}ms` : ''}<br>آخر فحص ${when(h.at)}${h.ok ? '' : ` · آخر نجاح ${when(h.lastOkAt)}`}</div></div>${pill(/محاكاة/.test(h.detail || '') ? 'warn' : h.ok ? 'ok' : /غير مهيأ|not configured/i.test(h.detail || '') ? '' : 'err', /محاكاة/.test(h.detail || '') ? 'محاكاة' : h.ok ? 'يعمل' : /غير مهيأ|not configured/i.test(h.detail || '') ? 'غير مهيأ' : 'متعثر')}</div>`).join('') || '<p class="muted">لم يُجرَ فحص بعد.</p>'}
      <h3>قنوات الرسائل الفعلية</h3>${Object.entries(d.messaging).map(([k, v]) => `<div class="svc"><span>${esc(k)}</span><span class="muted">${esc(typeof v === 'object' ? JSON.stringify(v) : v)}</span></div>`).join('')}
    </section>
    <section class="card"><h2>التقارير المجدولة</h2>
      <div class="row" style="gap:6px">${pill('ok', `فعّالة ${s.active}`)}${pill('warn', `موقوفة ${s.paused}`)}${pill(s.overdue ? 'err' : '', `متأخرة ${s.overdue}`)}</div>
      <div class="tablewrap"><table class="mini"><thead><tr><th>الجدول</th><th>الشركة</th><th>التكرار</th><th>القادم (الرياض)</th><th>الحالة</th></tr></thead><tbody>
      ${s.list.map(x => `<tr><td>${esc(x.ref)}</td><td>${esc(x.company)}</td><td>${esc(x.freq)} ${esc(x.timeOfDay)} · ${esc(x.channel)}</td><td>${esc(x.next)}</td><td>${pill(x.status === 'active' ? 'ok' : 'warn', x.status === 'active' ? 'فعّال' : 'موقوف')}${x.pausedReason ? `<br><span class="muted">${esc(x.pausedReason)}</span>` : ''}</td></tr>`).join('') || '<tr><td colspan="5" class="muted">لا جداول</td></tr>'}</tbody></table></div>
      <h3>آخر التشغيلات</h3><table class="mini"><tbody>${d.recentRuns.map(x => `<tr><td>${esc(x.company)}</td><td>${esc(x.periodKey)}</td><td>${pill(x.status === 'sent' ? 'ok' : x.status === 'failed' ? 'err' : 'brand', x.status)}</td><td class="muted">${esc(x.error || '')}</td><td>${when(x.doneAt)}</td></tr>`).join('') || '<tr><td class="muted">لا تشغيلات</td></tr>'}</tbody></table>
    </section></div>`;
  $('#hc').onclick = e => busy(e.currentTarget, async () => { await api('POST', '/api/admin/integrations/check'); integrations(); });
  timer = setInterval(() => { if (!dlg.open && location.hash.startsWith('#/integrations')) integrations().catch(() => {}); }, 30000);
}

// ---------------- الطوارئ ----------------
async function controls() {
  const c = await api('GET', '/api/admin/controls');
  const a = isAdmin();
  app.innerHTML = `${c.maintenance ? `<div class="note err"><b>وضع الصيانة مفعّل:</b> ${esc(c.maintenance)}</div>` : ''}
  ${a ? '' : '<div class="note">صلاحيتك عرض فقط — أوامر الطوارئ لمدير التجربة. إعادة محاولة الطلبات متاحة لك من صفحة الطلب.</div>'}
  <div class="grid"><section class="card"><h2>إيقاف ميزة</h2><p class="muted mini">الطلبات الجارية لا تُفقد: تبقى محفوظة وتُستكمل من حيث توقفت عند إعادة التشغيل.</p>
    ${c.features.map(f => `<div class="svc"><div><b>${esc(f.name)}</b>${f.reason ? `<div class="muted mini">${esc(f.reason)} — ${esc(f.updatedBy || '')} ${when(f.updatedAt)}</div>` : ''}</div><div class="row">${pill(f.on ? 'ok' : 'err', f.on ? 'يعمل' : 'موقوف')}${a ? `<button class="small ${f.on ? 'danger' : ''}" data-k="${esc(f.key)}" data-v="${f.on ? 'off' : 'on'}">${f.on ? 'إيقاف' : 'تشغيل'}</button>` : ''}</div></div>`).join('')}
    <div class="svc"><div><b>وضع الصيانة</b><div class="muted mini">يوقف كل الخدمات للعملاء برسالة</div></div>${a ? (c.maintenance ? `<button class="small" data-k="maintenance" data-v="off">إنهاء</button>` : `<button class="small danger" id="mnt">تفعيل</button>`) : ''}</div></section>
    <section class="card"><h2>مزود الذكاء الاصطناعي</h2>
      <div class="svc"><span>الأساسي</span><b>${c.ai.primary === 'anthropic' ? 'Claude' : 'OpenAI'}</b></div>
      ${c.providers.map(p => `<div class="svc"><span>${esc(p.name)}</span>${pill(p.configured ? 'ok' : '', p.configured ? 'مهيأ' : 'لا يوجد مفتاح')}</div>`).join('')}
      ${a ? `<div class="actions"><button class="primary small" id="sw">بدّل إلى ${c.ai.primary === 'anthropic' ? 'OpenAI' : 'Claude'}</button></div>` : ''}
    </section></div>`;
  $$('[data-k]', app).forEach(b => b.onclick = async () => {
    const imp = b.dataset.k === 'maintenance' ? null : (await api('GET', `/api/admin/controls/impact?key=${b.dataset.k}`)).text;
    const reason = await confirmReason(`${b.dataset.v === 'off' ? 'إيقاف' : 'تشغيل'} ${b.closest('.svc').querySelector('b').textContent}`, b.dataset.v === 'off' ? imp : 'العناصر المعلقة تُستكمل من حيث توقفت.', b.dataset.v === 'off');
    if (!reason) return;
    await api('POST', '/api/admin/controls', { key: b.dataset.k, value: b.dataset.v, reason }); toast('نُفّذ وسُجّل في التدقيق'); controls();
  });
  $('#mnt') && ($('#mnt').onclick = async () => {
    const msg = prompt('رسالة الصيانة للعملاء', 'صيانة قصيرة لمفتاح، نرجع خلال دقائق. طلباتك محفوظة.'); if (!msg) return;
    const reason = await confirmReason('تفعيل وضع الصيانة', (await api('GET', '/api/admin/controls/impact?key=all')).text, true); if (!reason) return;
    await api('POST', '/api/admin/controls', { key: 'maintenance', value: msg, reason }); controls();
  });
  $('#sw') && ($('#sw').onclick = async () => {
    const to = c.ai.primary === 'anthropic' ? 'openai' : 'anthropic';
    const reason = await confirmReason('تبديل المزود الأساسي', 'الطلبات الجديدة فقط تتأثر. الاحتياطي يبقى حسب إعداد السماح.'); if (!reason) return;
    await api('POST', '/api/admin/controls', { key: 'ai.primary', value: to, reason }); controls();
  });
}

// ---------------- إعدادات الذكاء ----------------
async function aiPage() {
  const c = await api('GET', '/api/admin/controls'); const s = c.ai; const a = isAdmin();
  app.innerHTML = `<section class="card" style="max-width:720px"><h2>المزود والنموذج والحدود</h2>
    <p class="muted mini">الأزرار وما تفهمه قواعد اللهجة يُنفّذ بلا نموذج. النموذج يستخرج طلبًا منظمًا فقط ويتحقق منه الخادم؛ الأرقام كلها من سيارة آب. نصوص العملاء تُرسل بعد إخفاء الإيميلات والجوالات.</p>
    <form id="af"><div class="row2"><div><label>المزود الأساسي</label><select name="primary"><option value="anthropic" ${s.primary === 'anthropic' ? 'selected' : ''}>Claude (Anthropic)</option><option value="openai" ${s.primary === 'openai' ? 'selected' : ''}>OpenAI</option></select></div>
      <div><label>المهلة (ثوانٍ)</label><input type="number" name="timeoutSeconds" min="2" max="60" value="${s.timeoutSeconds}"></div></div>
      <div class="row2"><div><label>نموذج Claude</label><input name="anthropicModel" value="${esc(s.anthropicModel)}"></div><div><label>نموذج OpenAI</label><input name="openAiModel" value="${esc(s.openAiModel)}"></div></div>
      <div class="row2"><div><label>أقصى تكلفة للطلب الواحد (ريال)</label><input type="number" step="0.01" min="0" name="maxCostPerRequestSar" value="${s.maxCostPerRequestSar}"></div><div><label>السقف الشهري العام (ريال)</label><input type="number" min="0" name="globalMonthlyCapSar" value="${s.globalMonthlyCapSar}"></div></div>
      <label class="rcpt"><input type="checkbox" name="allowFallback" ${s.allowFallback ? 'checked' : ''}> الانتقال للمزود الآخر عند الفشل (ضمن المهلة وحدود التكلفة)</label>
      <h3>الأسعار (دولار لكل مليون رمز: إدخال/إخراج)</h3>
      ${Object.entries(s.pricesUsdPerMTok || {}).map(([m, p]) => `<div class="svc"><span>${esc(m)}</span><span>${num(p[0], 2)} / ${num(p[1], 2)}</span></div>`).join('')}
      ${a ? '<div class="actions"><button class="primary">حفظ</button></div>' : ''}</form></section>`;
  if (!a) $$('input,select', app).forEach(i => i.disabled = true);
  $('#af').onsubmit = async e => {
    e.preventDefault(); const f = e.target;
    const settings = { ...s, primary: f.primary.value, timeoutSeconds: +f.timeoutSeconds.value, anthropicModel: f.anthropicModel.value.trim(), openAiModel: f.openAiModel.value.trim(), maxCostPerRequestSar: +f.maxCostPerRequestSar.value, globalMonthlyCapSar: +f.globalMonthlyCapSar.value, allowFallback: f.allowFallback.checked };
    const reason = await confirmReason('حفظ إعدادات الذكاء'); if (!reason) return;
    await api('PUT', '/api/admin/ai', { settings, reason }); toast('حُفظت الإعدادات'); aiPage();
  };
}

// ---------------- الرسائل ----------------
async function outbox() {
  const l = await api('GET', '/api/admin/outbox');
  const cls = { sent: 'ok', pending: 'brand', sending: 'brand', failed: 'err', unknown: 'warn' };
  app.innerHTML = `<section class="card"><p class="muted mini">«غير مؤكد» = انقطع الاتصال بعد الإرسال ولم يمكن التحقق. لا تُعاد الرسالة تلقائيًا كي لا تصل مرتين؛ قرر بعد مراجعة مزود الرسائل.</p><div class="tablewrap"><table class="stack"><thead><tr><th>#</th><th>الشركة</th><th>القناة</th><th>إلى</th><th>الموضوع</th><th>الحالة</th><th>التكلفة</th><th>الوقت</th><th></th></tr></thead><tbody>
  ${l.map(o => `<tr><td data-l="#">${o.id}</td><td data-l="الشركة">${esc(o.companyId)}</td><td data-l="القناة">${o.channel === 'whatsapp' ? 'واتساب' : 'إيميل'}</td><td data-l="إلى">${esc(o.to)}</td><td data-l="الموضوع">${esc(o.subject || '')}</td>
    <td data-l="الحالة">${pill(cls[o.status], o.status === 'unknown' ? 'غير مؤكد' : o.status)}${o.error ? `<br><span class="muted mini">${esc(o.error)}</span>` : ''}</td><td data-l="التكلفة">${num(o.costSar, 4)}</td><td data-l="الوقت">${when(o.sentAt || o.createdAt)}</td>
    <td>${['unknown', 'failed'].includes(o.status) ? `<button class="small" data-o="${o.id}" data-a="resend">أعد الإرسال</button>${o.status === 'unknown' ? `<button class="small" data-o="${o.id}" data-a="mark_sent">وصلت</button>` : ''}` : ''}</td></tr>`).join('') || '<tr><td colspan="9" class="muted">لا رسائل</td></tr>'}
  </tbody></table></div></section>`;
  $$('[data-o]', app).forEach(b => b.onclick = async () => {
    const reason = await confirmReason(b.dataset.a === 'resend' ? 'إعادة الإرسال' : 'تأكيد الوصول', b.dataset.a === 'resend' ? 'تأكد من سجل المزود أن الرسالة لم تصل، وإلا ستصل مرتين.' : null); if (!reason) return;
    await api('POST', `/api/admin/outbox/${b.dataset.o}`, { action: b.dataset.a, reason }); toast('تم'); outbox();
  });
}

async function inbox() {
  const l = await api('GET', '/api/admin/test-inbox');
  app.innerHTML = `<div class="note">صندوق بيئة الاختبار: الرسائل التي تُرسل لمستلمين اختبار حين لا تُضبط قناة حقيقية (SMTP / WhatsApp).</div>
  ${l.map(m => `<section class="card"><div class="row" style="justify-content:space-between"><b>${esc(m.subject || '(بدون موضوع)')}</b><span class="muted mini">${m.channel === 'whatsapp' ? 'واتساب' : 'إيميل'} → ${esc(m.to)} · ${when(m.at)}</span></div>${m.body ? `<pre style="white-space:pre-wrap;font:inherit;margin:8px 0 0">${esc(m.body)}</pre>` : '<p class="muted mini">المحتوى مخفي عن الدعم.</p>'}</section>`).join('') || '<p class="muted">لا رسائل</p>'}`;
}

async function audit() {
  const l = await api('GET', '/api/admin/audit');
  app.innerHTML = `<section class="card"><div class="tablewrap"><table class="stack"><thead><tr><th>الوقت</th><th>المنفّذ</th><th>الإجراء</th><th>الهدف</th><th>الشركة</th><th>السبب</th><th>التفاصيل</th></tr></thead><tbody>
  ${l.map(a => `<tr><td data-l="الوقت">${when(a.at)}</td><td data-l="المنفّذ">${esc(a.actor)} <span class="muted">${esc(a.role)}</span></td><td data-l="الإجراء">${esc(a.action)}</td><td data-l="الهدف">${esc(a.target || '')}</td><td data-l="الشركة">${esc(a.companyId || '')}</td><td data-l="السبب">${esc(a.reason || '')}</td><td data-l="التفاصيل" class="muted mini">${esc(a.detail || '')}</td></tr>`).join('') || '<tr><td colspan="7" class="muted">فارغ</td></tr>'}
  </tbody></table></div></section>`;
}

cfg = await api('GET', '/api/admin/config').catch(() => cfg);
route();
