// المسار الأول كاملًا في متصفح حقيقي: موظف يدخل بوابة شركته ← يفتح مفتاح ← يطلب كشف حساب ← يقارن بأرقام البوابة.
// التشغيل: PORTAL=http://127.0.0.1:5081 OUT=docs/evidence node tests/e2e/first-path.e2e.cjs
const { chromium } = require('playwright');
const PORTAL = process.env.PORTAL || 'http://127.0.0.1:5081';
const OUT = process.env.OUT || 'docs/evidence';
const USER = process.env.E2E_USER || 'U-1001', PASS = process.env.E2E_PASS || 'Syarah@2026';
const n = s => Number(String(s).replace(/[^\d.\-]/g, ''));

(async () => {
  const browser = await chromium.launch();
  const page = await browser.newPage({ ignoreHTTPSErrors: !!process.env.INSECURE, viewport: { width: 1360, height: 900 }, deviceScaleFactor: 2, locale: 'ar-SA' });
  const errors = []; page.on('pageerror', e => errors.push(e.message)); page.on('console', m => m.type() === 'error' && errors.push(m.text()));
  await page.goto(PORTAL + '/login');
  await page.fill('#u', USER); await page.fill('#p', PASS);
  await Promise.all([page.waitForNavigation(), page.click('button[type=submit]')]);
  await page.screenshot({ path: `${OUT}/01-portal-home.png` });

  // يفتح مفتاح من زر البوابة
  await page.click('#mft-btn');
  const frame = await (await page.waitForSelector('#mft-panel iframe')).contentFrame();
  await frame.waitForSelector('.quick button');
  const title = await frame.textContent('#title');
  if (!title.includes('مفتاح | ')) throw new Error('عنوان المساعد لا يحمل اسم الشركة: ' + title);
  await page.screenshot({ path: `${OUT}/02-miftah-open.png` });

  // يطلب الكشف باللهجة
  await frame.fill('#q', 'ابي كشف حساب الشهر الماضي');
  await frame.press('#q', 'Enter');
  await frame.waitForSelector('[data-testid=totals]', { timeout: 15000 });
  const m = {};
  for (const k of ['opening', 'credits', 'debits', 'closing', 'count']) m[k] = n(await frame.textContent(`[data-testid=totals] [data-k=${k}]`));
  const from = await frame.inputValue('form.chg [name=from]'), to = await frame.inputValue('form.chg [name=to]');
  const state = await frame.textContent('[data-testid=state]');
  await page.screenshot({ path: `${OUT}/03-miftah-statement.png` });

  // نفس الفترة في صفحة كشف الحساب بالبوابة
  await page.goto(`${PORTAL}/statement?from=${from}&to=${to}`);
  const p = {};
  for (const k of Object.keys(m)) p[k] = n(await page.textContent(`[data-k=${k}]`));
  await page.screenshot({ path: `${OUT}/04-portal-statement.png` });
  await browser.close();

  const diff = Object.keys(m).filter(k => m[k] !== p[k]);
  console.log(JSON.stringify({ user: USER, title, period: { from, to }, state: state.trim(), miftah: m, portal: p, match: diff.length === 0, consoleErrors: errors }, null, 2));
  if (diff.length || errors.length) process.exit(1);
})().catch(e => { console.error(e); process.exit(1); });
