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
        return Promise.reject(error);
    }
);

export default api;