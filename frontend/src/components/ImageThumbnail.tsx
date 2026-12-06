import { useEffect, useRef, useState } from 'react';
import { Box, Skeleton } from '@mui/material';
import { ImageNotSupportedOutlined } from '@mui/icons-material';
import api from '../services/api';

// قوائم المخزون لا تُحمَّل بصورها داخل استجابة القائمة: مئتا مادة بصرية بأربعين
// كيلوبايت تعني ثمانية ميغابايت في كل تصفّح. الصورة تُطلب لكل صفّ وحده، والنتيجة
// تبقى في هذه الخريطة حتى لا تتكرر الطلبات عند الرجوع من صفحة إلى أخرى أو عند
// إعادة الرسم؛ والصفحة نفسها محدودة بعشرين صفاً فالحدّ الأعلى للطلبات معروف.
// العشرون مع ذلك أبطأ من الشاشة: الاتصال يحمل نحو أربعمئة كيلوبايت في الثانية،
// فصورُ الصفوف تحت المطوية تُنتظر حتى يقترب منها النظر لا أن تُسحب كلها عند الرسم.
const hrefs = new Map<number, string>();
const inflight = new Map<number, Promise<string | null>>();
// نقطة البيع تبقى مفتوحة النهار كلّه: بلا حدّ للخريطة تُثبت كل صورة مُصفَّحة ذاكرتها
// في المتصفح. يُقصى الأقدم ويُحرَّر رابطه، لكن لا يُلمس رابطٌ ما زال ظاهراً على الشاشة
// وإلا انكسرت الصورة أمام الموظف.
const MAX_CACHED_IMAGES = 240;
const mounted = new Map<number, number>();

function evictOne(id: number) {
  for (const [oldId, href] of hrefs) {
    if (oldId === id || mounted.has(oldId)) continue;
    URL.revokeObjectURL(href);
    hrefs.delete(oldId);
    return;
  }
}

function fetchImage(id: number): Promise<string | null> {
  const cached = hrefs.get(id);
  if (cached) return Promise.resolve(cached);
  const running = inflight.get(id);
  if (running) return running;

  const job = api
    .get(`/materials/${id}/image`, { responseType: 'blob' })
    .then((res) => {
      const href = URL.createObjectURL(res.data as Blob);
      if (hrefs.size >= MAX_CACHED_IMAGES) evictOne(id);
      hrefs.set(id, href);
      return href;
    })
    .catch(() => null)
    .finally(() => inflight.delete(id));

  inflight.set(id, job);
  return job;
}

// الصورة الكبيرة تُقرأ من نفس الخريطة: التكبير لا يستحق رحلةً ثانية إلى الخادم
// على بايتاتٍ حمّلها المصغّر قبل لحظة.
export const materialImageHref = (id: number) => fetchImage(id);

interface Props {
  id: number;
  hasImage?: boolean;
  size?: number;
  width?: number | string;
  height?: number | string;
  onClick?: () => void;
  title?: string;
}

// width/height يحوّلان المصغّرَ المربّعَ إلى إطارٍ عريض في البطاقة: الصورةُ الضيّقة
// تُري بقعةً ملوّنة لا سلعة، والقطعُ تُعرف بصورتها قبل اسمها.
export default function ImageThumbnail({ id, hasImage = true, size = 46, width, height, onClick, title }: Props) {
  const [href, setHref] = useState(() => hrefs.get(id) ?? '');
  const [gone, setGone] = useState(false);
  const frameRef = useRef<HTMLDivElement>(null);
  const [near, setNear] = useState(false);

  useEffect(() => {
    mounted.set(id, (mounted.get(id) ?? 0) + 1);
    return () => {
      const left = (mounted.get(id) ?? 1) - 1;
      if (left > 0) mounted.set(id, left);
      else mounted.delete(id);
    };
  }, [id]);

  // العتبة هي الشاشة نفسها لا هذا العنصر: ما حُمِّل مرّة لا يُعاد رصده، والإطار
  // المختصر (بطاقة مطوية، صفّ خلف نافذة) يصل إليه الموظف بالتمرير فيُحمَّل حينها.
  useEffect(() => {
    if (hrefs.has(id)) {
      setNear(true);
      return undefined;
    }
    const el = frameRef.current;
    if (!el || typeof IntersectionObserver === 'undefined') {
      setNear(true);
      return undefined;
    }
    const watcher = new IntersectionObserver(
      (rows) => {
        if (rows.some((r) => r.isIntersecting)) {
          setNear(true);
          watcher.disconnect();
        }
      },
      { rootMargin: '240px' },
    );
    watcher.observe(el);
    return () => watcher.disconnect();
  }, [id]);

  useEffect(() => {
    const cached = hrefs.get(id);
    // ما في الخريطة يُعرضُ لا يُنتظر: بطاقةٌ كبَّرت صورةً من مكانٍ آخر قد وصلت
    // بايتاتها قبل أن يصلَ هذا الصفُّ إلى الشاشة.
    if (cached && cached !== href) setHref(cached);
    if (!hasImage || cached || href || !near) return undefined;
    let alive = true;
    fetchImage(id).then((url) => {
      if (!alive) return;
      if (url) setHref(url);
      else setGone(true);
    });
    return () => {
      alive = false;
    };
  }, [hasImage, href, id, near]);

  const frame = {
    width: width ?? size,
    height: height ?? size,
    borderRadius: 1.5,
    overflow: 'hidden' as const,
    display: 'flex' as const,
    alignItems: 'center' as const,
    justifyContent: 'center' as const,
    bgcolor: 'action.hover',
    flexShrink: 0,
  };

  if (!hasImage || gone) {
    return (
      <Box sx={frame} title={!hasImage ? 'بلا صورة' : 'الصورة محفوظة بصيغة غير مقروءة'}>
        <ImageNotSupportedOutlined sx={{ color: 'text.disabled', fontSize: size * 0.5 }} />
      </Box>
    );
  }

  if (!href) {
    return (
      <Box ref={frameRef} sx={frame}>
        <Skeleton variant="rectangular" width={width ?? size} height={height ?? size} />
      </Box>
    );
  }

  return (
    <Box
      sx={{ ...frame, cursor: onClick ? 'zoom-in' : 'default' }}
      // الوقوفُ عن الفقاعة مقصود: المصغّرة تعيش داخل صفٍّ أو بطاقةٍ لهما فعلُهما،
      // فضغطُ الصورة تكبيرٌ لا فتحُ للبطاقة خلفها.
      onClick={onClick && ((e) => { e.stopPropagation(); onClick(); })}
      title={title}
    >
      <Box
        component="img"
        src={href}
        alt=""
        loading="lazy"
        sx={{ width: '100%', height: '100%', objectFit: 'contain' }}
      />
    </Box>
  );
}
