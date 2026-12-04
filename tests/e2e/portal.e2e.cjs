// الملاحظات الأربع في المتصفح: قائمة الخدمات ← خدمة ← الانتقال لخدمة أخرى يزيل السابقة ← تقرير مركبة برقم اللوحة ← حظر محطة ← إضافة سائق ← تقرير الكيلومتر (الأعلى بالأصفر)
const { chromium } = require('playwright');
const PORTAL = process.env.PORTAL || 'http://127.0.0.1:5081';
const OUT = process.env.OUT || require("path").join(__dirname, "out", "portal");
(async () => {
  require('fs').mkdirSync(OUT, { recursive: true });
  const browser = await chromium.launch();
  const page = await browser.newPage({ viewport: { width: 1360, height: 1000 }, deviceScaleFactor: 1, locale: 'ar-SA' });
  const errors = []; page.on('pageerror', e => errors.push(e.message)); page.on('console', m => { if (m.type() === 'error') errors.push(m.text()); });
  await page.goto(PORTAL + '/login?next=bot'); await page.fill('#u', 'U-1001'); await page.fill('#p', 'Syarah@2026');
  await Promise.all([page.waitForNavigation(), page.click('form button.primary[type=submit]')]);
  const frame = await (await page.waitForSelector('iframe')).contentFrame();
  await frame.waitForSelector('.svcmenu');
  await page.screenshot({ path: `${OUT}/1-menu.png` });
  const out = {};
  // من القائمة: المركبات ← السائقين
  await frame.click('.svcmenu details:nth-of-type(1) summary');
  await frame.click('[data-go=fleet]');
  await frame.waitForSelector('table.ptab');
  out.fleetRows = await frame.locator('table.ptab tbody tr').count();
  // نذهب لإضافة مركبات ثم للتقرير مباشرة: يجب أن تختفي بطاقة المركبات
  await frame.click('#menu');
  await frame.click('[data-go-act=vehicles]');
  await frame.waitForSelector('form.up');
  await frame.fill('#q', 'كم استهلاك السيارة ن ه و 2268 الشهر الماضي');
  await frame.press('#q', 'Enter');
  await frame.waitForSelector('[data-testid=vehicle]');
  out.afterSwitch = { importFormStillThere: await frame.locator('form.up').count(), cards: await frame.locator('.msg.bot').count(), title: await frame.textContent('.msg.bot h3') };
  await page.screenshot({ path: `${OUT}/2-vehicle-report.png` });
  // حظر محطة
  await frame.click('#menu');
  await frame.click('.svcmenu .mg.one [data-go=stations_ban]');
  await frame.waitForSelector('table.ptab');
  await frame.locator('table.ptab tr:has(button.ra[data-a=ban])').first().locator('button.ra').click();
  await frame.fill('tr.fixrow input[name=reason]', 'تجربة من مفتاح');
  await frame.click('tr.fixrow button.primary');
  await frame.waitForSelector('button.ok');
  await page.screenshot({ path: `${OUT}/3-ban-preview.png` });
  await frame.click('button.ok');
  await frame.waitForFunction(() => /حُظرت/.test(document.body.textContent));
  out.ban = (await frame.locator('[data-testid=state]').last().textContent()).trim();
  // السائقين: إضافة
  await frame.fill('#q', 'السائقين'); await frame.press('#q', 'Enter');
  await frame.waitForSelector('button.fa[data-a=add_driver]');
  out.driversSwitchCleared = await frame.locator('button.ra').count() === 0;
  await frame.click('button.fa[data-a=add_driver]');
  await frame.fill('.af [name=name]', 'سائق تجربة مفتاح'); await frame.fill('.af [name=phone]', '05' + String(Date.now()).slice(-8));
  await frame.click('.af button.primary');
  await frame.waitForSelector('button.ok');
  await frame.click('button.ok');
  await frame.waitForFunction(() => /أُضيف السائق/.test(document.body.textContent));
  out.driver = (await frame.locator('[data-testid=state]').last().textContent()).trim();
  await page.screenshot({ path: `${OUT}/4-driver-done.png` });
  // تقرير الكيلومتر بالكتابة
  await frame.fill('#q', 'تقرير الكيلومتر الشهر الماضي'); await frame.press('#q', 'Enter');
  await frame.waitForSelector('tr.hot');
  out.odometerHot = await frame.locator('tr.hot').count();
  await page.screenshot({ path: `${OUT}/5-odometer.png` });
  await browser.close();
  console.log(JSON.stringify({ ...out, errors }, null, 2));
})().catch(e => { console.error(e); process.exit(1); });
