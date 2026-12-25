# محاسبةُ الليرة (#12) — الخطةُ النهائيةُ

> **هذه وثيقةُ خطةٍ لا تنفيذٍ.** قراراتُ المالكِ مُضمَّنةٌ فيها (ق١ = أ، ق٢ = أ، 2026-12-25)،
> ولا يُلمَسُ كودٌ قبلَ كلمةِ «نفّذ». التنفيذُ على فرعٍ مستقلٍّ خارجَ
> `dev/engineering-mandate-20261218`، والمدى المقدَّرُ **٧–٩ أيامِ عملٍ**، وترتيبُهُ بعدَ
> `Speed` و`Barcode` (الاثنانِ منشورانِ ومقيسانِ 2026-12-25)، وبعدهُ #15 ثم #4.

---

## ١) القراراتُ المُلزِمةُ كما قالَ المالكُ

| # | القرارُ | ما يُلزِمُ الشيفرةَ |
|---|---|---|
| ق١ | **(أ) عمودٌ واحدٌ + الليرةُ تُحسبُ عندَ القراءةِ** | `Product.SellPrice` يبقى الدولارَ، ويُضافُ `PriceManualOverride`. `PriceSyp` **لا يُخزَّنُ** بل يُحسبُ عندَ القراءةِ. تعديلُ المُشغِّلِ للسعرِ الليرِيِّ ⇒ يُحسبُ دولارٌ ويُرفَعُ الوسمُ، فلا يبقى رقمٌ ليرِيُّ يتيمٌ فوقَ سعرِ صرفٍ تالٍ |
| ق٢ | **(أ) أُبقِ المتوسطَ المرجَّحَ** | لا تغييرَ في خوارزميةِ `AccountingService.CalculateWeightedAverageCost`. ما يتغيَّرُ: تجميدُ `ExchangeRate` و`PriceSyp` على **سطرِ** المستندِ (شراءً وفاتورةً) كي يدخلَ المتوسطَ رقمٌ بعملةٍ واحدةٍ لا رقمانِ |

---

## ٢) ما هو قائمٌ اليومَ (مقيسٌ من الشيفرةِ، لا من المذكراتِ)

- `Helpers/GoodsPricing.cs`: `Default = "USD"`، و`Effective()` (لا عملةً محفوظةً = ليرةٌ قديمةٌ)،
  و`EnsurePricable()` (دولارٌ أو ليرةٌ فقط)، و`ResolveDocumentCurrency()` (عملةٌ واحدةٌ لكلِّ
  مستندٍ وإلّا رفضٌ مسمّى)، و`ToBase()`، و`ConvertPrice(price, from, to, rate)` الذي
  **يرفضُ** `rate <= 0`. لا وجودَ لـ`ShelfPriceLira`.
- `Models/Product.cs:27,28,32`: `CostPrice`، `SellPrice`، `PriceCurrency` — **لا**
  `PriceManualOverride`. البطاقةُ تخدُمُ بعملتِها لا بسعرَينِ.
- `Models/SalesInvoice.cs`: الرأسُ يحملُ `Currency:35`، `ExchangeRate:39`، `TotalBase:42`،
  `SettlementCurrency/Rate/Amount:46-48`؛ و`SalesInvoiceItem:81-95` يحملُ `Quantity`،
  `UnitPrice`، `LineTotal` فقط — **لا عملةَ ولا سعرَ صرفٍ ولا لقطةَ ليرةٍ للسطرِ**.
  و`Models/PurchaseInvoice.cs:29,32,35` نفسُ الشكلِ لسطرِ الشراءِ.
- `Services/AccountingService.cs:457` المتوسطُ المرجَّحُ، و`:468 ApplyReceiptCost(product, inQty, unitCost)`،
  و`:492 ApplyRemovalCost(...)`؛ والمتصلانِ `Services/PurchaseInvoiceService.cs:189,429` و
  `Services/PurchaseService.cs:142,219` يمرّرانِ **رقماً بلا عملةٍ** — فمتوسطُ بطاقتٍ ليرِيَّةِ
  التكلفةِ القديمةِ مع سطرٍ شرائيٍّ دولارِيٍّ يُجمَعُ اليومَ بلا تسويةٍ.
- `Services/StockService.cs:470-509`: قيمةُ الرفِّ تُجمَعُ لكلِّ عملةٍ على حدةٍ، والمختلطُ
  يُرَدُّ إلى ليرةٍ بـ`ClosingRateAsync` (`:547`)، وبلا سعرٍ لا رقمَ يُدَّعى.
