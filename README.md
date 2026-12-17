# ALYMAN TOOL

<div dir="rtl">

محطة فني السوفتوير لمحل **اليمان للاتصالات**: فحص الكمبيوتر وإصلاحه، وتعاريف الجوالات وأوضاع الفلاش، وسجل الزبائن.

## النسخة 11 (الجديدة)

نزّل **`ALYMAN.exe`** من صفحة **Releases** بالمستودع وشغّله بدبل كليك. ملف واحد، ما بيحتاج تثبيت، وبيطلب صلاحية المدير.

- **المتطلبات:** ويندوز 10 أو 11 (64 بت)، ومكوّن **Microsoft Edge WebView2** (موجود أصلاً بالويندوز المحدّث).
- **المجلدات جنب البرنامج** (بتنعمل لحالها عند الحاجة):

| المجلد | شو فيه |
|---|---|
| `Tools\platform-tools\` | `adb.exe` و `fastboot.exe`: **البرنامج بينزّلهم لحاله** من موقع Google الرسمي (بفحص البصمة والتوقيع)، وبيحدّثهم كل أسبوع |
| `Drivers\MediaTek\` و `Drivers\Qualcomm\` و `Drivers\Unisoc-SPD\` | ملفات تعريف `.inf` لتثبيتها من صفحة «صحّة التعاريف» |
| `Drivers\Vault\_Inbox\` | حط هون مجلد تعريف أو ملف `zip` واكبس «استورد» ← بينتقل لـ **خزنة اليمان** مختوم ببصمة كل ملف |
| `DriverBackup\` | النسخ الاحتياطية للتعاريف |
| `kit.json` | موجود بس بحقيبة النقل: من أي كمبيوتر إجت وشو فيها |
| `Screenshots\` | لقطات شاشة الجوالات |
| `Reports\` | تقارير الزبائن |
| `logs\` | سجل الأعطال، آخر 14 يوم (محلي، ما بينبعت لأي مكان) |

### الصفحات
1. **الأجهزة الموصولة:** مباشر، مع اسم الجوال الحقيقي، تنبيه صوتي لما الجوال يدخل وضع تفليش (`BROM` / `EDL` / `Download`…)، و**إصلاح تلقائي عند التوصيل**.
2. **بطاقة الجوال:** معلومات الجوال عبر `ADB` و `Fastboot`، لقطة شاشة، إعادة تشغيل للأوضاع، أمر `shell`، وتقرير للزبون للطباعة.
3. **صحّة التعاريف:** فحص 10 عائلات، تثبيت الناقص، نسخ احتياطي واسترجاع، **تجهيز تعاريف كل أوضاع الجوال** مسبقاً، **خزنة اليمان** للتعاريف النادرة وتعاريف أدوات التفليش، و**منظّف التعاريف المتضاربة** (معطوبة، قديمة مكرّرة، أجهزة شبح)، و**نقل المحل لكمبيوتر جديد**: حقيبة على فلاشة فيها كل شي، و«ركّب المحل» بضغطة على الكمبيوتر الجديد.
4. **الكمبيوتر:** العتاد، **تعاريف الكمبيوتر كاملة** (فحص كل التعاريف من ويندوز أبديت، تثبيت المحدد مع نقطة استعادة ونسخة احتياطية، وروابط الشركات الرسمية)، صحّة الأقراص، **جاهزية ويندوز للتفليش**، الأجهزة بعلامة صفراء مع اسم الشركة المصنّعة والحل و**إصلاح تلقائي**، قائمة **الأجهزة يلي ما لقيلها تعريف** (نسخ المعرّف بضغطة)، و 7 أدوات إصلاح.
5. **إصلاح MTP الجذري** و**ربط تعريف** بضغطة: من صفحة الكمبيوتر.
6. **حول البرنامج:** رقم النسخة، حالة التحديث مع زر «افحص الآن»، ومجلد سجل الأعطال.

### التحديث الصامت
البرنامج بيفحص التحديثات لحاله (عند الفتح وكل 6 ساعات)، بينزّل النسخة الجديدة بالخلفية، بيتأكد من **التوقيع الرقمي** و **SHA-256**، وبيبدّل الملف. بالفتحة الجاية بيشتغل الجديد.

**الأمان:** النسخة القديمة بتضل محفوظة (`ALYMAN.exe.old`) لحد ما الجديدة تفتح واجهتها. إذا الجديدة ما فتحت مرتين، البرنامج بيرجع القديمة لحاله وبيمنع تنزيل النسخة الخربانة (`ALYMAN.exe.skip`). وكل شي بينكتب بسجل `logs\alyman-YYYY-MM-DD.log`.

**الإعداد لمرة وحدة:**
1. اعمل مستودع **عام** فاضي اسمه مثلاً `alyman-updates` (للتنزيلات بس، ما فيه كود).
2. شغّل على كمبيوترك: `ALYMAN.exe --new-update-key` ← بيطلع ملفين جنب البرنامج.
3. بمستودع `ALYMAN-TOOL` ← Settings ← Secrets and variables ← Actions:
   - **Secret** `UPDATE_SIGNING_KEY` = محتوى `update-private-key.txt` (وبعدين **احذف الملف**).
   - **Secret** `UPDATES_REPO_TOKEN` = توكن Fine-grained بصلاحية **Contents: Read and write** على `alyman-updates` بس.
   - **Variable** `UPDATES_REPO` = `abudalrzak80/alyman-updates`
   - **Variable** `UPDATE_PUBLIC_KEY` = محتوى `update-public-key.txt`
4. Actions ← **Release** ← Run workflow ← اكتب الإصدار (مثلاً `v11.0.1`).

النسخ يلي بتنبنى **بعد** الإعداد هي يلي فيها التحديث الصامت.

**المفتاح الاحتياطي (مستحسن):** `ALYMAN.exe --new-backup-key` ← المفتاح العام بالمتغير `UPDATE_PUBLIC_KEY_BACKUP`، والسرّي على فلاشة بس. هيك إذا ضاع مفتاح التوقيع، التحديث ما بينقطع. التفاصيل وشو تعمل وقت المشكلة: [`docs/SECURITY.md`](docs/SECURITY.md).

## النسخة 10 (القديمة)

**`dist/ALYMAN.cmd`** بعدها موجودة وشغّالة، وفيها أدوات لسا ما انتقلت للنسخة 11.

## هيكلية المشروع

| المجلد | شو فيه |
|---|---|
| `src/launcher/` | أول سطور ملف `ALYMAN.cmd`، وهي اللي بتطلع المحرك وبتشغّله |
| `src/host/` | الخادم المحلي (`127.0.0.1` بس) والتخزين والنافذة |
| `src/engine/` | كل الإجراءات، كل مجال بملف لحاله (كمبيوتر، جوال، تعاريف، حماية…) |
| `src/ui/` | الواجهة: `index.html` و `styles.css` و `app.js` |
| `src/data/` | مرجع الأعطال (`faults.json`) |
| `src/manifest.txt` | ترتيب تجميع الأجزاء |
| `tools/` | البناء والفحص |
| `tests/` | الفحوصات على ويندوز |
| `dist/` | الناتج الجاهز، **لا تعدّل عليه بإيدك** |
| `next/` | **النسخة 11** بـ C# و .NET 10: `Alyman.Core` (المنطق) و `Alyman.Windows` (ويندوز) و `Alyman.App` (النافذة) والاختبارات |

## قواعد العمل

1. التعديل بيصير **بـ `src/` بس**، وبعدين:
   ```
   python tools/build.py
   python tools/check.py
   ```
2. `check.py` لازم يقول **`CHECK PASSED`** قبل أي حفظ.
3. كل رفع على GitHub بيشغّل فحص تلقائي على **ويندوز حقيقي** (PowerShell 5.1 و 7)، وبيشغّل الأداة نفسها وبيجرّب الـ API تبعها. **ما في نسخة بتطلع إذا فشل الفحص.**
4. الملفات بـ `src/` لازم تكون **UTF-8 بدون BOM** ونهاية سطورها **LF**. البناء بيحوّلها لصيغة ويندوز لحاله.

</div>

## ترخيص بيانات خارجية
أسماء الشركات والأجهزة من قائمة [usb.ids](http://www.linux-usb.org/usb.ids) (BSD-3-Clause). التفاصيل بـ [`docs/THIRD-PARTY-NOTICES.md`](docs/THIRD-PARTY-NOTICES.md).

## Build & test (English)

Version 11 (`next/`, .NET 10 SDK):

```
dotnet build next/Alyman.sln -c Release          # warnings are errors
dotnet test  next/Alyman.sln -c Release          # Core tests anywhere; Windows tests on Windows
dotnet publish next/src/Alyman.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
```

A tag `v*` builds the exe on Windows CI and attaches it to a GitHub Release.

Version 10:

```
python tools/build.py          # src/ -> dist/ALYMAN.cmd, dist/ALYMAN.ps1 (reproducible bytes)
python tools/check.py          # static checks + "dist is current"
pwsh -c "Invoke-Pester tests"  # Windows: syntax on 5.1/7 + unit tests
pwsh -File tests/smoke.ps1     # Windows, admin: start the real tool, exercise its API
```
