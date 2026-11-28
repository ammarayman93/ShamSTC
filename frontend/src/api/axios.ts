import axios, { AxiosError, InternalAxiosRequestConfig } from "axios";

const api = axios.create({
  // نفس قاعدة services/api.ts: تطوير على منفذ الباكند، إنتاج عبر nginx على /api.
  // كان الاسم VITE_API_URL فلا تقرأه أي .env مضبوطة على VITE_API_BASE_URL.
  baseURL: import.meta.env.VITE_API_BASE_URL
    || (import.meta.env.DEV ? "http://localhost:5000/api" : "/api"),
  headers: {
    "Content-Type": "application/json",
  },
});

api.interceptors.request.use(
  (config: InternalAxiosRequestConfig) => {
    const token = localStorage.getItem("token");
    if (token && config.headers) {
      config.headers.Authorization = `Bearer ${token}`;
    }
    return config;
  },
  (error) => Promise.reject(error)
);

api.interceptors.response.use(
  (response) => response,
  (error: AxiosError) => {
    // لا refresh token يُصدره /api/auth/login، فلا نقطةَ تجديدٍ تُنادى عندَ انقضاءِ
    // الجلسة: الطلبُ كان يسقطُ في 404 صامتٍ ثم يُخرجُ المستخدمَ متأخراً. الخروجُ
    // الآن فورَ الـ401، والمفتاحُ المُزيلُ مفتاحُ الدخولِ وحدَه حتى لا يضيعَ ثيمُه.
    if (error.response?.status === 401 && !window.location.pathname.startsWith("/login")) {
      ["token", "refreshToken", "user"].forEach((k) => localStorage.removeItem(k));
      window.location.href = "/login";
    }
    return Promise.reject(error);
  }
);

export default api;