- `Models/AccountingEntities.cs:120 ExchangeRate` — سجلٌّ بالتاريخِ (`EffectiveDate`) لا رقمٌ
  وحيدٌ؛ و`Data/DatabaseUpgrader.cs:2191-2209` بابُ `Accounting:GoodsUsdCutoverEnabled` +
  `GoodsUsdCutoverRate` مع شرطِ `WHERE PriceCurrency IS NULL` (لا مزدوجَ للتحويلِ).
- `frontend/src/services/money.ts`: `PRICE_CURRENCIES = ['USD','SYP']`، و`priced()`،
  و`lira()`، و`dualValue()`، و`useLatestRate()`.
- `Services/SettingsCatalog.cs`: **لا مفاتيحَ بضاعةٍ فيه إطلاقاً** (بلا `grep` نتيجةٍ)، فأيُّ
  مفتاحٍ جديدٍ يجبُ أن يُولَدَ هناك لا في `appsettings`.
- البواباتُ القائمةُ: `tests/ISPSystem.Tests/MoneyContractTests.cs` و
  `MultiCurrencyAccountingTests.cs`.

**خلاصةُ الفجوةِ أربعٌ، لا أكثرُ:** (١) لقطةُ السطرِ، (٢) وسمُ اليدِ على البطاقةِ،
(٣) دالةُ سعرِ الرفِّ الليرِيِّ، (٤) مفتاحُ السلوكِ في `SettingsCatalog`.

---

## ٣) النموذجُ المستهدَفُ (جملةٌ واحدةٌ لكلِّ طبقةٍ)

- **البطاقةُ**: `SellPrice` + `PriceCurrency` مالِكُ القرارِ، و`PriceSyp = ConvertPrice(SellPrice, PriceCurrency, SYP, سعرُ اليومِ)` **محسوبٌ عندَ القراءةِ** لا محفوظٌ.
- **السطرُ**: ما وقّعَهُ صاحبُهُ لا ما يوازيهِ اليومُ — `ExchangeRate` و`PriceSyp` مجمَّدانِ في `SalesInvoiceItem` و`PurchaseInvoiceItem`.
- **الرأسُ**: يبقى المجموعَ، ويُجمَّعُ على `TotalBase` كما هو الآنَ.
- **المخزونُ**: متوسطٌ مرجَّحٌ بعملةِ البطاقةِ الواحدةِ، وكلُّ سطرِ شراءٍ يُحوَّلُ إليها بسعرِهِ المجمَّدِ قبلَ الدخولِ في الوعاءِ.
- **التاريخُ**: لا يُعادُ تقييمُهُ أبداً. حركةٌ قُوِّمَت بسعرِ يومِها تبقى كذلكَ؛ تغييرُها كذبٌ على الميزانِ.

---

## ٤) المراحلُ وبواباتُها

