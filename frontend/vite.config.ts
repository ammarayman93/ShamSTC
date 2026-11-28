import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

export default defineConfig({
    plugins: [react({
        include: "**/*.{jsx,js,tsx,ts}", // إجبار Vite على معالجة JS كـ JSX
    }),],

    // '/' لا './': بالمسار المطلق يعمل نفس البناء خلف try_files في nginx وفي حزمة APK.
    // مع './' تنكسر الروابط العميقة متعددة المقاطع: عند /clients/edit/7 تُطلب
    // ./assets/x.js من /clients/edit/assets/x.js، وtry_files تُعيد index.html بدل السكربت
    // فيصير «شاشة بيضاء» بلا خطأ ظاهر.
    base: '/',

    server: {
        port: 5173,
        proxy: {
            '/api': {
                target: 'http://127.0.0.1:5050',
                changeOrigin: true,
            },
            '/hubs': {
                target: 'http://127.0.0.1:5050',
                ws: true,
            },
        },
    },

    build: {
        sourcemap: false,
        minify: 'esbuild',
    },
});