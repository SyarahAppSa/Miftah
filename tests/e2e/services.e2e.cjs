// خدمات مفتاح الخمس في متصفح حقيقي: القائمة (5 أزرار فقط) ← إضافة مركبات ← كتابة تقرير مركبة (تختفي صفحة الإضافة) ←
// إضافة سائق (معاينة ← اعتماد ← رقم السائق) ← تعديل الرصيد (معاينة ← اعتماد ← رقم الحركة) ← طلب خارج الخدمات يوضح المتاح.
// التشغيل: PORTAL=http://127.0.0.1:5081 OUT=docs/evidence node tests/e2e/services.e2e.cjs
const { chromium } = require('playwright');
const PORTAL = process.env.PORTAL || 'http://127.0.0.1:5081';
const OUT = process.env.OUT || 'docs/evidence';
(async () => {
  require('fs').mkdirSync(OUT, { recursive: true });
  const browser = await chromium.launch();
  const page = await browser.newPage({ viewport: { width: 1360, height: 1000 }, locale: 'ar-SA' });
  const errors = []; page.on('pageerror', e => errors.push(e.message)); page.on('console', m => { if (m.type() === 'error' && !/status of 422/.test(m.text())) errors.push(m.text()); }); // 422 = رفض الجوال الخاطئ المقصود في الاختبار
  await page.goto(PORTAL + '/login?next=bot'); await page.fill('#u', 'U-1001'); await page.fill('#p', 'Syarah@2026');
  await Promise.all([page.waitForNavigation(), page.click('form button.primary[type=submit]')]);
  const f = await (await page.waitForSelector('iframe')).contentFrame();
  await f.waitForSelector('.quick.five');
  const out = { menu: await f.locator('.quick.five button').allTextContents() };
  await page.screenshot({ path: `${OUT}/s1-five-services.png` });

  // إضافة مركبات ثم كتابة تقرير مركبة: تختفي صفحة الإضافة
  await f.click('[data-go-act=vehicles]');
  await f.waitForSelector('form.up');
  await f.fill('#q', 'كم استهلاك السيارة ن ه و 2268 الشهر الماضي'); await f.press('#q', 'Enter');
  await f.waitForSelector('[data-testid=vehicle]');
  out.vehicleReport = { title: await f.textContent('.msg.bot h3'), importFormStillThere: await f.locator('form.up').count() };
  await page.screenshot({ path: `${OUT}/s2-vehicle-report.png` });

  // إضافة سائق
  await f.click('#menu'); await f.click('[data-go-act=driver]');
  await f.waitForSelector('form.df');
  out.driverSwitchCleared = await f.locator('[data-testid=vehicle]').count() === 0;
  await f.fill('form.df [name=name]', 'سائق تجربة مفتاح'); await f.fill('form.df [name=phone]', '05' + String(Date.now()).slice(-8));
  await f.fill('form.df [name=phone]', '123'); await f.click('form.df button.primary');
  await f.waitForSelector('.err-line:not([hidden])');
  out.badPhone = (await f.textContent('.err-line')).trim();
  await f.fill('form.df [name=phone]', '05' + String(Date.now()).slice(-8)); await f.click('form.df button.primary');
  await f.waitForSelector('button.ok');
  await page.screenshot({ path: `${OUT}/s3-driver-preview.png` });
  await f.click('button.ok');
  await f.waitForFunction(() => /أُضيف السائق/.test(document.body.textContent));
  out.driver = (await f.locator('[data-testid=state]').last().textContent()).trim();
  await page.screenshot({ path: `${OUT}/s4-driver-done.png` });

  // تعديل الرصيد
  await f.click('#menu'); await f.click('[data-go-act=transfer]');
  await f.waitForSelector('form.tf');
  await f.fill('form.tf [name=amount]', '100'); await f.click('form.tf button.primary');
  await f.waitForSelector('button.ok');
  await page.screenshot({ path: `${OUT}/s5-transfer-preview.png` });
  await f.click('button.ok');
  await f.waitForFunction(() => /رقم الحركة|رقم العملية/.test(document.body.textContent));
  out.transfer = (await f.locator('[data-testid=state]').last().textContent()).trim();

  // خارج الخدمات الخمس
  await f.fill('#q', 'ابغى احظر محطة'); await f.press('#q', 'Enter');
  await f.waitForFunction(() => /خمس خدمات/.test(document.body.textContent));
  out.outOfScope = (await f.locator('.msg.bot p').last().textContent()).trim();
  await page.screenshot({ path: `${OUT}/s6-out-of-scope.png` });
  await browser.close();
  console.log(JSON.stringify({ ...out, errors }, null, 2));
  if (errors.length) process.exit(1);
})().catch(e => { console.error(e); process.exit(1); });
