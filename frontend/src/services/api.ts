/// <reference types="vite/client" />
import axios from 'axios';

// يستخدم التطوير عنوان الخادم المحلي، بينما يمر الإنتاج عبر Nginx
// في المسار نفسه. ويمكن ضبط عنوان آخر صراحةً عبر VITE_API_BASE_URL.
const apiBaseUrl = import.meta.env.VITE_API_BASE_URL
    || (import.meta.env.DEV ? 'http://localhost:5000/api' : '/api');

const api = axios.create({
    baseURL: apiBaseUrl,
    timeout: 60000,
    headers: { 'Content-Type': 'application/json' },
});

api.interceptors.request.use((config) => {
    const token = localStorage.getItem('token');
    if (token) {
        config.headers.Authorization = `Bearer ${token}`;
    }
    return config;
});

api.interceptors.response.use(
    (response) => response,
    (error) => {
        console.error('API request failed', {
            method: error.config?.method,
            url: error.config?.url,
            status: error.response?.status,
        });
        // كلمة مرور خاطئة في شاشة الدخول 401 أيضاً، وإعادة التوجيه كانت تمسح
        // ما كتبه المستخدم ورسالة الخطأ معاً قبل أن يقرأها.
        const url = error.config?.url || '';
        const isAuthAttempt = /\/auth\/(client\/)?login/.test(url);
        if (error.response?.status === 401 && !isAuthAttempt && window.location.pathname !== '/login') {
            localStorage.removeItem('token');
            localStorage.removeItem('user');
            window.location.href = '/login';
        }
        // 429 لا يمرّ بغلاف ApiResponse: حدّاسُ الحِملِ يردّ جسمه الخاص، فبدون هذا
        // السطرِ تبقى كلُّ شاشةٍ تعرض «Request failed with status code 429» أو
        // فراغاً، والموظفُ يضغطُ الزرَّ مرةً بعد مرةٍ بلا سببٍ يُذكرُ له.
        if (error.response?.status === 429) {
            error.response.data = { success: false, message: rateLimitSentence(error) };
        }
        // لا تُسلَّمُ تفاصيلُ الطلبِ إلى الشاشةِ: config.headers تحملُ توكنَ الموظفِ
        // نصّاً، وأيُّ console.error(err) في صفحةٍ كان ينسخُهُ كاملٌ في سجلِّ
        // المتصفحِ وفي صورةِ الدعمِ التي يرسلُها صاحبُ الجوال. المسارُ وحدَهُ يبقى.
        stripRequestDetails(error);
        return Promise.reject(error);
    }
);

/// يتركُ ما يصلحُ سبباً ويُطيلُ ما كان دليلاً على الحساب.
export function stripRequestDetails(error: any): any {
    if (!error || typeof error !== 'object') return error;
    const slim = { url: error.config?.url, method: error.config?.method };
    error.config = slim;
    if (error.response && typeof error.response === 'object') error.response.config = slim;
    return error;
}

// الجملةُ العربيةُ لردِّ الحدِّ الزائد: فُصِلَتْ لأنَّ حاجزَ axios لا يعملُ في
// الاختبارِ إلا برحلةٍ حقيقيةٍ إلى خادمٍ، والجملةُ نفسُها حكمٌ يُقاسُ وحدهُ.
export function rateLimitSentence(error: any): string {
    const headers = error?.response?.headers as Record<string, unknown> | undefined;
    const wait = Number(headers?.['Retry-After'] ?? headers?.['retry-after']);
    return Number.isFinite(wait) && wait > 0
        ? `كثّرتَ الطلبات إلى الخادم — انتظر ${Math.round(wait)} ثانيةً ثم أعد المحاولة`
        : 'كثّرتَ الطلبات إلى الخادم — انتظر لحظةً ثم أعد المحاولة';
}

export default api;