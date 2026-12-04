// الخدمتان الأخريان في متصفح حقيقي: إضافة مركبات من Excel (معاينة ← تصحيح ← اعتماد ← نتيجة لكل صف ← ظهورها في البوابة)
// وجدولة تقرير أسبوعي (نموذج ← معاينة بالموعد القادم ← اعتماد برقم الجدول).
// التشغيل: PORTAL=http://127.0.0.1:5081 MIFTAH=http://127.0.0.1:5080 OUT=docs/evidence node tests/e2e/actions.e2e.cjs
const { chromium } = require('playwright');
const path = require('path');
const PORTAL = process.env.PORTAL || 'http://127.0.0.1:5081', MIFTAH = process.env.MIFTAH || 'http://127.0.0.1:5080';
const OUT = process.env.OUT || 'docs/evidence';
const suffix = String(Date.now()).slice(-3);

(async () => {
  const browser = await chromium.launch();
  const page = await browser.newPage({ ignoreHTTPSErrors: !!process.env.INSECURE, viewport: { width: 1360, height: 900 }, deviceScaleFactor: 2, locale: 'ar-SA' });
  const errors = []; page.on('pageerror', e => errors.push(e.message));
  await page.goto(PORTAL + '/login'); await page.fill('#u', 'U-1001'); await page.fill('#p', 'Syarah@2026');
  await Promise.all([page.waitForNavigation(), page.click('form button.primary[type=submit]')]);
  await page.click('#mft-btn');
  const frame = await (await page.waitForSelector('#mft-panel iframe')).contentFrame();
  await frame.waitForSelector('.quick button');

  // ---- المركبات: يحمّل نموذج سيارة آب من مفتاح ← يعبّيه ← يرفعه ← يصحح صفًا من المحادثة ----
  await frame.click('.quick button[data-go-act=vehicles]');
  await frame.waitForSelector('form.up input[type=file]');
  const [dl] = await Promise.all([page.waitForEvent('download'), frame.click('form.up a[download]')]);
  const tmp = require('os').tmpdir(), tpl = path.join(tmp, `tpl-${suffix}.xlsx`), filled = path.join(tmp, `filled-${suffix}.xlsx`);
  await dl.saveAs(tpl);
  require('child_process').execFileSync('python3', ['-I', path.join(__dirname, 'fill-template.py'), tpl, filled, suffix]);
  await page.screenshot({ path: `${OUT}/04b-vehicles-start.png` });
  if (await frame.locator('form.up select[name=branchId]').count()) await frame.selectOption('form.up select[name=branchId]', 'B-11');
  await frame.setInputFiles('form.up input[type=file]', filled);
  await frame.click('form.up button.primary');
  await frame.waitForSelector('table.rows');
  const card = () => frame.locator('.msg.bot').last();
  const invalidBefore = await frame.locator('table.rows td.st-invalid').count();
  // تصحيح رقم الهيكل للصف الخاطئ داخل المحادثة
  const bad = frame.locator('table.rows td.st-invalid').first().locator('xpath=..');
  await bad.locator('button.fx').click();
  await frame.fill('tr.fixrow [data-f=vin]', ('E2EFXD' + suffix + '00000000000').slice(0, 17));
  await page.screenshot({ path: `${OUT}/05a-vehicles-fix.png` });
  await frame.click('tr.fixrow button.primary');
  await frame.waitForFunction(() => !document.querySelector('tr.fixrow') && document.querySelectorAll('table.rows td.st-invalid').length === 0, null, { timeout: 15000 });
  await page.screenshot({ path: `${OUT}/05-vehicles-preview.png` });
  const before = await frame.textContent('[data-testid=state]:last-of-type').catch(() => '');
  await frame.locator('button.go').last().click();
  await frame.waitForFunction(() => { const s = [...document.querySelectorAll('[data-testid=state]')].pop(); return s && /محفوظة|اكتملت جزئيًا|متعثرة/.test(s.textContent); }, null, { timeout: 30000 });
  const vState = (await frame.locator('[data-testid=state]').last().textContent()).trim();
  const savedRows = await frame.locator('table.rows td.st-saved').count();
  const ids = await frame.locator('table.rows td.st-saved b').allTextContents();
  await page.screenshot({ path: `${OUT}/06-vehicles-saved.png` });

  // ---- جدولة التقرير ----
  await frame.fill('#q', 'جدول تقرير اسبوعي كل احد الساعة 8 الصبح على الايميل');
  await frame.press('#q', 'Enter');
  await frame.waitForSelector('form.sf');
  await frame.locator('form.sf button.primary').last().click();
  await frame.waitForSelector('[data-testid=next-run]');
  const nextRun = await frame.textContent('[data-testid=next-run]');
  await page.screenshot({ path: `${OUT}/07-schedule-preview.png` });
  await frame.locator('button.ok').last().click();
  await frame.waitForFunction(() => /رقم الجدول SC-/.test([...document.querySelectorAll('[data-testid=state]')].pop()?.textContent || ''));
  const sState = (await frame.locator('[data-testid=state]').last().textContent()).trim();
  await page.screenshot({ path: `${OUT}/08-schedule-saved.png` });

  // ---- البوابة: المركبات الجديدة ظاهرة بمصدر «مفتاح» ----
  await page.goto(PORTAL + '/vehicles');
  const visible = await page.locator('tr[data-plate] .pill.brand').count();
  await page.screenshot({ path: `${OUT}/09-portal-vehicles.png`, fullPage: false });
  await browser.close();
  console.log(JSON.stringify({ vehicles: { template: dl.suggestedFilename(), invalidBeforeFix: invalidBefore, stateBeforeConfirm: before.trim(), finalState: vState, savedRows, syarahVehicleIds: ids, portalRowsFromMiftah: visible }, schedule: { nextRun: nextRun.trim(), state: sState }, pageErrors: errors }, null, 2));
  if (errors.length || savedRows < 1 || !/SC-/.test(sState)) process.exit(1);
})().catch(e => { console.error(e); process.exit(1); });
