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
    },
});
