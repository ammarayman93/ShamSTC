import { useEffect, useMemo, useRef } from 'react';
import { Box } from '@mui/material';
import { alpha, darken, lighten, keyframes, useTheme } from '@mui/material/styles';
import type { Theme } from '@mui/material/styles';
import { colors } from '../theme/theme';

interface Node {
  x: number;
  y: number;
  size: number;
  core: boolean;
  seed: number;
}

interface Pulse {
  edge: number;
  t: number;
  speed: number;
}

// لا يُكتب هنا أي درجة يدويًّا: الذهبُ من primary.main، والفضُّ من secondary.main (لوحةُ الوضعِ
// الفاتحِ تختارُ له درجةً أغمقَ بنفسها)، والقناعُ من محايداتِ اللوحة. فينقلبُ المسرحُ كلُّه مع
// الوضع دفعةً واحدة، ويبقى الداكنُ مطابقًا ما كان لأنّ قيمَ اللوحةِ فيه هي نفسها القديمة.
interface BackdropTones {
  /** أرضيةُ اللوحة */
  base: string;
  /** طبقتا القناعِ فوقَ الشبكة: فتحةٌ في الوسط وتعميقٌ عند الأطراف */
  veil: string;
  /** توهّجا الهالتينِ */
  haloGold: string;
  haloSilver: string;
  /** العقدةُ المحورية ومسارُ الحزمة */
  core: string;
  /** العقدةُ الثانوية */
  node: string;
  /** الروابط */
  edge: string;
  /** الشرارات */
  spark: string;
  /** رأسُ النبضة */
  head: string;
}

const buildTones = (theme: Theme): BackdropTones => {
  const { palette } = theme;
  const gold = palette.primary.main;

  if (palette.mode === 'dark') {
    // أسودُ المسرحِ أعمقُ من خلفيةِ اللوحةِ قليلًا حتى تتقدّمَ البطاقةُ عليها
    const deep = darken(palette.background.default, 0.22);
    return {
      base: deep,
      veil:
        `radial-gradient(900px 560px at 50% 46%, ${alpha(deep, 0.78)} 0%, ${alpha(deep, 0.34)} 46%, transparent 72%), ` +
        `linear-gradient(180deg, ${alpha(deep, 0.24)}, ${alpha(deep, 0.62)})`,
      haloGold: alpha(gold, 0.11),
      haloSilver: alpha(palette.secondary.main, 0.09),
      core: gold,
      node: palette.secondary.main,
      edge: alpha(palette.common.white, 0.09),
      spark: alpha(palette.common.white, 0.95),
      head: lighten(gold, 0.62),
    };
  }

  // الفاتحُ ليس قلبًا آليًّا للألوان: الذهبيُّ يُداكَنُ ليَكفيَ تباينُهُ فوقَ الورق، والقناعُ أبيضُ
  // في الوسطِ محايدٌ عند الأطراف، فلا تبهتُ العُقدُ ولا يضيعُ النصُّ المجاورُ للبطاقة.
  const sheet = palette.background.paper;
  const amber = darken(gold, 0.18);
  return {
    base: palette.background.default,
    veil:
      `radial-gradient(900px 560px at 50% 46%, ${alpha(sheet, 0.9)} 0%, ${alpha(sheet, 0.52)} 46%, transparent 72%), ` +
      `linear-gradient(180deg, ${alpha(sheet, 0.42)}, ${alpha(colors.neutral[500], 0.16)})`,
    haloGold: alpha(gold, 0.22),
    haloSilver: alpha(palette.secondary.main, 0.15),
    core: amber,
    node: palette.secondary.main,
    edge: alpha(colors.neutral[600], 0.22),
    spark: alpha(gold, 0.9),
    head: palette.primary.dark,
  };
};

