/*
 * تركيب «مفتاح» داخل بوابة شركات سيارة آب — سطر واحد في قالب البوابة:
 *   <script src="https://<مفتاح>/embed.js" data-launch="/portal/miftah/launch" data-company="اسم الشركة" defer></script>
 * data-launch: مسار في البوابة (نفس الأصل، بكوكي جلسة البوابة) يعيد {url} برمز فتح لمرة واحدة.
 * الزر والنافذة يستخدمان خط وألوان منصة مفتاح. لا يقرأ السكربت أي بيانات من صفحة البوابة.
 */
(function () {
  var me = document.currentScript; if (!me || window.__miftah) return; window.__miftah = true;
  var origin = new URL(me.src).origin, launch = me.dataset.launch || '/portal/miftah/launch', company = me.dataset.company || '';
  var css = document.createElement('style');
  css.textContent = [
    '@font-face{font-family:"Readex Pro";src:url(' + origin + '/fonts/readex-arabic-500.woff2) format("woff2");font-weight:500;font-display:swap}',
    '#mft-btn{position:fixed;inset-inline-start:20px;bottom:20px;z-index:2147483000;display:flex;align-items:center;gap:8px;border:0;border-radius:999px;padding:10px 18px 10px 12px;background:linear-gradient(160deg,#24124a,#3a2a86);color:#fff;font:500 16px "Readex Pro","Segoe UI",Tahoma,sans-serif;box-shadow:0 8px 28px rgba(36,18,74,.35);cursor:pointer;min-height:48px}',
    '#mft-btn img{width:28px;height:28px}#mft-btn:focus-visible{outline:3px solid #a48bf6;outline-offset:3px}',
    '#mft-panel{position:fixed;inset-inline-start:20px;bottom:84px;width:420px;height:min(680px,calc(100vh - 110px));z-index:2147483001;border-radius:20px;overflow:hidden;box-shadow:0 16px 60px rgba(20,10,50,.35);background:#f5f3fb;display:none;border:1px solid #e2dcf3}',
    '#mft-panel.on{display:block}#mft-panel iframe{border:0;width:100%;height:100%;display:block}',
    '@media (max-width:600px){#mft-panel{inset:0;width:auto;height:auto;border-radius:0;bottom:0}#mft-btn.open{display:none}}'
  ].join('');
  document.head.appendChild(css);
  var btn = document.createElement('button');
  btn.id = 'mft-btn'; btn.type = 'button'; btn.setAttribute('aria-expanded', 'false'); btn.setAttribute('aria-controls', 'mft-panel');
  btn.innerHTML = '<img src="' + origin + '/brand/miftah-mark.svg" alt=""><span>مفتاح' + (company ? ' | ' + company.replace(/[<>&"]/g, '') : '') + '</span>';
  var panel = document.createElement('div'); panel.id = 'mft-panel'; panel.setAttribute('role', 'dialog'); panel.setAttribute('aria-label', 'مساعد مفتاح');
  document.body.appendChild(panel); document.body.appendChild(btn);
  var loaded = false;
  function open() {
    panel.classList.add('on'); btn.classList.add('open'); btn.setAttribute('aria-expanded', 'true');
    if (loaded) return; loaded = true;
    panel.innerHTML = '<p style="font:15px Readex Pro,sans-serif;color:#5e5679;padding:24px;text-align:center">جاري فتح مفتاح…</p>';
    fetch(launch, { method: 'POST', credentials: 'same-origin', headers: { 'X-Requested-With': 'miftah' } })
      .then(function (r) { if (!r.ok) throw new Error(r.status); return r.json(); })
      .then(function (d) { var f = document.createElement('iframe'); f.src = d.url; f.title = 'مفتاح'; f.allow = 'clipboard-write'; panel.innerHTML = ''; panel.appendChild(f); })
      .catch(function () { loaded = false; panel.innerHTML = '<p style="font:15px Readex Pro,sans-serif;color:#b3261e;padding:24px;text-align:center">تعذر فتح مفتاح. حدّث الصفحة وحاول مرة ثانية.</p>'; });
  }
  function close() { panel.classList.remove('on'); btn.classList.remove('open'); btn.setAttribute('aria-expanded', 'false'); btn.focus(); }
  btn.addEventListener('click', function () { panel.classList.contains('on') ? close() : open(); });
  window.addEventListener('message', function (e) { if (e.origin === origin && e.data === 'miftah:close') close(); if (e.origin === origin && e.data === 'miftah:relaunch') { loaded = false; open(); } });
  document.addEventListener('keydown', function (e) { if (e.key === 'Escape' && panel.classList.contains('on')) close(); });
})();
