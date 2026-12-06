import { useEffect, useRef, useState } from 'react';
import {
  Box, Typography, Button, Alert, TextField, Dialog, DialogTitle,
  DialogContent, DialogActions, CircularProgress,
} from '@mui/material';
import { PhotoCamera, Refresh, QrCodeScanner, PermCameraMic } from '@mui/icons-material';

// الكاميرا هنا لا تُنتج ملفاً يُرفع: اللقطات تُقرأ في المتصفح نفسه فلا تمرّ صورة
// بالXHR ولا تُخزَّن على القرص.
//
// محرّكان للقراءة لا واحد: BarcodeDetector أسرع، لكنه interfaceٌ لا يُمنح إلا
// لسياقٍ آمن، فمن دخل على http://192.168.x.x لا يجده موجوداً أصلاً — وكان ذلك كل
// ما يعرضه البرنامج: عذرٌ وتحذير بالتحديث. لذا يُحمَّل محرّك JS عند الحاجة فقط.
// وكذلك الكاميرا الحية نفسها ممنوعة على http، فالباب الآخر صورةٌ يلتقطها النظام
// وتُقرأ في المتصفح: يعمل على كل سياقٍ وكل جهاز.

interface Props {
  open: boolean;
  onClose: () => void;
  onDetected: (code: string) => void;
}

type Detector = {
  detect: (source: CanvasImageSource) => Promise<{ rawValue?: string }[]>;
};

type DetectorCtor = new () => Detector;

type Engine = 'native' | 'js';

const detectorCtor = () => (window as unknown as { BarcodeDetector?: DetectorCtor }).BarcodeDetector;

const FRAME_MS = 240;
const JS_FRAME_MS = 300;
const MAX_SIDE = 900;
// صبرٌ محسوبٌ لا دورٌ أبديّ: خمسةُ ثوانٍ بلا إطارٍ تعني أنَّ الكاميرا فُتحتْ
// نظريّاً ولم تصلْ منها صورةٌ، والانتظارُ على شاشةٍ سوداءَ أضرُّ من بابٍ مفتوحٍ.
const FRAME_WAIT_LIMIT = 20;
// والمحرّكُ السريعُ يسألُ صيغةً واحدةً في كلِّ إطارٍ، فإنْ لم يقرأْ خمسةَ عشرَ
// ثانيةً متتابعةً فالمعطَّلُ هو المحرّكُ لا الملصقةُ، فيُسلَّمُ للعملِ الأعمِّ.
const NATIVE_MISS_LIMIT = 60;

let zxingLoading: Promise<typeof import('@zxing/library')> | null = null;
const loadZxing = () => (zxingLoading ??= import('@zxing/library'));