// الرتبُ نسبٌ من العرض والارتفاع لا بكسلات: هكذا تحفظُ الشبكةُ تركيبتَها عند تغييرِ الحجم،
// وهي مقصودةٌ على الأطراف لأنّ وسطَ الشاشة مخصّصٌ للبطاقة.
const NODES: Node[] = [
  { x: 0.06, y: 0.16, size: 44, core: true, seed: 0.1 },
  { x: 0.2, y: 0.07, size: 30, core: false, seed: 0.6 },
  { x: 0.34, y: 0.15, size: 26, core: false, seed: 1.2 },
  { x: 0.5, y: 0.05, size: 34, core: true, seed: 1.9 },
  { x: 0.66, y: 0.13, size: 26, core: false, seed: 2.4 },
  { x: 0.82, y: 0.06, size: 40, core: true, seed: 3.1 },
  { x: 0.94, y: 0.22, size: 28, core: false, seed: 3.7 },
  { x: 0.05, y: 0.46, size: 28, core: false, seed: 4.2 },
  { x: 0.13, y: 0.72, size: 36, core: true, seed: 4.9 },
  { x: 0.27, y: 0.91, size: 26, core: false, seed: 5.4 },
  { x: 0.5, y: 0.95, size: 30, core: false, seed: 6.1 },
  { x: 0.72, y: 0.89, size: 26, core: false, seed: 6.6 },
  { x: 0.9, y: 0.7, size: 38, core: true, seed: 7.3 },
  { x: 0.96, y: 0.46, size: 26, core: false, seed: 7.8 },
];

const EDGES: Array<[number, number]> = [
  [0, 1], [1, 2], [2, 3], [3, 4], [4, 5], [5, 6],
  [0, 7], [7, 8], [8, 9], [9, 10], [10, 11], [11, 12], [12, 13], [13, 6],
  [2, 7], [4, 13], [8, 10], [5, 13],
];

const SPARKS: Array<{ x: number; y: number; seed: number }> = [
  { x: 0.24, y: 0.34, seed: 0.4 },
  { x: 0.62, y: 0.26, seed: 1.7 },
  { x: 0.44, y: 0.62, seed: 2.9 },
  { x: 0.79, y: 0.52, seed: 4.1 },
  { x: 0.16, y: 0.55, seed: 5.5 },
];

const haloA = keyframes`
  0%   { transform: translate3d(-4%, -3%, 0) scale(1); }
  50%  { transform: translate3d(5%, 4%, 0) scale(1.14); }
  100% { transform: translate3d(-4%, -3%, 0) scale(1); }
`;

const haloB = keyframes`
  0%   { transform: translate3d(4%, 2%, 0) scale(1.08); }
  50%  { transform: translate3d(-5%, -4%, 0) scale(0.92); }
  100% { transform: translate3d(4%, 2%, 0) scale(1.08); }
`;

/**
 * خلفية شبكة عُقد متحركة: طبقتا توهّج فوقهما لوحة canvas ترسم الروابط والحزم السارية.
 * بلا أي اعتمادية خارجية، وبلا أي طلب شبكة.
 */
