# مفتاح للشركات — «مفتاح | اسم الشركة»

مساعد داخل **بوابة شركات سيارة آب** يخدم عملاء سيارة آب الحاليين: يستخرج كشف الحساب، ويجهّز تقارير الاستهلاك فورية أو مجدولة، ويعطي تقرير مركبة واحدة برقم لوحتها، ويضيف المركبات بنموذج Excel الرسمي من سيارة آب (حتى 200 مركبة) أو من صورة الاستمارة أو يدويًا، ويفتح باقي خدمات بوابة الشركات من قائمة «☰ الخدمات» (السائقين، حظر المحطات، الرحلات، الفواتير، تقارير الكيلومتر والوقود، الدعم…) مع ملفات Excel مرتبة بهوية سيارة آب — كل ذلك بصلاحيات المستخدم في سيارة آب وأرقامها هي.

منصة مستقلة عن «منصة مفتاح» السابقة: مستودع وقاعدة بيانات ونشر خاص بها. تستخدم نفس الخط (Readex Pro) ونفس ألوان سيارة آب.

| | |
|---|---|
| الخادم | C# / ASP.NET Core على .NET 10 LTS |
| قاعدة البيانات | PostgreSQL 16 (إعدادات الشركات، الطلبات، الجداول، حالة التنفيذ، سجل التدقيق) |
| الذكاء الاصطناعي | Claude و OpenAI من الخادم فقط، مزود واحد لكل طلب مع تحويل احتياطي |
| الواجهة | زر ونافذة داخل البوابة (`embed.js`) + بوابة أدمن (`/admin`) |

## التشغيل السريع

### محليًا للتطوير (بدون Docker)
يحتاج .NET 10 SDK و PostgreSQL محليًا (مستخدم `miftah` / `miftah`).

```bash
createdb -U miftah syarah_sandbox && createdb -U miftah miftah_biz
```

```bash
cd src/Syarah.Sandbox && ASPNETCORE_URLS=http://127.0.0.1:5081 Sandbox__MiftahUrl=http://127.0.0.1:5080 Sandbox__DevEndpoints=true dotnet run --no-launch-profile
```

```bash
cd src/MiftahBiz.Api && ASPNETCORE_URLS=http://127.0.0.1:5080 Syarah__BaseUrl=http://127.0.0.1:5081 Miftah__PortalOrigins=http://127.0.0.1:5081 Ai__Fake=true Miftah__DevEndpoints=true dotnet run --no-launch-profile
```

- البوابة (المحاكي): http://127.0.0.1:5081 — دخول تجريبي بكلمة المرور `Syarah@2026` (أزرار جاهزة في صفحة الدخول).
- مفتاح يفتح من زر «مفتاح | شركة …» أسفل البوابة.
- الأدمن: http://127.0.0.1:5080/admin (أزرار دخول تجريبية لأن `Miftah__DevEndpoints=true`).

### بيئة كاملة بـ Docker Compose (HTTPS)
```bash
cp .env.example .env
```
عدّل الأسرار في `.env` ثم:
```bash
docker compose up -d --build
```
مفتاح على https://localhost والبوابة على https://localhost:8443. التفاصيل والنشر والاسترجاع في [docs/RUNBOOK.md](docs/RUNBOOK.md).

### الاختبارات
```bash
dotnet test
```
40 اختبار قبول على PostgreSQL حقيقي (قاعدتان جديدتان لكل مجموعة)، واختبارات متصفح في `tests/e2e`. النتائج والأدلة في [docs/TEST_RESULTS.md](docs/TEST_RESULTS.md).

## البنية
```
src/MiftahBiz.Api/        خادم مفتاح للشركات
  Auth/                   جلسة من سيارة آب + التحقق من الصلاحيات والنطاق في كل طلب
  Syarah/                 عميل واجهة سيارة آب (Idempotency-Key + X-Acting-User)
  Assist/                 قواعد اللهجة السعودية ← النموذج عند الحاجة فقط ← تحقق الخادم
  Services/               الكشف، التقارير والجدولة، المركبات، خدمات البوابة (PortalCatalog)، ExcelKit، الرسائل، التوزيع
  Admin/                  التجربة، الطلبات، التكاملات، الطوارئ، التكلفة، التدقيق
  wwwroot/                embed.js · app/ (المحادثة) · admin.html
src/Syarah.Sandbox/       محاكي سيارة آب: بوابة الشركات + Corporate API v1 + حقن الأعطال
tests/MiftahBiz.Tests/    اختبارات القبول (العزل، الدقة، الإنجاز، التعافي، الخدمات)
tests/e2e/                اختبارات المتصفح (Playwright)
deploy/ ops/              Caddy (HTTPS)، تهيئة القاعدة، النسخ والاسترجاع
docs/                     التشغيل، عقد التكامل، المطلوب من سيارة آب، النتائج، قرار التوسع
```

## المستندات
- [docs/RUNBOOK.md](docs/RUNBOOK.md) — التشغيل، النشر، التراجع، النسخ والاسترجاع، الطوارئ
- [docs/SYARAH_INTEGRATION.md](docs/SYARAH_INTEGRATION.md) — لكل خدمة: الواجهة والحقول والصلاحية وإثبات الإنجاز، وما يلزم من فريق سيارة آب
- [docs/TEST_RESULTS.md](docs/TEST_RESULTS.md) — الأدلة: ما يعمل على تكامل حقيقي وما يعمل على محاكاة
- [docs/PILOT_DECISION.md](docs/PILOT_DECISION.md) — قرار التوسع: الدقة، الوقت الموفّر، التكلفة لكل شركة
