# أدلةُ الصيانةِ الطارئةِ — فهرسٌ

كلُّ دليلٍ هنا يُقرأُ من الأعلىِ إلى الأسفلِ وقتَ الحادثِ: علامةُ الخطرِ أولاً، ثمَّ ما
يُلمَسُ في الدقيقةِ الأولى، ثمَّ الفحوصُ بأوامرَ حرفيّةٍ، ثمَّ العلاجُ، ثمَّ الإثباتُ أنَّ
الخدمةَ رجعتْ. لا نظريةَ في هذهِ الملفاتِ: كلُّ رقمٍ مقيسٌ على الإنتاجِ بتاريخٍ مكتوبٍ،
وكلُّ أمرٍ جُرِّبَ أو استُثنِيَ سببُ عدمِ تجربتِهِ.

## متى تفتحُ أيَّ ملفٍ

| ما تراه | افتحْ |
|---|---|
| لا أحدَ يدخلُ الإنترنت، واللوحةُ تشتغلُ | [radius-down.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/radius-down.md) |
| اللوحةُ 502 أو «خطأُ خادمٍ»، و`/health` ساقطٌ | [database-down.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/database-down.md) |
| قرصٌ يمتلئُ، أو جدولا المحاسبةِ والمصادقةِ كبيرانِ | [radpostauth-partitioning.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/radpostauth-partitioning.md) |
| نسيتَ كلمةَ مرورٍ، أو شككتَ في سرٍّ، أو خرجَ موظفٌ | [secret-rotation.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/secret-rotation.md) |
| دخولٌ غيرُ معروفٍ، ملفٌّ غريبٌ، أو حسابٌ مُنشَأٌ بغيرِ يدِك | [security-incident.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/security-incident.md) |
| ضاعَ قرصٌ، أو فُسدتْ قاعدةٌ، أو تُريدُ إثباتَ أنَّ نسخةً تُفتحُ | [backup-restore.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/backup-restore.md) |
| لا أستطيعُ الدخولَ إلى السيرفرِ نفسِهِ | [ssh-access.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/ssh-access.md) |
| ضغطُ ذاكرةٍ أو `Out of memory` في السجلِّ | [mysql-memory.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/mysql-memory.md) |
| نُقلَت النسخُ إلى حسابِ Drive آخرَ | [gdrive-migration.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/gdrive-migration.md) |
| شهادةٌ تنتهي أو قرصٌ يمتلئُ ولا يعلمُ أحدٌ | [monitoring-alerts.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/monitoring-alerts.md) |
| رسائلُ المشتركين تتراكمُ `Pending` ولا تصلُ | [outbox-stuck-messages.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/outbox-stuck-messages.md) |
| بطاقاتٌ ميتةٌ أسطرُها تعملُ، أو حيٌّ مرفوضٌ بلا سببٍ | [radius-drift-reconcile.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/radius-drift-reconcile.md) |
| أسطرُ محاسبةٍ مفتوحةٌ بلا نهايةٍ، أو رقمُ «المتصلين» يكذبُ | [stale-sessions.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/stale-sessions.md) |
| أقرصُ شهادةِ Data Protection؟ انتهتْ؟ ضاعَ `secrets/dp/`؟ | [data-protection-certificate.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/docs/runbooks/data-protection-certificate.md) |

## ثلاثُ قواعدَ تسري على كلِّ الأدلةِ

1. **لا أمرَ محوَ ذاكرةٍ قبلَ نسخةٍ.** `docker compose down` بدونِ `-v` لا يحذفُ حجماً؛
   `down -v` يحذفُ قاعدةَ البياناتِ وحلقةَ مفاتيحِ التشفيرِ معاً. قبلَ أيِّ إيقافٍ
   طويلٍ: `bash Scripts/dump-check.sh` على أحدثِ نسخةٍ أو نسخةٌ يدويّةٌ (الدليلُ الأولُ).
2. **إعادةُ الخَلقِ غيرُ إعادةِ التشغيلِ.** القيمةُ في `.env` لا تسري بـ`restart`؛
   إعادةُ الخَلقِ وحدَها تقرأُ البيئةَ من جديدٍ، وهي التي تُعيدُ توليدَ `clients.conf`
   داخلَ حاويةِ الراديوسِ.
3. **الإيقافُ المؤقّتُ قرارُ مالكٍ.** كلُّ ما يقطعُ مشتركاً (`Quota__EnforceEnabled`،
   `Scheduling__DisconnectOnExpiry`، أوامرُ الراديو) لا يُشعَّلُ وقتَ الحادثِ لأنَّهُ «أسرعُ
   طريقٍ للسيطرةِ» — القطعُ الجماعيُّ أسوأُ من الحادثِ نفسِهِ.

زرُّ «تنزيل ملف التصديرِ» في `/subscriber-import` تحتَ الطيّةِ: الصفحةُ أطولُ من منظرٍ
بقياسِ 1280×720، والزرُّ يقعُ بعدَ لوحةِ المعاينةِ. أتمتةٌ بلا تمريرٍ لا تلمسُهُ —
النقرُ بالإحداثيِّ على نقطةٍ خارجِ المنظرِ يفشلُ بصمتٍ، و`element.click()` أو
`scrollIntoView()` ثمَّ النقرُ يمرّانِ. فشلُ النقرِ هنا ليسَ عيبَ زرٍّ؛ إن أرادَ أحدُها
إثباتَ العطلِ فليقرأْ `getBoundingClientRect().top` مقابلَ `innerHeight` أولاً.

الشقيقةُ: [OPERATIONS.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/OPERATIONS.md)
للعمالِ والأعلامِ وطابورِ الحاوياتِ،
و[DEPLOY-AR.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/DEPLOY-AR.md)
للنشرِ والتراجعِ،
و[SECURITY.md](file:///C:/Users/almed/source/repos/ammarayman93/ShamSTC/SECURITY.md)
للأبوابِ والصلاحياتِ.
