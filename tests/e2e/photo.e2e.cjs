// إضافة مركبة من صورة الاستمارة في متصفح حقيقي: صورة ← قراءة ← تعبئة النموذج ← تكميل الناقص ← معاينة ← اعتماد ← محفوظة.
// الصورة اصطناعية (بدون بيانات مالك). مع Ai__Fake=true يعيد المزود الوهمي قيم استمارة ثابتة؛ مع مفتاح حقيقي تُقرأ الصورة فعلًا.
// التشغيل: PORTAL=http://127.0.0.1:5081 MIFTAH=http://127.0.0.1:5080 OUT=docs/evidence node tests/e2e/photo.e2e.cjs
const { chromium } = require('playwright');
const path = require('path'), os = require('os');
const PORTAL = process.env.PORTAL || 'http://127.0.0.1:5081';
const OUT = process.env.OUT || 'docs/evidence';
const suffix = String(Date.now()).slice(-4);

(async () => {
  const browser = await chromium.launch();
  // صورة استمارة اصطناعية
  const img = path.join(os.tmpdir(), `istimara-${suffix}.png`);
  const mk = await browser.newPage({ viewport: { width: 640, height: 400 } });
  await mk.setContent(`<body style="margin:0;font:18px sans-serif;background:#eef3ee;direction:rtl"><div style="margin:20px;padding:20px;border:2px solid #3a7;border-radius:12px;background:#fff">
    <h3 style="margin:0 0 12px">رخصة سير — نموذج اختبار</h3><p>رقم الهيكل: JTMHX09J4F5059087</p><p>رقم اللوحة: ح ك ص 1755</p>
    <p>نوع التسجيل: خصوصي · الماركة: تويوتا · الطراز: جي اكس ار</p><p>سنة الصنع: 2015 · اللون: أبيض</p></div></body>`);
  await mk.screenshot({ path: img }); await mk.close();

  const page = await browser.newPage({ ignoreHTTPSErrors: !!process.env.INSECURE, viewport: { width: 1360, height: 1000 }, deviceScaleFactor: 2, locale: 'ar-SA' });
  const errors = []; page.on('pageerror', e => errors.push(e.message));
  await page.goto(PORTAL + '/login'); await page.fill('#u', 'U-1001'); await page.fill('#p', 'Syarah@2026');
  await Promise.all([page.waitForNavigation(), page.click('form button.primary[type=submit]')]);
  await page.click('#mft-btn');
  const frame = await (await page.waitForSelector('#mft-panel iframe')).contentFrame();
  await frame.waitForSelector('.quick button');
  await frame.click('.quick button[data-go-act=vehicles]');
  await frame.waitForSelector('.seg button[data-m=p]');
  await frame.click('.seg button[data-m=p]');
  await frame.setInputFiles('form.pho input[type=file]', img);
  await page.screenshot({ path: `${OUT}/10a-photo-upload.png` });
  await frame.click('form.pho button.primary');
  const row = frame.locator('fieldset.mrow.from-photo').first();
  await row.waitFor();
  await frame.waitForFunction(() => document.querySelector('fieldset.from-photo [data-f=model]')?.value, null, { timeout: 15000 });
  const read = {
    vin: await row.locator('[data-f=vin]').inputValue(), plate: await row.locator('[data-f=plateNumber]').inputValue(),
    letters: [await row.locator('[data-f=l1]').inputValue(), await row.locator('[data-f=l2]').inputValue(), await row.locator('[data-f=l3]').inputValue()].join(' '),
    type: await row.locator('[data-f=vehicleType]').inputValue(), manufacturer: await row.locator('[data-f=manufacturer]').inputValue(),
    model: await row.locator('[data-f=model]').inputValue(), year: await row.locator('[data-f=year]').inputValue(), color: await row.locator('[data-f=color]').inputValue(),
  };
  await page.screenshot({ path: `${OUT}/10b-photo-read.png` });
  // العميل يكمل الناقص؛ ولأن القراءة الوهمية ثابتة نغيّر الهيكل واللوحة حتى لا تتكرر بين التشغيلات
  if (await row.locator('[data-f=branch]').count()) await row.locator('[data-f=branch]').selectOption('B-11');
  await row.locator('[data-f=code]').fill('PH-' + suffix);
  await row.locator('[data-f=vin]').fill(('PHT' + suffix + '0000000000000').slice(0, 17));
  await row.locator('[data-f=plateNumber]').fill(suffix);
  await row.locator('[data-f=fuel]').selectOption('gasoline91');
  await row.locator('[data-f=consumption]').selectOption('group');
  await frame.click('form.man button.primary');
  await frame.waitForSelector('table.rows');
  const validBefore = await frame.locator('table.rows td.st-valid').count();
  await page.screenshot({ path: `${OUT}/10c-photo-preview.png` });
  await frame.locator('button.go').last().click();
  await frame.waitForFunction(() => { const s = [...document.querySelectorAll('[data-testid=state]')].pop(); return s && /محفوظة|اكتملت جزئيًا|متعثرة/.test(s.textContent); }, null, { timeout: 30000 });
  const state = (await frame.locator('[data-testid=state]').last().textContent()).trim();
  const saved = await frame.locator('table.rows td.st-saved').count();
  await page.screenshot({ path: `${OUT}/10d-photo-saved.png` });
  await page.goto(PORTAL + '/vehicles');
  const inPortal = await page.locator(`tr[data-plate]:has-text("${suffix}")`).count();
  await browser.close();
  console.log(JSON.stringify({ read, validBefore, state, saved, inPortal, pageErrors: errors }, null, 2));
  if (errors.length || saved !== 1 || !read.vin || !read.model) process.exit(1);
})().catch(e => { console.error(e); process.exit(1); });
