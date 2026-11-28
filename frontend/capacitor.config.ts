import type { CapacitorConfig } from '@capacitor/cli';

// https://localhost هو أصل الـ WebView داخل التطبيق (androidScheme الافتراضي https
// و hostname الافتراضي localhost) — لا http://localhost. لذلك هذا العنوان وحده ما
// يجب أن يُضاف إلى Cors__Origins في .env وإلا رُفضت كل نداءات التطبيق عند preflight.
//
// VITE_API_BASE_URL تُخبز وقت البناء من vite (لا يقرأها أندرويد من ملفات .env
// الخاصة بالسيرفر)، فلا يصلح APK بلا قيمة صحيحة:
//   VITE_API_BASE_URL=https://نطاقك/api npm run build && npx cap sync android
const config: CapacitorConfig = {
    appId: 'net.shamtech.isp',
    appName: 'SHAM TECH',
    webDir: 'dist',
    server: {
        androidScheme: 'https',
    },
};

export default config;
