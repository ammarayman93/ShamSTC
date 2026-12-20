import { defineConfig } from 'vitest/config';

export default defineConfig({
    test: {
        environment: 'jsdom',
        setupFiles: ['./src/setupTests.ts'],
        clearMocks: true,
        restoreMocks: true,
        // userEvent ينتظر مؤقّتات حقيقية للنقر، وعلى قرصٍ بطيء تتجاوز الرحلة 5 ثوانٍ
        // الافتراضية فيسقط الاختبار بلا سببٍ في الشيفرة.
        testTimeout: 20000,
        // خمسةُ عمّالٍ يفتحون شجرة MUI خمسَ مرّاتٍ لا اثنتَي عشرةَ، فتبقى ذاكرةُ الآلةِ
        // كافيةً: بلا سقفٍ كان مجموعُ أزمنةِ الاختباراتِ 375 ثانيةً لعشرينَ ومئةِ اختبارٍ
        // ووقعتْ PtpLinkRelations في 22.7 ثانيةً وهي منفردةٌ 3.9، ومع خمسةٍ نزلَ المجموعُ
        // إلى 215 والإخفاقُ المختفي اختفى.
        // المفتاحُ maxWorkers لا poolOptions: هذا الأخيرُ أُزيلَ في Vitest 4، والإعدادُ
        // فيهِ يُتجاهلُ بصمتٍ مع سطرِ DEPRECATED عندَ الإقلاعِ — حارسٌ لا يعملُ أخطرُ
        // من حارسٍ لا يوجدُ، لأنَّهُ يُظَنُّ مانعًا.
        maxWorkers: 5,
    },
});