export default function AnimatedBackdrop() {
  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const theme = useTheme();
  // الدرجاتُ تُشتقُّ من الثيم الجاري: عندَ تبديلِ الوضعِ تتغيّرُ قائمةُ تبعيّاتِ الأثر،
  // فتُعادُ حلقةُ الرسمِ من أولِها بلوحةِ الوضعِ الآخر بلا إعادةِ تحميل.
  const tones = useMemo(() => buildTones(theme), [theme]);

  useEffect(() => {
    const canvas = canvasRef.current;
    if (!canvas) return;
    const ctx = canvas.getContext('2d');
    if (!ctx) return;

    // من طلب تقليل الحركة يفتح على شبكة ثابتة بلا سَيْر
    const reduced = window.matchMedia('(prefers-reduced-motion: reduce)').matches;

    let width = 0;
    let height = 0;
    let frame = 0;
    let clock = 0;
    let previous = 0;

    const pulses: Pulse[] = EDGES.map((_, i) => ({
      edge: i,
      t: (i * 0.137) % 1,
      speed: 0.1 + ((i * 7) % 9) / 62,
    }));

    const resize = () => {
      width = canvas.clientWidth;
      height = canvas.clientHeight;
      const dpr = Math.min(window.devicePixelRatio || 1, 2);
      canvas.width = Math.floor(width * dpr);
      canvas.height = Math.floor(height * dpr);
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    };

    // العقدةُ تتمايلُ قليلًا حول رتبتِها، فالشبكةُ تتنفّسُ بدل أن تكونَ ميتة
    const place = (n: Node) => ({
      x: n.x * width + Math.sin(clock / 2600 + n.seed * 6.1) * 5,
      y: n.y * height + Math.cos(clock / 3400 + n.seed * 4.7) * 4,
    });

    const curve = (a: { x: number; y: number }, b: { x: number; y: number }, i: number) => {
      const bow = (((i * 37) % 21) - 10) / 46;
      const dx = b.x - a.x;
      const dy = b.y - a.y;
      return { cx: (a.x + b.x) / 2 - dy * bow, cy: (a.y + b.y) / 2 + dx * bow };
    };

    const onCurve = (
      a: { x: number; y: number },
      c: { cx: number; cy: number },
      b: { x: number; y: number },
      t: number,
    ) => {
      const u = 1 - t;
      return {
        x: u * u * a.x + 2 * u * t * c.cx + t * t * b.x,
        y: u * u * a.y + 2 * u * t * c.cy + t * t * b.y,
      };
    };

    const round = (x: number, y: number, w: number, h: number, r: number) => {
      ctx.beginPath();
      ctx.moveTo(x + r, y);
      ctx.arcTo(x + w, y, x + w, y + h, r);
      ctx.arcTo(x + w, y + h, x, y + h, r);
      ctx.arcTo(x, y + h, x, y, r);
      ctx.arcTo(x, y, x + w, y, r);
      ctx.closePath();
    };

    const drawSparks = (elapsed: number) => {
      for (const s of SPARKS) {
        const tw = 0.3 + 0.34 * (0.5 + 0.5 * Math.sin(elapsed / 900 + s.seed * 3.3));
        const px = s.x * width;
        const py = s.y * height;
        const k = 7 * tw + 2;
        ctx.globalAlpha = tw;
        ctx.fillStyle = tones.spark;
        ctx.beginPath();
        ctx.moveTo(px, py - k);
        ctx.quadraticCurveTo(px, py, px + k, py);
        ctx.quadraticCurveTo(px, py, px, py + k);
        ctx.quadraticCurveTo(px, py, px - k, py);
        ctx.quadraticCurveTo(px, py, px, py - k);
        ctx.fill();
      }
      ctx.globalAlpha = 1;
    };

    const drawEdges = () => {
      ctx.lineWidth = 1;
      ctx.strokeStyle = tones.edge;
      for (let i = 0; i < EDGES.length; i += 1) {
        const a = place(NODES[EDGES[i][0]]);
        const b = place(NODES[EDGES[i][1]]);
        const c = curve(a, b, i);
        ctx.beginPath();
        ctx.moveTo(a.x, a.y);
        ctx.quadraticCurveTo(c.cx, c.cy, b.x, b.y);
        ctx.stroke();
      }
    };

    const drawPulses = () => {
      for (const p of pulses) {
        const a = place(NODES[EDGES[p.edge][0]]);
        const b = place(NODES[EDGES[p.edge][1]]);
        const c = curve(a, b, p.edge);
        for (let k = 5; k >= 0; k -= 1) {
          const t = p.t - k * 0.026;
          if (t < 0) continue;
          const q = onCurve(a, c, b, t);
          ctx.globalAlpha = 0.42 - k * 0.062;
          ctx.fillStyle = tones.core;
          ctx.beginPath();
          ctx.arc(q.x, q.y, 2.3 - k * 0.24, 0, Math.PI * 2);
          ctx.fill();
        }
        const head = onCurve(a, c, b, p.t);
        ctx.globalAlpha = 1;
        ctx.shadowColor = tones.core;
        ctx.shadowBlur = 11;
        ctx.fillStyle = tones.head;
        ctx.beginPath();
        ctx.arc(head.x, head.y, 2.5, 0, Math.PI * 2);
        ctx.fill();
        ctx.shadowBlur = 0;
      }
    };

    const drawNodes = (elapsed: number) => {
      NODES.forEach((n) => {
        const p = place(n);
        const beat = 0.5 + 0.5 * Math.sin(elapsed / 1500 + n.seed * 2.2);
        const tone = n.core ? tones.core : tones.node;
        const half = n.size / 2;
        ctx.save();
        ctx.translate(p.x, p.y);
        ctx.shadowColor = tone;
        ctx.shadowBlur = (n.core ? 15 : 8) + beat * 9;
        ctx.globalAlpha = (n.core ? 0.5 : 0.26) + beat * (n.core ? 0.34 : 0.2);
        ctx.strokeStyle = tone;
        ctx.lineWidth = 1.7;
        round(-half, -half, n.size, n.size, 10);
        ctx.stroke();
        ctx.shadowBlur = 0;
        ctx.globalAlpha = 0.05 + beat * 0.03;
        ctx.fillStyle = tone;
        ctx.fill();
        ctx.globalAlpha = n.core ? 0.85 : 0.5;
        ctx.beginPath();
        ctx.arc(0, 0, n.core ? 3.4 : 2.4, 0, Math.PI * 2);
        ctx.fill();
        ctx.restore();
      });
      ctx.globalAlpha = 1;
    };

    const paint = () => {
      ctx.clearRect(0, 0, width, height);
      drawSparks(clock);
      drawEdges();
      drawPulses();
      drawNodes(clock);
    };

    const step = (time: number) => {
      if (!previous) previous = time;
      const delta = Math.min(time - previous, 48);
      previous = time;
      clock += delta;
      for (const p of pulses) {
        p.t += p.speed * (delta / 1000);
        if (p.t > 1) p.t -= 1;
      }
      paint();
      frame = requestAnimationFrame(step);
    };

    resize();

    if (reduced) {
      paint();
    } else {
      frame = requestAnimationFrame(step);
    }

    const onResize = () => {
      resize();
      if (reduced) paint();
    };

    // التبويب الخلفي لا يحتاج رسمًا: بلا هذا يظلّ الطلب يستهلك المعالج على الهاتف
    const onVisibility = () => {
      if (reduced) return;
      if (document.hidden) {
        cancelAnimationFrame(frame);
      } else {
        previous = 0;
        frame = requestAnimationFrame(step);
      }
    };

    window.addEventListener('resize', onResize);
    document.addEventListener('visibilitychange', onVisibility);

    return () => {
      cancelAnimationFrame(frame);
      window.removeEventListener('resize', onResize);
      document.removeEventListener('visibilitychange', onVisibility);
    };
  }, [tones]);

  return (
    <Box
      aria-hidden="true"
      sx={{
        position: 'fixed',
        inset: 0,
        zIndex: 0,
        pointerEvents: 'none',
        overflow: 'hidden',
        bgcolor: tones.base,
      }}
    >
      <Box
        sx={{
          position: 'absolute',
          width: '72vmax',
          height: '72vmax',
          top: '-26vmax',
          right: '-18vmax',
          borderRadius: '50%',
          background: `radial-gradient(circle, ${tones.haloGold} 0%, transparent 62%)`,
          filter: 'blur(6px)',
          animation: `${haloA} 26s ease-in-out infinite`,
        }}
      />
      <Box
        sx={{
          position: 'absolute',
          width: '60vmax',
          height: '60vmax',
          bottom: '-24vmax',
          left: '-16vmax',
          borderRadius: '50%',
          background: `radial-gradient(circle, ${tones.haloSilver} 0%, transparent 64%)`,
          filter: 'blur(6px)',
          animation: `${haloB} 34s ease-in-out infinite`,
        }}
      />
      <Box
        component="canvas"
        ref={canvasRef}
        sx={{ position: 'absolute', inset: 0, width: '100%', height: '100%' }}
      />
      <Box
        sx={{
          position: 'absolute',
          inset: 0,
          background: tones.veil,
        }}
      />
    </Box>
  );
}
