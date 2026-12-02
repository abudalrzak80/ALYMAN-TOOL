# ALYMAN TOOL

<div dir="rtl">

محطة فني السوفتوير لمحل **اليمان للاتصالات**: فحص الكمبيوتر وإصلاحه، وتعاريف الجوالات وأوضاع الفلاش، وسجل الزبائن.

## التشغيل

نزّل **`dist/ALYMAN.cmd`** وشغّله بدبل كليك. الملف لحاله هو الأداة كاملة، وبيطلب صلاحية المدير.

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

## Build & test (English)

```
python tools/build.py          # src/ -> dist/ALYMAN.cmd, dist/ALYMAN.ps1 (reproducible bytes)
python tools/check.py          # static checks + "dist is current"
pwsh -c "Invoke-Pester tests"  # Windows: syntax on 5.1/7 + unit tests
pwsh -File tests/smoke.ps1     # Windows, admin: start the real tool, exercise its API
```