export default function BarcodeScanner({ open, onClose, onDetected }: Props) {
  const videoRef = useRef<HTMLVideoElement>(null);
  const canvasRef = useRef<HTMLCanvasElement>(null);
  const workRef = useRef<HTMLCanvasElement | null>(null);
  const stillRef = useRef<HTMLImageElement | null>(null);
  const fileRef = useRef<HTMLInputElement>(null);
  const detectorRef = useRef<Detector | null>(null);
  const readerRef = useRef<import('@zxing/library').MultiFormatReader | null>(null);
  const engineRef = useRef<Engine>('native');
  const timerRef = useRef(0);
  const streamRef = useRef<MediaStream | null>(null);
  const fileUrlRef = useRef('');
  const pausedRef = useRef(false);
  const frameWaitRef = useRef(0);
  const missRef = useRef(0);
  const [busy, setBusy] = useState(true);
  const [error, setError] = useState('');
  const [note, setNote] = useState('');
  const [live, setLive] = useState(false);
  const [still, setStill] = useState('');
  const [manual, setManual] = useState('');

  // إسقاطُ رابط الصورة بعد مهلةٍ تُتيح للنافذة أن تكمل انتقال الإغلاق: لو سُحِب
  // الـ blob لحظة النجاح لظلّ العنصر المثبَّت أثناء التلاشي يطلب صورةً لم تعد
  // موجودة، فتمتلئ الأداة بـ ERR_FILE_NOT_FOUND بلا ذنبٍ للمستخدم.
  const dropFileUrl = () => {
    const url = fileUrlRef.current;
    fileUrlRef.current = '';
    if (url) window.setTimeout(() => URL.revokeObjectURL(url), 600);
  };

  const stop = () => {
    window.clearTimeout(timerRef.current);
    streamRef.current?.getTracks().forEach((t) => t.stop());
    streamRef.current = null;
  };

  // الإطار إلى قيم إضاءة: ما يقرأه المحرك سطورٌ رمادية لا بكسلات ملوّنة،
  // والتقليص إلى MAX_SIDE لا يُفقد شريطاً دقّته — بل يوفّر نصف الوقت.
  const luminance = (src: HTMLVideoElement | HTMLImageElement) => {
    const iw = 'videoWidth' in src ? src.videoWidth : src.naturalWidth;
    const ih = 'videoHeight' in src ? src.videoHeight : src.naturalHeight;
    if (!iw || !ih) return null;
    const k = Math.min(1, MAX_SIDE / Math.max(iw, ih));
    const w = Math.max(1, Math.round(iw * k));
    const h = Math.max(1, Math.round(ih * k));
    const canvas = workRef.current ?? (workRef.current = document.createElement('canvas'));
    canvas.width = w;
    canvas.height = h;
    const ctx = canvas.getContext('2d', { willReadFrequently: true });
    if (!ctx) return null;
    ctx.drawImage(src, 0, 0, w, h);
    const px = ctx.getImageData(0, 0, w, h).data;
    const lum = new Uint8ClampedArray(w * h);
    for (let i = 0, j = 0; i < px.length; i += 4, j += 1) {
      lum[j] = px[i + 3] === 0 ? 0xff : (306 * px[i] + 601 * px[i + 1] + 117 * px[i + 2] + 0x200) >> 10;
    }
    return { lum, w, h };
  };

  const readNative = (src: CanvasImageSource) => {
    const detector = detectorRef.current;
    if (!detector) return Promise.resolve('');
    return detector.detect(src).then((rows) => (rows[0]?.rawValue || '').trim()).catch(() => '');
  };

  // إطارٌ معكوس لكل لقطةٍ ثابتة: شاشةُ الهاتف المضاءة باركودٌ أبيضَ على أسود،
  // والمحرك لا يقلب الصورة من تلقاء نفسه.
  const readJs = async (src: HTMLVideoElement | HTMLImageElement, deep: boolean) => {
    const z = await loadZxing();
    const frame = luminance(src);
    if (!frame) return '';
    const reader = readerRef.current ?? (readerRef.current = new z.MultiFormatReader());
    const hints = new Map([[z.DecodeHintType.TRY_HARDER, true]]);
    const attempt = (invert: boolean) => {
      const source = new z.RGBLuminanceSource(frame.lum, frame.w, frame.h);
      const bmp = new z.BinaryBitmap(new z.HybridBinarizer(invert ? source.invert() : source));
      // المحرّك البديلُ ينبح على console.warn عن كل صيغةٍ لم تجدها في كل إطار:
      // ستة أسطرٍ كل نصف ثانية تُغرق أدوات المطوّر وتُبطئ الصفحة. الكبتُ هنا
      // مؤقتٌ ومحليّ ورسالةٌ بعينها، لا كل تحذيرٍ في التطبيق.
      const warn = console.warn;
      console.warn = (...args: unknown[]) => {
        if (typeof args[0] === 'string' && args[0].startsWith('MultiFormatReader:')) return;
        warn.apply(console, args as []);
      };
      try {
        return reader.decode(bmp, hints).getText().trim();
      } catch {
        return '';
      } finally {
        console.warn = warn;
        reader.reset();
      }
    };
    return attempt(false) || (deep ? attempt(true) : '');
  };

  const read = (src: HTMLVideoElement | HTMLImageElement, deep = false) => {
    const job = engineRef.current === 'native' ? readNative(src) : readJs(src, deep);
    return job
      .then((code) => {
        if (!code) return false;
        stop();
        onDetected(code);
        return true;
      })
      .catch(() => false);
  };

  // تحويلٌ إلى محرّكِ JavaScript وحدهُ لا أكثر: لا يُعادُ فتحُ الكاميرا ولا يُمسُّ
  // البثُّ، والمحرّكُ البديلُ يُحمَّلُ عندَ الحاجةِ كما كانَ.
  const demoteToJs = () => {
    loadZxing()
      .then(() => {
        if (pausedRef.current) return;
        engineRef.current = 'js';
        missRef.current = 0;
        setNote('المحرّكُ السريعُ لم يقرأْ شيئاً — المتابعةُ بالمحرّكِ الأعمِّ. إنْ ارتجّتِ اليدُ فجمّدِ اللقطةَ ليقرأَ صورةً واحدةً.');
        timerRef.current = window.setTimeout(loop, JS_FRAME_MS);
      })
      .catch(() => {
        setBusy(false);
        setError('تعذّر تحميل محرّك القراءة داخل المتصفح — جمّدِ اللقطةَ أو ارفعْ صورةَ الملصقةِ، أو اكتبِ الرقمَ.');
      });
  };

  const loop = () => {
    if (pausedRef.current) return;
    const video = videoRef.current;
    if (!video || video.readyState < 2 || !video.videoWidth) {
      if (++frameWaitRef.current > FRAME_WAIT_LIMIT) {
        // الصمتُ هنا كذبٌ: بثٌّ بلا إطارٍ يبدو للموظّفِ «يبحثُ»، فَيُقالُ لهُ
        // البابُ الآخرُ ويُوقَفُ الدورانُ على شاشةٍ سوداءَ.
        stop();
        setBusy(false);
        setLive(false);
        setError('الكاميرا فُتحتْ لكن لم تصلْ منها صورةٌ — صوّرِ الملصقةَ بهاتفكَ وارفعْ صورتَها بالأسفلَ، أو اكتبِ الرقمَ ومرّرِ الماسحَ الضوئيَ.');
        return;
      }
      timerRef.current = window.setTimeout(loop, FRAME_MS);
      return;
    }
    frameWaitRef.current = 0;
    read(video).then((hit) => {
      if (hit || pausedRef.current) return;
      missRef.current += 1;
      if (engineRef.current === 'native' && missRef.current >= NATIVE_MISS_LIMIT) {
        demoteToJs();
        return;
      }
      timerRef.current = window.setTimeout(loop, engineRef.current === 'js' ? JS_FRAME_MS : FRAME_MS);
    });
  };

  const openCamera = () => {
    navigator.mediaDevices.getUserMedia({ video: { facingMode: 'environment', width: { ideal: 1280 } } })
      .then((stream) => {
        streamRef.current = stream;
        // الوصلُ هنا لا بعدَ setLive: العنصرُ المخفيُّ بـ `display` يبقى مركَّباً
        // فيشملُهُ المرجعُ، أمّا بشرطِ `{live && …}` فكانَ يُركَّبُ بعدَ هذهِ السطوره
        // فيُقرأُ المرجعُ فارغاً وتُترَكُ الكاميرا مفتوحةً على لا شيءَ — وهوَ
        // «قارئٌ لا يعملُ» الذي لا يُرى سببُهُ في أيِّ سجلٍّ.
        const video = videoRef.current;
        if (video) {
          video.srcObject = stream;
          void video.play().catch(() => undefined);
        }
        frameWaitRef.current = 0;
        missRef.current = 0;
        setLive(true);
        setBusy(false);
        timerRef.current = window.setTimeout(loop, FRAME_MS);
      })
      .catch(() => {
        setBusy(false);
        setError(window.isSecureContext
          ? 'تعذّر فتح الكاميرا — امنح الصفحة صلاحيتها، أو صوّر الملصقة وارفع صورتها بالأسفل.'
          // المتصفحُ هنا أعمى عن الكاميرا لا الصفحة صمّاء: العنوان غير آمن
          // فالمنعُ قاعدةٌ لا رفضُ مستخدم، والعبارةُ تقول ذلك وإلا ضاع الوقت في
          // بحثٍ عن زرّ صلاحيةٍ لا وجود له.
          : 'الدخول عبر http يمنع الكاميرا الحية — صوّر الملصقة بهاتفك وارفع صورتها بالأسفل، أو استخدم HTTPS/localhost فتعمل. إلى ذلك اكتب الرقم أو مرّر الماسح الضوئي.');
      });
  };

  useEffect(() => {
    if (!open) return undefined;
    pausedRef.current = false;
    setBusy(true);
    setError('');
    setNote('');
    setStill('');
    setManual('');
    setLive(false);

    const Ctor = detectorCtor();
    engineRef.current = Ctor ? 'native' : 'js';

    const start = () => {
      // على عنوانٍ غير آمن لا وجود لـ mediaDevices أصلاً: المتصفح يحجب الكاميرا
      // قبل أن تُطلب. لا فائدة من محاولةٍ ستُرفض حتماً، فالعبارةُ تقول السبب
      // وتفتح باب الصورة — والكاميرا الحية تنتظر HTTPS أو localhost.
      if (!navigator.mediaDevices?.getUserMedia) {
        setBusy(false);
        if (window.isSecureContext) {
          setNote('لا كاميرا لدى هذا المتصفح — صوّر الملصقة بهاتفك وارفع صورتها بالأسفل، أو اكتب الرقم.');
        } else {
          setError('الدخول عبر http يمنع الكاميرا الحية — صوّر الملصقة بهاتفك وارفع صورتها بالأسفل، أو استخدم HTTPS/localhost فتعمل. إلى ذلك اكتب الرقم أو مرّر الماسح الضوئي.');
        }
        return;
      }
      openCamera();
    };

    if (Ctor) {
      detectorRef.current = new Ctor();
      start();
    } else {
      loadZxing().then(start).catch(() => {
        setBusy(false);
        setError('تعذّر تحميل محرّك القراءة داخل المتصفح — حدّث الصفحة، أو اكتب الرقم يدوياً بالأسفل.');
      });
    }

    return () => {
      detectorRef.current = null;
      pausedRef.current = true;
      stop();
      dropFileUrl();
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open]);

  // تجميدُ اللقطة للضباب واليد المرتجفة: صورةٌ واحدة ثابتة يقرؤها المحرك أصدق من
  // عشرين إطاراً مهتزّاً في الثانية، والموظّف يرى ماذا صُوِّر قبل أن يقرأ.
  const freeze = () => {
    const video = videoRef.current;
    const canvas = canvasRef.current;
    if (!video || !canvas || !video.videoWidth) return;
    pausedRef.current = true;
    window.clearTimeout(timerRef.current);
    canvas.width = video.videoWidth;
    canvas.height = video.videoHeight;
    canvas.getContext('2d')?.drawImage(video, 0, 0);
    setStill(canvas.toDataURL('image/jpeg', 0.92));
    video.pause();
  };

  const readStill = () => {
    const img = stillRef.current;
    if (img) read(img, true).then((hit) => { if (!hit) setBusy(false); });
  };

  const resume = () => {
    dropFileUrl();
    setStill('');
    stillRef.current = null;
    pausedRef.current = false;
    frameWaitRef.current = 0;
    if (!live) { setBusy(false); return; }
    setBusy(true);
    void videoRef.current?.play().catch(() => undefined);
    timerRef.current = window.setTimeout(loop, FRAME_MS);
  };

  const pickFile = () => fileRef.current?.click();

  const onFile = (file?: File) => {
    if (!file || !file.type.startsWith('image/')) return;
    dropFileUrl();
    pausedRef.current = true;
    window.clearTimeout(timerRef.current);
    videoRef.current?.pause();
    setBusy(true);
    fileUrlRef.current = URL.createObjectURL(file);
    setStill(fileUrlRef.current);
  };

  const submitManual = () => {
    const code = manual.trim();
    if (!code) return;
    stop();
    onDetected(code);
  };

  return (
    <Dialog open={open} onClose={() => { stop(); onClose(); }} maxWidth="xs" fullWidth>
      <DialogTitle>التقاط باركود بالكاميرا</DialogTitle>
      <DialogContent>
        <Box sx={{ position: 'relative', bgcolor: 'grey.900', borderRadius: 2, overflow: 'hidden', minHeight: live ? 200 : 0 }}>
          {/* بلا شرطِ تركيبٍ: elementٌ لا يُركَّبُ إلا بعدَ أن يُقرَّرَ بثُّهُ كانَ
              يصلُ متأخّراً عن يدٍ تصلُهُ، فتبقى الكاميرا مفتوحةً على عنصرٍ لا صورةَ فيهِ. */}
          <video
            ref={videoRef}
            playsInline
            muted
            autoPlay
            style={{ width: '100%', display: live && !still ? 'block' : 'none' }}
          />
          {still && (
            <Box
              component="img"
              src={still}
              alt="لقطة الباركود"
              ref={(el: HTMLImageElement | null) => { stillRef.current = el; }}
              onLoad={readStill}
              sx={{ width: '100%', display: 'block' }}
            />
          )}
          {busy && (
            <Box sx={{ position: 'absolute', inset: 0, display: 'flex', alignItems: 'center', justifyContent: 'center' }}>
              <CircularProgress />
            </Box>
          )}
          {!still && live && (
            <Box sx={{ position: 'absolute', inset: '20% 10%', border: '2px dashed rgba(255,255,255,.6)', borderRadius: 2 }} />
          )}
        </Box>
        <canvas ref={canvasRef} hidden />
        <input
          ref={fileRef}
          type="file"
          accept="image/*"
          capture="environment"
          hidden
          onChange={(e) => { onFile(e.target.files?.[0]); e.target.value = ''; }}
        />

        {error && <Alert severity="warning" sx={{ mt: 2 }}>{error}</Alert>}
        {note && <Alert severity="info" sx={{ mt: 2 }}>{note}</Alert>}
        {!error && !note && (
          <Typography variant="body2" color="text.secondary" sx={{ mt: 1.5 }}>
            وجّه الكاميرا إلى الملصقة داخل الإطار المتقطّع وثبّت نصف ثانية؛ وإن ارتجّت اليد فجمّد اللقطة.
          </Typography>
        )}

        <Box display="flex" gap={1} alignItems="center" mt={2} flexWrap="wrap">
          {still ? (
            <>
              <Button variant="outlined" startIcon={<QrCodeScanner />} onClick={readStill}>
                أعد القراءة
              </Button>
              <Button startIcon={<Refresh />} onClick={resume}>
                {live ? 'استئناف البث' : 'صورة أخرى'}
              </Button>
            </>
          ) : (
            // بلا صورةٍ حيّة لا معنى للتجميد: videoWidth صفرٌ فتُحال الزرّة إلى
            // نقرةٍ لا تُثمر شيئًا، والرجُلُ هنا ليُرى لا ليُضغط بلا جدوى.
            <Button variant="outlined" startIcon={<PhotoCamera />} onClick={freeze} disabled={busy || !live}>
              تجميد اللقطة
            </Button>
          )}
          <Button startIcon={<PermCameraMic />} onClick={pickFile}>
            التقاط صورة
          </Button>
        </Box>

        <Box display="flex" gap={1} alignItems="flex-start" mt={2} flexWrap="wrap">
          <TextField
            size="small"
            label="أو اكتب رقم الباركود"
            value={manual}
            onChange={(e) => setManual(e.target.value)}
            onKeyDown={(e) => e.key === 'Enter' && submitManual()}
            sx={{ minWidth: 200, flex: 1 }}
          />
          <Button variant="contained" disabled={!manual.trim()} onClick={submitManual}>بحث</Button>
        </Box>
      </DialogContent>
      <DialogActions>
        <Button onClick={() => { stop(); onClose(); }}>إغلاق</Button>
      </DialogActions>
    </Dialog>
  );
}