| # | العملُ | الملفاتُ | بوابةُ القبولِ |
|---|---|---|---|
| ٠ | تثبيتُ خطِّ الأساسِ: فرعٌ من `093cb8d`+، وقياسُ `qa/run-tests.sh all` قبلَ أيِّ سطرٍ | — | أخضرُ، والأرقامُ مسجَّلةٌ في سجلِّ الجولةِ |
| ١ | الترقيةُ: `SalesInvoiceItem(ExchangeRate DECIMAL(18,4) NULL, PriceSyp DECIMAL(18,2) NULL)`، `PurchaseInvoiceItem(…)`، `Product(PriceManualOverride TINYINT(1) NULL)` — كلها `nullable`، والقديمُ لا يُمَسُّ | `Data/DatabaseUpgrader.cs` | اختبارُ ترقيةٍ على نسخةٍ مُلقاةٍ: أعمدةٌ تظهرُ، وصفٌّ قديمٌ يبقى رقمُهُ كما كانَ |
| ٢ | `GoodsPricing.ShelfPriceLira(product, rate)` + `PriceSyp` في DTOs القراءةِ، بلا عمودٍ مخزونٍ | `Helpers/GoodsPricing.cs`, `DTOs/*Product*` | عقدُ قراءَةٍ: سعرُ صرفٍ مختلفٌ ⇒ ليرةٌ مختلفةٌ، ودولارٌ ثابتٌ |
| ٣ | يدُ المُشغِّلِ: تعديلٌ ليرِيُّ ⇒ `SellPrice` يُحسبُ عكسياً + `PriceManualOverride = true`؛ وبلا يدٍ يبقى المحسوبُ | `Controllers/*Products*`, `Services/ProductService` (أو ما يقومُ مقامَهُ) | اختبارٌ: تعديلٌ ليرِيٌّ واحدٌ لا يتركُ رقمَينِ متضادَّينِ |
| ٤ | تجميدُ السطرِ وقتَ الكتابةِ: الشراءُ والفاتورةُ يسجّلانِ `ExchangeRate` و`PriceSyp` لكلِّ سطرٍ من سعرِ المستندِ نفسِهِ | `Services/PurchaseInvoiceService.cs`, `Services/SalesInvoiceService`/مسالكُ الفاتورةِ | فاتورةٌ تُخزَّنُ ثم تُقرَأُ بعدَ تغييرِ سعرِ اليومِ ⇒ السطرُ لم يتحرَّكْ |
| ٥ | المتوسطُ بعملةٍ واحدةٍ: تحويلُ `line.UnitCost` إلى عملةِ البطاقةِ بسعرِها المجمَّدِ قبلَ `ApplyReceiptCost`، ومثلُهُ `ApplyRemovalCost` عندَ الحذفِ | `Services/AccountingService.cs:468,492` + المتصلانِ في §٢ | اختبارُ خلطٍ: بطاقةٌ ليرِيَّةٌ + شراءٌ دولارِيٌّ ⇒ تكلفةٌ ليرِيَّةٌ صحيحةٌ، والوسمانِ لا يخلطُانِ |
| ٦ | مفتاحُ السلوكِ `goods_auto_update_on_rate_change` في `SettingsCatalog` (افتراضياً **مطفأٌ**: تغييرُ سعرِ اليومِ لا يعيدُ تقييمَ رفٍّ) + شاشةُ الإعداداتِ | `Services/SettingsCatalog.cs`, واجهةُ الإعداداتِ | حارسُ قائمةِ المفاتيحِ + لا مسارَ كتابةٍ يلمسُ `Products` عندَ تسجيلِ سعرٍ |
| ٧ | الواجهةُ: عرضٌ مزدوجٌ في البطاقةِ والفاتورةِ والشراءِ (`dualValue`)، وشارةُ «سعرٌ يدويٌّ» عندَ `PriceManualOverride` | `frontend/src/pages/{Materials,SalesInvoices,Purchases}*`, `money.ts` | اختبارُ `*.test.tsx` لكلِّ شاشةٍ + بناءٌ محليٌّ مطابقُ الأسماءِ |
| ٨ | العُقدُ النهائيةُ: حارسُ عقدٍ نصيٌّ يمنعُ `SaveChanges` أن يكتبَ `PriceSyp` للبطاقةِ، وبوابةٌ كاملةٌ، وتوثيقُ `CHANGELOG.md` و`API.md` و`DATABASE.md` | `tests/ISPSystem.Tests/*Guard*` | `qa/run-tests.sh all` أخضرُ + تقريرُ أرقامٍ لا وصفٍ |

**لا نشرَ في أيِّ مرحلةٍ.** النافذةُ تُخطَّطُ بعدَ المرحلةِ ٨ وتحتاجُ تصريحاً ظاهراً جديداً يسمِّي `shamstc-vps`، مع نسخةِ قاعدةٍ ووسمَي تراجعٍ و`dist` كما جرتِ العادةُ.

---

## ٥) ما لن يُفعَلَ (بالتصريحِ، كي لا يُعادَ عرضُهُ)

- لا `SellPriceSyp` محفوظاً على البطاقةِ (قرارُ ق١ — الحسابُ عندَ القراءةِ).
- لا FIFO ولا تكلفةٌ قياسيةٌ بديلاً (قرارُ ق٢ — المتوسطُ المرجَّحُ يبقى).
- لا إعادةُ تقييمٍ لحركاتٍ وفواتيرَ سابقةٍ، ولا وسمُ صفوفِ `PriceCurrency` القديمةِ دولاراً (يُضاعفُ الأسعارَ بصمتٍ — مكتوبٌ في `Data/DatabaseUpgrader.cs`).
- لا مسَّ لـ`SettlementService.cs:356-359` ولا `CustodySettlementSupersessionTests` ولا `TowerTelemetryWorker` ولا `SubscriberCpe.SignalLevel` ولا `SCHEDULING_ENABLED` — قائمةُ المحظوراتِ باقيةٌ كما هي.
- لا MikroTik ولا RADIUS ولا إعادةُ تشغيلٍ لأيِّ وعاءٍ في أيِّ مرحلةٍ.

## ٦) التراجعُ

الترقيةُ كلها أعمدةٌ `nullable`، فالتراجعُ الشيفريُّ = `git revert` للالتزاماتِ، وقاعدةُ البياناتِ
لا تحتاجُ شيئاً: عمودٌ مهجورٌ nullable لا يقرؤُهُ أحدٌ ولا يكسرُ تطبيقاً قديماً. ولا migration
عكسِيَّ يُسقطُ عموداً — إسقاطُ عمودٍ في الإنتاجِ يُعيدُ سؤالَ «ماذا كانَ فيها؟» بلا جوابٍ.
