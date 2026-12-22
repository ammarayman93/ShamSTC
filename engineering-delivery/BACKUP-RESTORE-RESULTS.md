# النسخُ الاحتياطيُّ والاستعادةَ — البندُ ١١ من التكليفِ

لا نسخةَ حقيقيّةً حُذِفَتْ، ولا استعادةً على خادمٍ جَرَتْ، ولا رفعاً إلى مخزنٍ خارجيٍّ نُفِّذَ، ولا مفتاحَ فكِّ تشفيرٍ كُتِبَ في هذهِ الأوراقِ. ما جَرى: 125 بوابةً تصفُ ما يجبُ أن يفعلَهُ المسارُ، وأسماءُ اختباراتِها حقيقيةٌ كما مطبوغةٍ في trx.

## ٠) الحصيلةُ

| الصنفُ | الطبقةُ | النتيجةُ | الوقتُ |
|---|---|---|---|
| `BackupConfigBundleTests` | وحدةٌ | **6/6** | 0.2 ث |
| `BackupCryptoIntegrityTests` | وحدةٌ | **9/9** | 2.7 ث |
| `BackupDriveDestinationTests` | وحدةٌ | **29/29** | 0.1 ث |
| `BackupHealthTruthTests` | وحدةٌ | **7/7** | 0.5 ث |
| `BackupOffsiteHealthTests` | وحدةٌ | **5/5** | 0.5 ث |
| `BackupOffsiteProofTests` | وحدةٌ | **11/11** ← **19/19** بعدَ #278 | 0.0 ث |
| `BackupRestoreGuardTests` | وحدةٌ | **7/7** | 0.1 ث |
| `BackupRetentionNameTests` | وحدةٌ | **16/16** | 0.2 ث |
| `BackupTempResidueTests` | وحدةٌ | **10/10** | 0.1 ث |
| `BackupGeneratedColumnsTests` | قاعدةٌ | **13/13** | 28.4 ث |
| `BackupPlainLeakTests` | قاعدةٌ | **4/4** | 3.1 ث |
| **المجموعُ** | 108 وحدةٌ + 17 قاعدةٌ | **125/125، صفرُ فشلٍ، صفرُ تخطٍّ** (كانَ 117 قبلَ #278) | — |

السلَّمُ الكاملُ `backend` الذي يَخدِمُ هذهِ الحصيلةَ أُغلقَ على **1420/1420، صفرُ فشلٍ، صفرُ تخطٍّ** في 27 م 45 ث، مطبوعاً في `qa/logs/backend-all-20261222-041408.trx`.

الأمرُ والبيئةُ وسجلُّ كلٍّ منها في [TEST-RESULTS.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/engineering-delivery/TEST-RESULTS.md) §١ و§٢؛ لا حزمةَ هنا لها تشغيلٌ مستقلٌّ غيرُهُما.

## ١) الثغراتُ الأربعةُ التي أُغلِقَتْ بهذهِ الدورةِ

| الثغرةُ | ما كانت ستفعلُهُ | الحاجزُ الذي يُبقيها مغلقةً |
|---|---|---|
| عدّادُ الاحتفاظِ يقارنُ أنماطَ أسماءٍ قديمةٍ، بينما ملفاتُ المنتجِ بأسماءٍ فيه `GUID` | يحسبُ أنَّ لا نسخَ قديمةً، فلا يحذفُ شيئاً أبداً — قرصٌ يمتلئُ بصمتٍ | `ProductNames_AreRecognised` + `Lookalikes_AreRejected` + `PruneLocal_NeverTouchesNamesOutsideThePattern` |
| حارسُ الاستعادةِ يقرأُ رأسَ الملفِّ ويتوقّفُ عندَ أولِ `USE` | ملفٌّ يكتبُ `USE` في وسطِهِ ينقلُ الكتابةَ إلى قاعدةٍ أخرى بعدَ أن اجتازَ الفحصَ | `UseInTheMiddle_IsStillSeen` + `EveryDatabaseInTheFile_IsCollectedNotTheFirstOnly` + `MixedCurrentAndForeign_StillNamesTheForeignOne` |
| `rclone lsjson --files-only --md5` — رايةٌ لا تعرفُها `lsjson` أصلاً (rc=2 في 1.76.1)، والجوابُ الصحيحُ يكتبُ البصمةَ في `Hashes.md5` لا في `Md5` | كلُّ نسخةٍ تُعلَّمُ «غيرَ مرفوعةٍ» ولو كانتْ في Drive بحجمِها وبصمتِها — إنذارٌ كاذبٌ دائمٌ، و`/health/backup` أحمرَ من الفرعِ الذي لا يفشلُ | `MissingOrBlankHash_IsNotProof` و`EmptyOrUnreadableListing_IsRefused` (الحكمُ «غيرُ موثَّقٍ» لا «ناجحٌ») + `HashesObjectMd5_IsTheLiveShapeAndPasses` و`HashesWithoutMd5_FallsBackToTheLegacyField` و`BothFieldsPresent_HashesWinsAndMismatchIsNamed` (#278) |
| صحّةُ النسخِ تُحسبُ من وجودِ ملفٍ | «صحيٌّ» بينما newestُها صفرُ البايتِ أو نصٌّ صريحٌ غيرُ مشفَّرٍ | `ZeroSizeCopy_IsUnhealthyAndStillCarriesTheOffsiteState` و`EncryptionOnWithPlainNewest_IsDegradedNotHealthy` |

قياسُ حارسِ الاستعادةِ لا يُحاكي المنطقَ في ملفِّ الاختبارِ: `TargetsOf` تكتبُ ملفَّ SQL حقيقيّاً في مجلدٍ مؤقّتٍ ثم تعكسُ الدالةَ الخاصةَ `BackupService.DumpTargetDatabases` باستدعاءٍ انِعكاسيٍّ ([BackupRestoreGuardTests.cs:31-41](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/tests/ISPSystem.Tests/BackupRestoreGuardTests.cs#L31)) — فإنْ غيَّرَ أحدُهم الحاجزَ في الخدمةِ ولم يُغيّرْ الوثيقةَ، سقطَ الإثباتُ لا مرَّ أخضرَ.

ومنهُ أيضاً إثباتُ أنَّ mysqldump المنتجَ **بلا** عبارةِ `USE` لا يُستهدَفُ كلُّ نسخةٍ بكلمةٍ عارضةٍ داخلَ نصٍّ مقصوصٍ: `ProductShapedDumpWithNoUse_YieldsNothing` يختبرُ سطراً فيه `INSERT INTO clients VALUES (1,'استعادة USE \`victim\` …')` — العبارةُ مقصودةٌ، لأنَّ قارئاً ساذجٌ كانَ سيظنُّ أنَّ النسخةَ تريدُ قاعدةَ `victim`.

## ٢) التشفيرُ: ما قُطِعَ عليهِ من وعدٍ

`BackupCryptoIntegrityTests` (9/9) لا يسألُ «هلخرجَ ملفٌ؟» بل «هل ينكسرُ كما يجبُ أن ينكسرَ؟»:

- `RoundTrip_ReturnsExactlyTheWrittenBytes` — لا بايتَ ضائعاً بين الكتابةِ والقراءةِ.
- `EmptyPassphrase_IsRefusedBeforeAnyWork` — لا «تشفيرٌ» بمفتاحٍ فارغٍ يمرُّ كنجحٍ.
- `FlippedByteInsideCiphertext_FailsAuthentication` و`TruncatedLastFrame_IsDetected` و`ReorderedFramesOfTheSameFile_AreRefused` و`SplicedFrameFromAnotherBackup_FailsTheBinding` — أربعةُ هجماتِ طمسٍ مختلفةٍ، وكلُّها مرفوضةٌ: التبديلُ داخلَ الإطارةِ، وقطعُ الأخيرةِ، وإعادةُ ترتيبِ إطاراتِ الملفِّ نفسِهِ، ورقعُ إطارٍ من نسخةٍ أخرى.
- `ForgedLowIterations_CannotCheapenTheDerivation` — رأسٌ مزوَّرٌ يعلنُ دوراتِ اشتقاقٍ أقلَّ لا يُقبَلُ، فلا يُخدَعُ القارئُ إلى نصٍّ أضعفَ.
- `HeaderWithOnlyAnEndFrame_IsRefused` و`UnsupportedFlag_IsNamedNotIgnored` — الغريبُ مسمّىٌ، لا متجاهَلٌ.

## ٣) الاحتفاظُ: الجردُ قبلَ الحذفِ

`BackupRetentionNameTests` (16/16) يفصلُ ثلاثَ حالاتٍ كانَ يدمجُهُا العدّادُ القديمُ: الاسمُ المنتجِيُّ الحقيقيُّ، والشبيهٌ الذي لا يُمسُّ، وسقفٌ لكلِّ عائلةِ امتدادٍ وحدَهُ (`PruneLocal_CountsEachFamilyOnItsOwnCeiling`)، ثمَّ كنسُ بقاياِ كلِّ امتدادٍ معروفٍ لا امتدادٍ واحدٍ (`CleanOldBackups_SweepsEveryRealExtension`). الحذفُ نفسُهُ لا يُجرَّبُ على مجلدِ نسخٍ حقيقيٍّ: البوابةُ تُطعَمُ أسماءً اصطناعيةً في مجلدٍ مؤقّتٍ.

## ٤) ما تقرّؤُهُ صفحةُ الصحةِ الآنَ

`BackupHealthTruthTests` (7/7) يقطعُ أنَّ مفاتيحَ التشفيرِ وحدَها لا تُحسَبُ نسخةً (`KeyringFilesAlone_AreNotADatabaseCopy`)، وأنَّ الحكمَ يحملُ حالةَ الرفعِ الخارجيِّ في كلِّ فرعٍ (`EveryVerdict_CarriesTheOffsiteField`)، وأنَّ النسخةَ الأقدمَ من سقفِ العُمرِ تُسمّي العمرَ في تعليلِها (`CopyBeyondTheAgeCeiling_IsUnhealthyAndNamesTheAge`). و`BackupOffsiteHealthTests` (5/5) يمنعُ نوعَي الكذبِ معاً: أن يُطلَبَ رفعٌ والتشفيرُ مطفأٌ فيُقرَأَ كأنَّهُ جارٍ، وأن تُلامَ خادومةٌ فارغةٌ على رفعٍ لم يُطلَبْ (`Health_DoesNotPunishAnEmptyServerWithAnOffsiteComplaint`).

## ٥) البرهانُ على المرفوعِ خارجيّاً

`BackupOffsiteProofTests` (19/19 بعدَ #278، وكانتْ 11) يقبلُ بصمةً فقط حينَ يقترنُ الحجمُ والـMD5 معاً: `SizeMismatch_IsRefusedAndBothNumbersAreNamed`، و`RightHashWrongSize_StillFails`، و`HashMismatch_NamesBothHashes`، و`UppercaseRemoteHash_StillMatches` (حالةُ الحرفِ ليستْ سبباً لإضاعةِ نسخةٍ مرفوعةٍ). الثمانيةُ الزائدةُ تحملُ الوجهَ الذي كانَ يُغفلُهُ السؤالُ: `HashesObjectMd5_IsTheLiveShapeAndPasses` (الشكلُ الحيُّ الذي ترجعُهُ `rclone lsjson --hash`)، و`HashesWithoutMd5_FallsBackToTheLegacyField` (إصدارٌ قديمٌ يكتبُ `Md5` عارياً)، و`BothFieldsPresent_HashesWinsAndMismatchIsNamed`، وأربعُ حالاتٍ في `HashesFieldPresentButUnreadable_IsStillNotProof` (فارغٌ، ومسافاتٌ، وعقدٌ بلا أعضاءَ، و`null`) تُعلَّمُ «غيرَ موثَّقٍ» لا «ناجحٌ»، وحارسُ الشيفرةِ `OffsiteProofAsksForHashesNotForTheFlagRcloneDoesNotKnow` الذي يقرَأُ `Services/EncryptedBackupService.cs` ويسقطُ إنْ عادَ أحدٌ وسألَ `--md5`. لا رقمَ في السجلِّ ولا في هذه الوثيقةِ لمفتاحٍ ولا لمسارِ مخزنٍ حقيقيٍّ.

## ٦) النصُّ الصريحُ والبقاياُ المؤقّتةُ

- `BackupPlainLeakTests` (4/4، طبقةُ القاعدةِ): تنزيلُ النسخةِ يكتبُ خارجَ مجلدِ الأرشيفِ ثمَّ يحذفُ المفرَّغَ عندَ إغلاقِ التدفّقِ، ومسارُ العاملِ الليليِّ يبقى صاحبَ النسخةِ المحتفظِ بها، ووسيطُ `--dump-directory` يوجّهُ الملفَ فعلاً.
- `BackupTempResidueTests` (10/10): الفحصُ الليليُّ ونقطةُ التحققِ لا يتركانِ مسباراً صريحاً داخلَ مجلدِ الأرشيفِ، والكنسُ يأخذُ ما تركَهُ تشغيلٌ مقتولٌ، ونقطةُ الاستعادةِ تحذفُ المرفوعَ **حتى لو رمى الاستيرادُ استثناءً**، ولا نداءَ `GetTempFileName` يتبعُهُ `rename` (قنبلةُ سباقٍ معروفةٌ)، والمجلدُ الخاصُّ تحتَ مؤقّتِ النظامِ، ومرفوعُ استيرادِ POS يمرُّ عبرَ التجهيزِ ويختفي مع الطلبِ.

## ٧) حزمةُ الإعداداتِ داخلَ النسخةِ

`BackupConfigBundleTests` (6/6): يأخذُ الملفاتَ التي لا تقلعُ الخادومةُ بدونِها، ويتجاوزُ الفارغَ والضخمَ بدلَ شحنِ قمامةٍ في أرشيفٍ مشفَّرٍ، ولا يعتبرُ غيابَ جذرٍ أو مجلدٍ خطلاً، ويتخطّى دليلاً وُضِعَ موضعَ ملفٍ بدلَ أن ينكسرَ — ويُعلِنُ صراحةً أنَّ التجهيزَ يَمُرُّ خارجَ الأرشيفِ ضمنَ عائلةِ الأسماءِ التي تُكنَسُ، وأنَّ `compose` يركّبُ `/host-config` للقارئَ فقط على حاويةِ النسخةِ (`Compose_MountsHostConfigReadOnlyForTheBackupContainer`).

## ٨) الأعمدةُ المولَّدةُ: دورةٌ كاملةٌ على صفيحةٍ معزولةٍ

`BackupGeneratedColumnsTests` (13/13) هو الإثباتُ الكتابيُّ الوحيدُ في الحزمةِ: تُجرَّدُ الأعمدةُ المولَّدةُ وقيمُها من `INSERT` (أولَ الجدولِ ووسطَهُ وأثناءَ عدةِ أعمدةٍ)، ولا تُمَسُّ أعمدةُ الطابعِ الزمنيِّ الافتراضيةُ، وتُعالَجُ الاقتباساتُ والشرطاتُ المائلةُ والفواصلُ والأقواسُ والقيمُ الثنائيةُ، ويُدفَعُ ببقيةِ سطرٍ غيرِ مكتملٍ عندَ نهايةِ الملفِ، وتُعرَّفُ الجداولُ المولَّدةُ من الاستعلامِ لا من الحدسِ، ثمَّ: **نسخةٌ → استعادةٌ → إقلاعٌ** على صفيحةٍ باسمِ `shamstc_*`، ونسخةٌ قديمةٌ بلا عمودٍ مولَّدٍ تُستعادُ ثمَّ تُكمِلُ ترقيةُ المخططِ مخططَها (`OldBackupWithoutGeneratedColumn_RestoresThenBootUpgradeCompletesSchema`).

## ٩) ما لم يُختبَرْ — حصرٌ لا طيٌّ تحته

| المطلوبُ | لِمَ لم يُنفَّذْ |
|---|---|
| استعادةُ نسخةٍ إنتاجيةٍ على خادمٍ حقيقيٍّ | writingٌ على الإنتاجِ خارجُ التكليفِ؛ والاختبارُ الذي ينجحُ على صفيحةٍ لا يثبِتُ أنَّ `/host-config` والمجلدَ المربوطَ وحجمَ Dockerٍ تسمحُ بالاستيرادِ |
| رفعٌ فعليٌّ إلى Google Drive | يحتاجُ حساباً ومفاتيحَ حيّةً؛ المنعُ يشملُ تعديلَ أسرارٍ حقيقيةٍ، والبوابةُ تقرأُ منطقَ التثبيتِ لا تصنعُهُ |
| تشغيلُ `Scripts/restore-dump.sh --apply` | السكربتُ افتراضيّاً فحصٌ وخطةٌ بلا لمسٍ؛ التأكيدُ بيدِ المالكِ، وهو مُصمَّمٌ كذلكَ (`set -uo pipefail` + نسخةُ أمانٍ قبلَ الاستيرادِ) |
| فحصُ مساحةِ القرصِ على الخادومِ الحيِّ | لا قراءةَ من بعيدِ بلا إذنٍ؛ الاحتفاظُ نفسُهُ المُصلَحُ يوفّرُ قرصاً لم يُقَسْ أثرُهُ |
| مفتاحُ فكٍّ تالفٌ على نسخةٍ حقيقيةٍ | تُختبَرُ إطاراتٌ مزوَّرةٌ اصطناعيّةٌ، لا مخزنُ مفاتيحَ المنتجِ |
