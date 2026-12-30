import { useEffect, useRef, useState } from 'react';
import {
  Box, Typography, Paper, Button, TextField, Grid, Alert, CircularProgress,
  Table, TableHead, TableRow, TableCell, TableBody, Chip, IconButton,
  Dialog, DialogTitle, DialogContent, DialogActions, MenuItem, InputAdornment,
  LinearProgress, FormControlLabel, Checkbox, Tooltip, Menu, Card, CardActionArea,
  ButtonGroup, ToggleButton, ToggleButtonGroup,
} from '@mui/material';
import {
  Add, Refresh, Search, Edit, WarningAmber, UploadFile, QrCode2, Print, AutoFixHigh,
  QrCodeScanner, ViewModule, TableRows,
} from '@mui/icons-material';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import ImageThumbnail, { materialImageHref } from '../components/ImageThumbnail';
import BarcodeScanner from '../components/BarcodeScanner';
import {
  barcodeForProductId, isInternalBarcode, isValidEan13, priceLabelText,
} from '../services/barcode';
import { printHtml } from '../services/printing';
import { useConfirm } from '../components/Confirm';
// سعرُ البطاقة يُقرأ بعملتِها لا بعادةِ الشاشة: 130٬000 بلا عملةٍ تُقرأ دولاراً فتُباع
// المادةُ بخسارةٍ لا يفسّرها أحد، و12.5 تُقرأ ليرةً فلا يبيع بها أحدٌ شيئاً.
import {
  PRICE_CURRENCIES, currencyLabel, currencySymbol, useLatestRate, priced, manualPrice,
} from '../services/money';
import PriceMirror from '../components/PriceMirror';

interface Material {
  id: number;
  code?: string;
  name: string;
  unit?: string;
  category?: string;
  modelNumber?: string;
  costPrice: number;
  sellPrice: number;
  // null/USD-old = بطاقةٌ قديمة ليرِيّة؛ الخادم يُرجعها «SYP» صراحةً.
  priceCurrency?: string | null;
  // الليرةُ تُحسَبُ عندَ القراءةِ لا تُحمَلُ عموداً: null = بطاقةٌ دولارِيَّةٌ ولا سوقَ
  // محفوظاً لها، والعرضُ يفرِّقُ بينَ «لا ثمنَ» و«لا سعرَ صرفٍ بعدَ».
  costPriceSyp?: number | null;
  sellPriceSyp?: number | null;
  priceManualOverride?: boolean | null;
  // يقينُ الثمنِ وشاهدُهُ: الخادمُ يُرجعُ «Unknown» بدلَ الفراغِ، فلا تُقرأَ بطاقةٌ قديمةٌ
  // «مؤكدةً» لمجرَّدِ أنَّ أحداً لم يسألْها من قبلُ.
  costConfidence?: string | null;
  costBasis?: string | null;
  quantity: number;
  warehouseQuantity?: number | null;
  minStockAlert?: number;
  isLowStock?: boolean;
  isActive: boolean;
  barcode?: string;
  description?: string;
  hasImage?: boolean;
}

interface Warehouse {
  id: number;
  code?: string;
  name: string;
  isMain?: boolean;
  productCount?: number;
}

interface PosRow {
  row: number;
  name?: string;
  barcode?: string;
  stock: number;
  price: number;
  cost: number;
  action: 'create' | 'update' | 'skip';
  reason?: string;
  oldStock?: number;
  oldPrice?: number;
  imageBytes?: number;
  imageNote?: string;
}

interface PosPreview {
  sourceName?: string;
  applied: boolean;
  total: number;
  willCreate: number;
  willUpdate: number;
  skipped: number;
  created: number;
  updated: number;
  imagesFound: number;
  imagesWritten: number;
  hasImagesTable: boolean;
  hasDescriptionColumn: boolean;
  ambiguousNames: number;
  unpriced?: number;
  unparsedNumbers?: number;
  rowsTruncated?: boolean;
  warnings: string[];
  rows: PosRow[];
}

const ACTION: Record<string, { label: string; color: 'success' | 'info' | 'default' }> = {
  create: { label: 'جديدة', color: 'success' },
  update: { label: 'تحديث', color: 'info' },
  skip: { label: 'تجاهُل', color: 'default' },
};

const emptyForm = {
  code: '', name: '', unit: 'قطعة', category: '', modelNumber: '',
  barcode: '', costPrice: '', sellPrice: '', quantity: '0',
  minStockAlert: '5', description: '', priceCurrency: 'USD',
  costPriceSyp: '', sellPriceSyp: '',
  // الفراغُ «لا تُبدِّلْ» لا «اجعلْها مؤكدةً»: بطاقةٌ جديدةٌ بلا سؤالٍ تُوسَمُ تقديراً
  // في الخادمِ، ولا تُرقى يدوياً إلا بورقةٍ يُسمِّيها الموظّفُ.
  costConfidence: '', costReference: '',
};

// اليقينُ ثلاثٌ لا ثنتانِ، والاسمُ على الشاشةِ يسمّي الورقةَ لا الرقمَ فقط.
const COST_CERTAINTY: Record<string, { label: string; note: string; color: 'success' | 'warning' | 'default' }> = {
  Confirmed: { label: 'مؤكدةٌ بمستندٍ', note: 'رقمٌ خلفَهُ ورقةٌ تُسمَّى: فاتورةُ موردٍ أو جردٌ موقَّعٌ', color: 'success' },
  Estimated: { label: 'تقديريةٌ', note: 'رقمٌ يُعمَلُ عليهِ ولا يُبنى عليهِ ربحٌ نهائيٌّ', color: 'warning' },
  Unknown: { label: 'مجهولةٌ', note: 'لا ثمنَ موثَّقاً: الرفُّ يبقى قيمتُهُ معلَّقةً ولا تُحسَبُ مجاناً', color: 'default' },
};

export default function Materials() {
  const ask = useConfirm();
  const [items, setItems] = useState<Material[]>([]);
  const [total, setTotal] = useState(0);
  const [page, setPage] = useState(1);
  const [search, setSearch] = useState('');
  // النصُّ المكتوب ليس نصَّ البحث: كل حرفٍ كان يُطلق رحلةً إلى الخادم، فالمكتبة
  // تُفلتر حين يضغط الموظّف زرَّها أو يمسح رقمًا بالكاميرا.
  const [applied, setApplied] = useState('');
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [success, setSuccess] = useState('');
  const [dialogOpen, setDialogOpen] = useState(false);
  const [stockOpen, setStockOpen] = useState(false);
  const [editing, setEditing] = useState<Material | null>(null);
  const [form, setForm] = useState({ ...emptyForm });
  const [stockForm, setStockForm] = useState({ mode: 'Add', quantity: '', notes: '' });
  const [importOpen, setImportOpen] = useState(false);
  const [importFile, setImportFile] = useState<File | null>(null);
  const [importBusy, setImportBusy] = useState(false);
  const [preview, setPreview] = useState<PosPreview | null>(null);
  const [updateMatched, setUpdateMatched] = useState(false);
  const [imagePreview, setImagePreview] = useState('');
  const [selected, setSelected] = useState<number[]>([]);
  const [labelBusy, setLabelBusy] = useState(false);
  const [labelAnchor, setLabelAnchor] = useState<null | HTMLElement>(null);
  const [genBusy, setGenBusy] = useState(false);
  const [autoBarcode, setAutoBarcode] = useState(false);
  const [barcodeShapeHint, setBarcodeShapeHint] = useState('');
  // تغييرُ عملة البطاقة تحويلٌ لا إعادةُ قراءة: رقمٌ ليرِيٌّ يُقرأ دولاراً يرفع سعرَ
  // الرفّ ثلاثينَ ألفَ مرّةٍ بلا صرخة، فالشاشة لا ترسل العملة الجديدة إلا ومعها
  // سعرُ صرفٍ صريح أو تصريحٌ بأن السعرَين كُتبا بها أصلاً.
  const [priceConversion, setPriceConversion] = useState('');
  const [pricesRewritten, setPricesRewritten] = useState(false);
  const { rate: marketRate } = useLatestRate(form.priceCurrency);
  const savedCurrency = (editing?.priceCurrency || 'SYP').toUpperCase();
  const currencyChanged = !!editing && form.priceCurrency !== savedCurrency;
  // البطاقاتُ هي الوضعُ الافتراضي على شاشة اللمس: أربعة وأربعون بكسلاً لا تُري
  // قطعةً صغيرة، والموظّف يميّز البضاعة بصورتها قبل اسمها. والاختيار يُحفظ
  // لأن الرجوع إلى الجدول بعد كل فتحٍ عملٌ مُملّ.
  const [view, setView] = useState<'cards' | 'table'>(() =>
    (localStorage.getItem('materials.view') === 'table' ? 'table' : 'cards'));
  const [warehouses, setWarehouses] = useState<Warehouse[]>([]);
  const [warehouseId, setWarehouseId] = useState<number | ''>('');
  const [lowOnly, setLowOnly] = useState(false);
  const [unshelved, setUnshelved] = useState(0);
  const [tick, setTick] = useState(0);
  const [scanOpen, setScanOpen] = useState(false);
  const [scanTarget, setScanTarget] = useState<'search' | 'form'>('search');
  const [zoom, setZoom] = useState<{ id: number; name: string; href: string } | null>(null);
  const posInput = useRef<HTMLInputElement>(null);

  const switchView = (next: 'cards' | 'table') => {
    setView(next);
    localStorage.setItem('materials.view', next);
  };

  const load = async () => {
    setLoading(true);
    try {
      const res = await api.get('/materials', {
        params: {
          search: applied, page, pageSize: 20,
          warehouseId: warehouseId || undefined,
          lowOnly: lowOnly || undefined,
        },
      });
      const payload = res.data?.data ?? res.data;
      setItems(payload?.data ?? []);
      setTotal(payload?.total ?? 0);
      setUnshelved(payload?.unshelved ?? 0);
      setSelected([]);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تحميل المواد');
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => { load(); }, [page, warehouseId, lowOnly, applied, tick]); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    api.get('/warehouses')
      // المستودعُ مرشِّحُ الكميّةِ لا نتائجَها: فارغٌ لسقوطِ الرحلةِ يجعلُ كلَّ رفٍّ
      // يبدو «غيرَ مخزَّنٍ»، فتُطلَبُ بضاعةٌ موجودةٌ فعلاً في مستودعٍ آخرَ.
      .then((res) => { setWarehouses(res.data?.data ?? []); noteRead('المستودعات'); })
      .catch((err) => { noteUnread('المستودعات', err); setWarehouses([]); });
  }, []);

  // المسحُ سؤالٌ مباشر لا فلترٌ نصّي: رقمٌ مطابقٌ لمادةٍ واحدة يفتح بطاقتها فوراً،
  // وحين لا يعرفه النظام يبقى في صندوق البحث ليرى الموظّف ما يشبهه — فالصمتُ
  // «لا شيء» كذبٌ مرتين: قد يكون الرقمُ في رفٍّ آخر أو بحرفٍ زائد.
  const onScan = async (code: string) => {
    setScanOpen(false);
    setError('');
    // الالتقاطُ من البطاقة غيرُ الالتقاطِ من البحث: الأولُ يثبّت رقماً على ملصقة،
    // والثاني يسأل «أين هذه في المخزون» — فلا يُمسّ حقلٌ ولا قائمةُ نتائجه.
    if (scanTarget === 'form') {
      setForm({ ...form, barcode: code });
      setAutoBarcode(false);
      setBarcodeShapeHint('');
      return;
    }
    try {
      const res = await api.get(`/materials/by-barcode/${encodeURIComponent(code)}`);
      const found = res.data?.data as Material | undefined;
      if (found?.id) {
        setSearch('');
        setApplied('');
        setSuccess(`مادةٌ واحدة بالرقم ${code} — فُتحت بطاقتها`);
        openEdit(found);
        return;
      }
    } catch {
      // لا مطابقة تامّة: البحثُ النصّي هو الجواب التالي.
    }
    setSearch(code);
    setApplied(code);
    setPage(1);
    setTick((t) => t + 1);
    setError(`لا مادة بالرقم ${code} — هذه ما يشبهه في المخزون`);
  };

  const openZoom = (m: Material) => {
    materialImageHref(m.id).then((href) => {
      if (href) setZoom({ id: m.id, name: m.name, href });
    });
  };

  const openScan = (target: 'search' | 'form') => {
    setScanTarget(target);
    setScanOpen(true);
  };

  const runSearch = () => {    setApplied(search.trim());
    setPage(1);
    setTick((t) => t + 1);
  };

  // MUI يعدّ الفراغ «لا اختيار» فلا يعرض تسميةَ المنتقى المقفل: بلا هذا تُغلق
  // القائمة على مستطيلٍ أصمّ ويظن المستخدم أنّ الرفوف لم تُحمَّل.
  const warehouseLabel = (id: number) => {
    const w = warehouses.find((x) => x.id === id);
    return w ? `${w.name}${w.isMain ? ' (رئيسي)' : ''}` : `رفّ ${id}`;
  };
  const warehouseName = warehouseId === '' ? 'كل المستودعات' : warehouseLabel(warehouseId);
  const shelfQty = (m: Material) => (m.warehouseQuantity === null || m.warehouseQuantity === undefined
    ? null : m.warehouseQuantity);

  const openCreate = () => {
    setEditing(null);
    setForm({ ...emptyForm });
    setAutoBarcode(false);
    setBarcodeShapeHint('');
    setPriceConversion('');
    setPricesRewritten(false);
    setDialogOpen(true);
  };

  const openEdit = (m: Material) => {
    setEditing(m);
    setForm({
      code: m.code || '',
      name: m.name,
      unit: m.unit || 'قطعة',
      category: m.category || '',
      modelNumber: m.modelNumber || '',
      barcode: m.barcode || '',
      // صفرُ البطاقةِ القديمةِ جهلٌ لا مجانٌ، فلا يُعبَّأُ في المربّعِ رقماً يبدو مقصوداً:
      // الفارغُ معناهُ «لم تُكتَبْ»، والمكتوبُ وحدَهُ ما يذهَبُ إلى الدفترِ.
      costPrice: Number(m.costPrice) > 0 ? String(m.costPrice) : '',
      sellPrice: String(m.sellPrice ?? 0),
      quantity: String(m.quantity ?? 0),
      minStockAlert: String(m.minStockAlert ?? 5),
      description: m.description || '',
      priceCurrency: (m.priceCurrency || 'SYP').toUpperCase(),
      // الليرةُ المحسوبةُ تُعرَضُ تلميحاً في الحقلِ لا قيمةً محفوظةً: لو دُفِعَ الرقمُ
      // المحسوبُ كما هو لأصبحَ كلُّ فتحِ بطاقةٍ يداً كتبتْ سعرَها من جديد.
      costPriceSyp: '',
      sellPriceSyp: '',
      // اليقينُ المحفوظُ يُعرَضُ كما هوَ، والشاهدُ لا يُعبَّأُ في الخانةِ: من رأى
      // «فاتورةَ موردٍ ١٢» مكتوبةً له أنْ يظنَّ أنَّها تشهدُ لرقمٍ جديدٍ هو لم يقرأْها.
      costConfidence: m.costConfidence || 'Unknown',
      costReference: '',
    });
    setDialogOpen(true);
    setImagePreview('');
    setAutoBarcode(false);
    setBarcodeShapeHint('');
    setPriceConversion('');
    setPricesRewritten(false);
    // الصورة لا تُرسل مع القائمة (حجماً)، فتُطلب وحدها عند فتح البطاقة
    if (m.hasImage) {
      api.get(`/materials/${m.id}`)
        .then((res) => setImagePreview(res.data?.data?.image || ''))
        .catch(() => undefined);
    }
  };

  // يدُ الليرةِ: رقمٌ واحدٌ للحقلِ في الطلبِ الواحدِ. الخادمُ يرفضُ بطاقةً تصلُ والتكلفةُ
  // مكتوبةٌ دولاراً وليرةً معاً، فالحقلُ المملوءُ يُنشِبُ أخاهُ لا يُضيفُ إليهِ.
  // والحقلُ لا يظهرُ إلا لبطاقةٍ دولاريةٍ: بطاقةُ الليرةِ رقمُها هو ليرتُها، فسطرٌ
  // ثانٍ فيها يطلبُ كتابةَ الرقمِ تحتَ الرقمِ.
  const usdCard = (form.priceCurrency || 'SYP').toUpperCase() === 'USD';
  const handCost = usdCard && Number(form.costPriceSyp) > 0;
  const handSell = usdCard && Number(form.sellPriceSyp) > 0;
  const liraHandBlocked = currencyChanged || !marketRate;
  const liraHandBlockNote = currencyChanged
    ? 'حوِّلِ العملةَ أولاً ثم أعدِ التسعيرَ بالليرةِ — لا يُقبلُ طلبٌ يغيِّرُ العملةِ ويدُهُ تكتبُ ليرةً'
    : !marketRate
      ? 'لا سعرَ صرفٍ مسجَّلاً اليومَ، فلا تُترجَمُ ليرةٌ إلى دولارِ البطاقةِ'
      : '';

  const save = async () => {
    try {
      // الخانةُ الفارغةُ «لم تُكتَبْ» لا «صفرٌ»: من فتحَ بطاقةً بمئةٍ ومسحَ رقمَها وضغطَ
      // حفظَ فقدَ محَا شاهدَها لا أدخَلَ ثمنَهَا، فغيابُ التكلفةِ يُعلَنُ ولا يُمَّلُ صفراً.
      // المحوُ نفسها إجراءٌ صريحٌ: لا يمرُّ حتى يُؤكَّدَ لأنَّهُ يُسقِطُ يقيناً محفوظاً.
      const statedCost = form.costPrice.trim();
      const typedCost = statedCost === '' || !Number.isFinite(Number(statedCost)) ? null : Number(statedCost);
      const storedCost = Number(editing?.costPrice) || 0;
      const wipingCost = !!editing && !handCost && storedCost > 0 && typedCost === null;
      if (wipingCost) {
        const agreed = await ask(
          `بطاقةُ «${editing?.name}» تحملُ تكلفةَ ${priced(storedCost, editing?.priceCurrency || 'SYP')} ومربّعُها فارغٌ. ` +
          'حفظُها كذلكَ يُمحو الرقمَ من الدفترِ ويصيرُ ثمنُها مجهولاً لا مجاناً، فلا يُبنى عليهِ ربحٌ ولا تقييمُ رفٍّ.',
          { danger: true, title: 'محوُ تكلفةٍ محفوظةٍ', confirmText: 'امحُ وسمِّها مجهولةً' },
        );
        if (!agreed) return;
      }
      const body: Record<string, unknown> = {
        code: form.code || null,
        name: form.name,
        unit: form.unit,
        category: form.category || null,
        modelNumber: form.modelNumber || null,
        barcode: form.barcode || null,
        quantity: Number(form.quantity) || 0,
        minStockAlert: Number(form.minStockAlert) || 5,
        description: form.description || null,
        priceCurrency: form.priceCurrency,
        // اليقينُ يُرسَلُ معَ الرقمِ لا بعدَهُ: رقمٌ يصلُ بلا وسمٍ يقرَأُهُ الدفترُ
        // مجهولاً، ومن وسَمَهُ «مؤكدةً» بلا ورقةٍ يردُّهُ الخادمُ لا تُلمَّلُ لهُ واحدةٌ.
        costConfidence: form.costConfidence || null,
        costSourceReference: form.costReference.trim() || null,
      };
      // البطاقةُ القائمةُ وحدها تقبلُ يدَ الليرةِ (UpdateMaterialDto)، فالمادةُ الجديدةُ
      // تُسعَّرُ بعملةِها ثم تُعادُ البطاقةُ لتلمسَ الليرةَ.
      if (editing && handCost) body.costPriceSyp = Number(form.costPriceSyp);
      else if (wipingCost) { body.costPrice = 0; body.costConfidence = 'Unknown'; }
      else if (typedCost !== null) body.costPrice = typedCost;
      if (editing && handSell) body.sellPriceSyp = Number(form.sellPriceSyp);
      else body.sellPrice = Number(form.sellPrice) || 0;
      if (currencyChanged) {
        if (pricesRewritten) body.pricesRewritten = true;
        else body.priceConversionRate = Number(priceConversion) || null;
      }
      if (editing) {
        await api.put(`/materials/${editing.id}`, body);
        setSuccess('تم تحديث بطاقة المادة');
      } else {
        const created = await api.post('/materials', body);
        setSuccess('تم إنشاء بطاقة المادة');
        // بذرةُ الرقم معرّفُ المادة، فلا رقمَ لبطاقةٍ قبل إنشائها: يُولَّد هنا فور
        // الحفظ ويبقى هو هو في كل إعادةِ طبعٍ للملصقة.
        const newId = created.data?.data?.id;
        if (autoBarcode && newId) {
          try {
            const gen = await api.post(`/materials/${newId}/barcode`);
            setSuccess(`تم إنشاء بطاقة المادة — باركودها ${gen.data?.data?.barcode ?? ''}`);
          } catch (e: any) {
            setError(e.response?.data?.message || 'حُفظت البطاقة، وتعذّر توليد الباركود');
          }
        }
      }
      setDialogOpen(false);
      setAutoBarcode(false);
      setBarcodeShapeHint('');
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل الحفظ');
    }
  };

  const adjustStock = async () => {
    if (!editing) return;
    try {
      await api.post(`/materials/${editing.id}/adjust-stock`, {
        mode: stockForm.mode,
        quantity: Number(stockForm.quantity),
        notes: stockForm.notes || null,
        // الرفُّ المختارُ على الشاشة هو الرفُّ المعدَّل: تسويةٌ أمام موظفٍ يقف على
        // رفّ الفرع تُكتب في المستودع الرئيسي وإلا بقي الصدعُ حيث هو.
        warehouseId: warehouseId || null,
      });
      setSuccess('تم تعديل الكمية');
      setStockOpen(false);
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل تعديل الكمية');
    }
  };

  // البطاقةُ المحفوظة تولّد رقمَها عند الخادم، فملصقةٌ ضائعةٌ تُطبع من جديد بنفس
  // الرقم بلا تغيير؛ والبطاقةُ الجديدة لا معرّفَ لها بعد — والمعرّف هو البذرة —
  // فيُعرض شكلُ الرقم تلميحاً فقط ويُثبَّت الرقم الحقيقي عند الحفظ.
  const generateBarcode = async () => {
    setError('');
    if (!editing) {
      setBarcodeShapeHint(barcodeForProductId(0));
      setAutoBarcode(true);
      setSuccess('سيُثبَّت الرقمُ الداخليّ فور حفظ البطاقة');
      return;
    }
    setGenBusy(true);
    try {
      const res = await api.post(`/materials/${editing.id}/barcode`);
      const payload = res.data?.data ?? res.data;
      const code = String(payload?.barcode || '');
      setForm({ ...form, barcode: code });
      setAutoBarcode(false);
      setBarcodeShapeHint('');
      setSuccess(payload?.generated
        ? `وُلّد ${code} من معرّف البطاقة — إعادةُ الطبع تعطي الرقمَ نفسه`
        : `البطاقة تحمل أصلاً ${code} — لم يتغيّر رقمُها`);
    } catch (e: any) {
      setError(e.response?.data?.message || 'فشل توليد الباركود');
    } finally {
      setGenBusy(false);
    }
  };

  // الملصقةُ تُطبع ممّا في البطاقة لا ممّا ترسمه الشاشة: إن لم يكن رقمٌ بعد يُولَّد
  // من الخادم أولاً ويبقى على المادة، فيقرأ الماسحُ نفسَ الرقم في كل مرة.
  const labelOf = (m: Material) => `<div class="label">${priceLabelText({
    name: m.name,
    code: m.code,
    barcode: m.barcode || '',
    price: Number(m.sellPrice) || 0,
    currency: m.priceCurrency,
  })}</div>`;

  // رقمٌ ليس EAN-13 (كود مورّد قصير مثلاً) لا تُرسم له أشرطة، فتُطبع الملصقةُ باسمها
  // وسعرها فقط — تنبيهٌ لا منع، فالرقمُ نفسه ما يُمسح عند الشباك.
  const nonEanNames = (rows: Material[]) => rows
    .filter((m) => !isValidEan13(m.barcode || ''))
    .map((m) => m.name);

  const ensureBarcode = async (m: Material): Promise<Material | null> => {
    if (m.barcode) return m;
    const res = await api.post(`/materials/${m.id}/barcode`);
    const payload = res.data?.data ?? res.data;
    if (!payload?.barcode) return null;
    const next = { ...m, barcode: String(payload.barcode) };
    setItems((prev) => prev.map((x) => (x.id === m.id ? next : x)));
    return next;
  };

  const rowsForLabels = () => (selected.length
    ? items.filter((m) => selected.includes(m.id))
    : items);

  const printLabels = async (rows: Material[], width: '80mm' | 'a4') => {
    if (!rows.length) { setError('اختر مادةً واحدةً على الأقل'); return; }
    setLabelBusy(true);
    setError('');
    try {
      const ready: Material[] = [];
      const failed: string[] = [];
      for (const row of rows) {
        const withCode = await ensureBarcode(row);
        if (withCode) ready.push(withCode); else failed.push(row.name);
      }
      if (ready.length) {
        printHtml(`<div class="labels">${ready.map(labelOf).join('')}</div>`, width);
        setSuccess(`أُرسلت ${ready.length} ملصقةً إلى الطابعة${failed.length ? ` — تعذّر تجهيز ${failed.join('، ')}` : ''}`);
        const noBars = nonEanNames(ready);
        if (noBars.length) setError(`${noBars.join('، ')} — رقمُها ليس EAN-13، فالملصقةُ بلا أشرطةٍ يقرأها الماسح`);
      }
      if (failed.length) setError(`تعذّر توليد باركود لـ: ${failed.join('، ')}`);
    } catch (e: any) {
      setError(e.response?.data?.message || 'تعذّر تجهيز الملصقات — تحقق من صلاحية الباركود');
    } finally {
      setLabelAnchor(null);
      setLabelBusy(false);
    }
  };

  const posForm = () => {
    const fd = new FormData();
    if (importFile) fd.append('file', importFile, importFile.name);
    return fd;
  };

  const openImport = () => {
    setImportFile(null);
    setPreview(null);
    setError('');
    setImportOpen(true);
  };

  // المعاينة والاستيراد طلبان مستقلان: الملف يُرفع من جديد في كل مرة، فلا توجد
  // حالة وسيطة على الخادم يمكن أن تُطبَّق بغير ما عُرض على الشاشة.
  const runImport = async (apply: boolean) => {
    if (!importFile) { setError('اختر ملف قاعدة ShamTechPOS (local_pos.db)'); return; }
    setImportBusy(true);
    setError('');
    try {
      const res = await api.post('/materials/pos-import', posForm(), {
        params: { apply, updateMatched },
        headers: { 'Content-Type': 'multipart/form-data' },
      });
      setPreview(res?.data?.data ?? null);
      setSuccess(res?.data?.message || (apply ? 'تم الاستيراد' : 'تمت المعاينة'));
      if (apply) load();
    } catch (e: any) {
      setError(e.response?.data?.message || (apply ? 'فشل الاستيراد' : 'فشلت المعاينة'));
    } finally {
      setImportBusy(false);
    }
  };

  // تنبيهٌ لا منع: رقمُ مورّدٍ ليس EAN-13 يظل صالحاً للتخزين، والمكرّرُ يرفضه
  // الخادمُ وحده حين يمرّ الحفظ — لا تحكمُ به الشاشة.
  const barcodeDigits = form.barcode.replace(/\D/g, '');
  const barcodeBad = barcodeDigits.length > 0 && !isValidEan13(barcodeDigits);
  const barcodeHelper = barcodeBad
    ? 'رقمُ الباركود ليس EAN-13 صحيحاً — تحقّق من رقمِ التحقق. الحفظُ يمرّ، والمكرّرُ يرفضه الخادم'
    : isInternalBarcode(barcodeDigits)
      ? 'باركودٌ داخليٌّ (بادئة 200) من معرّف المادة — إعادةُ الطبع تعطي الرقمَ نفسه'
      : autoBarcode && !editing
        ? 'البطاقةُ الجديدة بلا معرّف بعد: يُثبَّت الرقمُ الداخليّ فور الحفظ'
        : 'فارغ = بلا باركود؛ «توليد» يعطي EAN-13 داخليّاً ببداية 200 يُعاد طبعُه بنفس الرقم'
          + (editing || !barcodeShapeHint ? '' : ' — الرقمُ الباهتُ مثالٌ على شكله لا رقمٌ يُحفظ');

  return (
    <Box>
      <Box display="flex" justifyContent="space-between" alignItems="center" mb={3} flexWrap="wrap" gap={1}>
        <Typography variant="h4" fontWeight={700}>بطاقة المادة</Typography>
        <Box display="flex" gap={1}>
          <IconButton onClick={load}><Refresh /></IconButton>
          <Button variant="outlined" startIcon={labelBusy ? <CircularProgress size={18} /> : <Print />}
            disabled={labelBusy || rowsForLabels().length === 0}
            onClick={(e) => setLabelAnchor(e.currentTarget)}>
            طباعة الملصقات{selected.length ? ` (${selected.length})` : ''}
          </Button>
          <Menu anchorEl={labelAnchor} open={Boolean(labelAnchor)} onClose={() => setLabelAnchor(null)}>
            <MenuItem onClick={() => printLabels(rowsForLabels(), 'a4')}>ورقة A4 لاصقة — ٣ ملصقاتٍ في السطر</MenuItem>
            <MenuItem onClick={() => printLabels(rowsForLabels(), '80mm')}>شريط حراري 80mm — ملصقةٌ تحت الأخرى</MenuItem>
          </Menu>
          <Button variant="outlined" startIcon={<UploadFile />} onClick={openImport}>استيراد من شام تك بوس</Button>
          <Button variant="contained" startIcon={<Add />} onClick={openCreate}>مادة جديدة</Button>
        </Box>
      </Box>

      {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
      {success && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}>{success}</Alert>}

      <Paper sx={{ p: 2, mb: 2, borderRadius: 3 }}>
        <Box display="flex" gap={1.5} alignItems="center" flexWrap="wrap">
          <TextField
            size="small"
            placeholder="بحث بالاسم / الرمز / الموديل / الباركود"
            value={search}
            onChange={(e) => setSearch(e.target.value)}
            onKeyDown={(e) => e.key === 'Enter' && runSearch()}
            InputProps={{ startAdornment: <InputAdornment position="start"><Search /></InputAdornment> }}
            sx={{ minWidth: 280, flex: '1 1 280px' }}
          />
          <Button onClick={runSearch}>بحث</Button>
          <Tooltip title="التقاط باركود بالكاميرا">
            <IconButton color="primary" onClick={() => openScan('search')}><QrCodeScanner /></IconButton>
          </Tooltip>
          <TextField
            size="small"
            select
            label="المستودع"
            value={warehouseId}
            onChange={(e) => {
              const v = e.target.value;
              setWarehouseId(v === '' ? '' : Number(v));
              setPage(1);
            }}
            SelectProps={{
              // displayEmpty شرطٌ لإظهار renderValue حين القيمة فراغ: بدونه يبقى
              // المنتقى المقفل أصمّ مهما كانت التسمية المُرجَعة.
              displayEmpty: true,
              renderValue: (v) => (v === '' ? 'كل المستودعات' : warehouseLabel(v as number)),
            }}
            sx={{ minWidth: 190 }}
          >
            <MenuItem value="">كل المستودعات</MenuItem>
            {warehouses.map((w) => (
              <MenuItem key={w.id} value={w.id}>{warehouseLabel(w.id)}</MenuItem>
            ))}
          </TextField>
          <FormControlLabel
            control={<Checkbox checked={lowOnly} onChange={(e) => { setLowOnly(e.target.checked); setPage(1); }} />}
            label="قلائل المخزون"
          />
          <Box sx={{ flex: 1 }} />
          <ButtonGroup size="small" variant="outlined">
            <Button color={view === 'cards' ? 'primary' : 'inherit'} startIcon={<ViewModule />}
              onClick={() => switchView('cards')}>بطاقات</Button>
            <Button color={view === 'table' ? 'primary' : 'inherit'} startIcon={<TableRows />}
              onClick={() => switchView('table')}>جدول</Button>
          </ButtonGroup>
        </Box>
        {warehouseId !== '' && (
          <Typography variant="caption" color="text.secondary" display="block" sx={{ mt: 1 }}>
            الكمياتُ هنا من رفّ «{warehouseName}» — {total} مادةً عليه
            {unshelved > 0 ? `، و ${unshelved} أخرى تطابق البحث في بقية الرفوف فلا تظهر في هذه القائمة` : ''}.
          </Typography>
        )}
      </Paper>

      <Paper sx={{ borderRadius: 3 }}>
        {loading ? (
          <Box p={6} textAlign="center"><CircularProgress /></Box>
        ) : view === 'cards' ? (
          <Grid container spacing={1.5} sx={{ p: 2 }}>
            {items.length === 0 && (
              <Grid item xs={12}>
                <Typography align="center" color="text.secondary" sx={{ py: 4 }}>لا توجد مواد بهذه الشروط</Typography>
              </Grid>
            )}
            {items.map((m) => (
              <Grid item xs={12} sm={6} md={4} lg={3} key={m.id}>
                <Card variant="outlined" sx={{ height: '100%', display: 'flex', flexDirection: 'column' }}>
                  <CardActionArea
                    onClick={() => openEdit(m)}
                    sx={{ display: 'flex', flexDirection: 'column', alignItems: 'stretch', flexGrow: 1, p: 1.5 }}
                  >
                    <Box display="flex" justifyContent="space-between" alignItems="flex-start">
                      <Box sx={{ minWidth: 0 }}>
                        <Typography fontWeight={700} noWrap title={m.name}>{m.name}</Typography>
                        <Typography variant="caption" color="text.secondary" fontFamily="monospace" noWrap>
                          {m.code || m.barcode || '—'}
                        </Typography>
                      </Box>
                      {/* النقرُ على المربّع اختيارٌ للملصقة لا فتحُ للبطاقة، وإلا خرجت
                          الشاشةُ من تحت يد الموظّف في منتصف التحديد. */}
                      <Box onClick={(e) => e.stopPropagation()} sx={{ mt: -0.5, mr: -0.5 }}>
                        <Checkbox
                          size="small"
                          checked={selected.includes(m.id)}
                          onChange={(e) => setSelected((prev) => (
                            e.target.checked ? [...prev, m.id] : prev.filter((id) => id !== m.id)
                          ))}
                        />
                      </Box>
                    </Box>
                    <Box sx={{ mt: 1, display: 'flex', justifyContent: 'center' }}>
                      <ImageThumbnail
                        id={m.id}
                        hasImage={m.hasImage}
                        width="100%"
                        height={168}
                        onClick={() => openZoom(m)}
                        title="اضغط لرؤية الصورة كاملة"
                      />
                    </Box>
                    <Box display="flex" justifyContent="space-between" alignItems="flex-start" mt={1.5}>
                      <PriceMirror
                        price={m.sellPrice}
                        currency={m.priceCurrency}
                        liraValue={m.sellPriceSyp}
                        manual={manualPrice(m.priceManualOverride)}
                        strong
                      />
                      <Box display="flex" alignItems="center" gap={0.5}>
                        {m.isLowStock && <WarningAmber color="warning" fontSize="small" />}
                        <Typography variant="body2">
                          {shelfQty(m) === null
                            ? `${m.quantity} ${m.unit || 'قطعة'}`
                            : `${shelfQty(m)} على الرفّ — ${m.quantity} للشركة`}
                        </Typography>
                      </Box>
                    </Box>
                    {m.barcode && (
                      <Typography variant="caption" color="text.disabled" fontFamily="monospace" dir="ltr" noWrap>
                        {m.barcode}
                      </Typography>
                    )}
                    {!m.isActive && <Chip size="small" label="معطل" color="default" sx={{ mt: 0.5, alignSelf: 'flex-start' }} />}
                  </CardActionArea>
                  <Box display="flex" gap={0.5} px={1} pb={1}>
                    <Tooltip title={m.barcode ? 'طباعة ملصقة هذه المادة' : 'توليد باركود وطباعة الملصقة'}>
                      <IconButton size="small" disabled={labelBusy} onClick={() => printLabels([m], '80mm')}>
                        <QrCode2 fontSize="small" />
                      </IconButton>
                    </Tooltip>
                    <IconButton size="small" onClick={() => openEdit(m)}><Edit fontSize="small" /></IconButton>
                    <Button size="small" onClick={() => {
                      setEditing(m);
                      setStockForm({ mode: 'Add', quantity: '', notes: '' });
                      setStockOpen(true);
                    }}>كمية</Button>
                  </Box>
                </Card>
              </Grid>
            ))}
          </Grid>
        ) : (
          <Table size="small">
            <TableHead>
              <TableRow>
                <TableCell padding="checkbox">
                  <Checkbox
                    checked={items.length > 0 && selected.length === items.length}
                    indeterminate={selected.length > 0 && selected.length < items.length}
                    onChange={(e) => setSelected(e.target.checked ? items.map((m) => m.id) : [])}
                  />
                </TableCell>
                <TableCell>الرمز</TableCell>
                <TableCell>الاسم</TableCell>
                <TableCell>الفئة</TableCell>
                <TableCell>الوحدة</TableCell>
                <TableCell align="right">تكلفة</TableCell>
                <TableCell align="right">بيع</TableCell>
                {warehouseId !== '' && <TableCell align="right">على الرفّ</TableCell>}
                <TableCell align="right">الكمية</TableCell>
                <TableCell>الحالة</TableCell>
                <TableCell align="center">إجراءات</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {items.length === 0 ? (
                <TableRow><TableCell colSpan={warehouseId !== '' ? 11 : 10} align="center">لا توجد مواد</TableCell></TableRow>
              ) : items.map((m) => (
                <TableRow key={m.id} hover selected={selected.includes(m.id)}>
                  <TableCell padding="checkbox">
                    <Checkbox
                      checked={selected.includes(m.id)}
                      onChange={(e) => setSelected((prev) => (
                        e.target.checked ? [...prev, m.id] : prev.filter((id) => id !== m.id)
                      ))}
                    />
                  </TableCell>
                  <TableCell><Typography fontFamily="monospace">{m.code || '—'}</Typography></TableCell>
                  <TableCell>
                    <Box display="flex" alignItems="center" gap={1}>
                      <ImageThumbnail id={m.id} hasImage={m.hasImage} size={64} onClick={() => openZoom(m)}
                        title="اضغط لرؤية الصورة كاملة" />
                      <Box sx={{ minWidth: 0 }}>
                        <Typography noWrap title={m.name}>{m.name}</Typography>
                        {m.barcode && (
                          <Typography variant="caption" color="text.disabled" fontFamily="monospace" noWrap dir="ltr">
                            {m.barcode}
                          </Typography>
                        )}
                      </Box>
                    </Box>
                  </TableCell>
                  <TableCell>{m.category || '—'}</TableCell>
                  <TableCell>{m.unit || 'قطعة'}</TableCell>
                  <TableCell align="right">
                    <CostTrust m={m} />
                  </TableCell>
                  <TableCell align="right">
                    <PriceMirror
                      price={m.sellPrice}
                      currency={m.priceCurrency}
                      liraValue={m.sellPriceSyp}
                      manual={manualPrice(m.priceManualOverride)}
                    />
                  </TableCell>
                  {warehouseId !== '' && <TableCell align="right">{shelfQty(m) ?? '—'}</TableCell>}
                  <TableCell align="right">
                    <Box display="flex" alignItems="center" justifyContent="flex-end" gap={0.5}>
                      {m.isLowStock && <WarningAmber color="warning" fontSize="small" />}
                      {m.quantity}
                    </Box>
                  </TableCell>
                  <TableCell>
                    <Chip size="small" label={m.isActive ? 'نشط' : 'معطل'} color={m.isActive ? 'success' : 'default'} />
                  </TableCell>
                  <TableCell align="center">
                    <Tooltip title={m.barcode ? 'طباعة ملصقة هذه المادة' : 'توليد باركود وطباعة الملصقة'}>
                      <IconButton size="small" disabled={labelBusy} onClick={() => printLabels([m], '80mm')}>
                        <QrCode2 fontSize="small" />
                      </IconButton>
                    </Tooltip>
                    <IconButton size="small" onClick={() => openEdit(m)}><Edit fontSize="small" /></IconButton>
                    <Button size="small" onClick={() => {
                      setEditing(m);
                      setStockForm({ mode: 'Add', quantity: '', notes: '' });
                      setStockOpen(true);
                    }}>كمية</Button>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        )}
        <Box p={2} display="flex" justifyContent="space-between">
          <Typography variant="body2">الإجمالي: {total}</Typography>
          <Box>
            <Button disabled={page <= 1} onClick={() => setPage(p => p - 1)}>السابق</Button>
            <Button disabled={page * 20 >= total} onClick={() => setPage(p => p + 1)}>التالي</Button>
          </Box>
        </Box>
      </Paper>

      <Dialog open={dialogOpen} onClose={() => setDialogOpen(false)} maxWidth="md" fullWidth>
        <DialogTitle>{editing ? 'تعديل بطاقة مادة' : 'بطاقة مادة جديدة'}</DialogTitle>
        <DialogContent>
          <Grid container spacing={2} sx={{ mt: 0.5 }}>
            <Grid item xs={4}><TextField fullWidth label="الرمز" value={form.code} onChange={(e) => setForm({ ...form, code: e.target.value })} helperText="فارغ = توليد تلقائي" /></Grid>
            <Grid item xs={8}><TextField fullWidth required label="الاسم" value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} /></Grid>
            <Grid item xs={4}><TextField fullWidth label="الوحدة" value={form.unit} onChange={(e) => setForm({ ...form, unit: e.target.value })} /></Grid>
            <Grid item xs={4}><TextField fullWidth label="الفئة" value={form.category} onChange={(e) => setForm({ ...form, category: e.target.value })} /></Grid>
            <Grid item xs={4}><TextField fullWidth label="الموديل" value={form.modelNumber} onChange={(e) => setForm({ ...form, modelNumber: e.target.value })} /></Grid>
            <Grid item xs={4}>
              <TextField
                fullWidth
                label="الباركود"
                value={form.barcode}
                onChange={(e) => {
                  setForm({ ...form, barcode: e.target.value });
                  // رقمٌ يكتبه الموظّف يُترك كما هو: لا يُولَّد بعده رقمٌ يبدّله
                  if (e.target.value) setAutoBarcode(false);
                }}
                placeholder={editing ? '' : barcodeShapeHint}
                helperText={barcodeHelper}
                FormHelperTextProps={barcodeBad ? { sx: { color: 'warning.main' } } : undefined}
                InputProps={{
                  endAdornment: (
                    <InputAdornment position="end">
                      <Tooltip title="التقاط باركود الملصقة بالكاميرا">
                        <IconButton size="small" edge="end" onClick={() => openScan('form')}>
                          <QrCodeScanner fontSize="small" />
                        </IconButton>
                      </Tooltip>
                      <Tooltip title="توليد باركود EAN-13 داخلي">
                        <IconButton size="small" edge="end" onClick={generateBarcode} disabled={genBusy}>
                          {genBusy ? <CircularProgress size={16} /> : <AutoFixHigh fontSize="small" />}
                        </IconButton>
                      </Tooltip>
                    </InputAdornment>
                  ),
                }}
              />
            </Grid>
            <Grid item xs={4}>
              <TextField
                fullWidth
                select
                label="عملةُ السعرين"
                value={form.priceCurrency}
                onChange={(e) => setForm({ ...form, priceCurrency: e.target.value })}
                helperText={
                  currencyChanged
                    ? `البطاقة محفوظة بـ${currencyLabel(savedCurrency)} — لا تُحفظ العملة الجديدة بلا تحويلٍ أو تصريح`
                    : 'البضاعة تُسعَّر بالدولار أو الليرة، والدفاترُ كلها ليرة'
                }
              >
                {PRICE_CURRENCIES.map((c) => (
                  <MenuItem key={c} value={c}>{currencyLabel(c)}</MenuItem>
                ))}
              </TextField>
            </Grid>
            <Grid item xs={4}>
              <TextField
                fullWidth type="number" label="سعر التكلفة" value={form.costPrice}
                onChange={(e) => setForm({ ...form, costPrice: e.target.value })}
                disabled={handCost}
                helperText={handCost ? 'يدُكَ كتبتْ التكلفةَ بالليرةِ أسفلَ، فدولارُها يُحسَبُ منهُ'
                  : 'فارغٌ = ثمنٌ لم يُسجَّلْ، لا بضاعةٌ مجاناً'}
                InputProps={{ endAdornment: <InputAdornment position="end">{currencySymbol(form.priceCurrency)}</InputAdornment> }}
              />
            </Grid>
            <Grid item xs={4}>
              <TextField
                fullWidth type="number" label="سعر البيع" value={form.sellPrice}
                onChange={(e) => setForm({ ...form, sellPrice: e.target.value })}
                disabled={handSell}
                helperText={handSell ? 'يدُكَ كتبتْ سعرَ البيعِ بالليرةِ أسفلَ، فدولارُهُ يُحسَبُ منهُ' : undefined}
                InputProps={{ endAdornment: <InputAdornment position="end">{currencySymbol(form.priceCurrency)}</InputAdornment> }}
              />
            </Grid>
            {/* بطاقةُ الليرةِ لا تحتاجُ هذا السطرَ: رقمُها هو ليرتُها. الحقلُ هنا يُقرِّبُ
                الموظّفَ من حالةٍ واحدةٍ — رفٌّ يُسعَّرُ بما يسمعُهُ الزبونُ لا بما يوازيهِ
                الدولارُ في رأسِ المُسعِّرِ — وشارةُ «كُتِبَ يدوياً» تبقى أثرَها بعدَ الحفظ. */}
            {editing && usdCard && (
              <>
                <Grid item xs={4}>
                  <TextField
                    fullWidth type="number" label="تكلفةُ الليرةِ (باليدِ)" value={form.costPriceSyp}
                    onChange={(e) => setForm({ ...form, costPriceSyp: e.target.value })}
                    disabled={liraHandBlocked}
                    helperText={liraHandBlockNote || (marketRate ? `يُحسَبُ دولارُها على ${priced(marketRate, 'SYP')}` : undefined)}
                    InputProps={{ endAdornment: <InputAdornment position="end">{currencySymbol('SYP')}</InputAdornment> }}
                  />
                </Grid>
                <Grid item xs={4}>
                  <TextField
                    fullWidth type="number" label="بيعُ الليرةِ (باليدِ)" value={form.sellPriceSyp}
                    onChange={(e) => setForm({ ...form, sellPriceSyp: e.target.value })}
                    disabled={liraHandBlocked}
                    helperText={liraHandBlockNote || 'الخادمُ يحفظُ دولارَها ويوسمُ البطاقةَ أنَّ ليرتَها قرارُ موظفٍ لا سوقٌ'}
                    InputProps={{ endAdornment: <InputAdornment position="end">{currencySymbol('SYP')}</InputAdornment> }}
                  />
                </Grid>
              </>
            )}
            {/* يقينُ الثمنِ ليسَ زينةً تحتَ الرقمِ: البطاقةُ التي تُقرَأُ «مؤكدةً» يدخلُ
                هامشُها في ربحٍ يُوقَّعُ عليهِ، والتي تُقرَأُ «تقديريةً» يبقى ربحُها معلَّقاً.
                ولا ترقيةَ تلقائيّةً — من فتحَ بطاقةً قديمةً وحفظَها كما هيَ لا يوقّعُ على
                رقمٍ لم يسمْ مصدرَهُ، ومن أرَادَ التوقيعَ سمَّى الورقةَ بخانتِها. */}
            <Grid item xs={12}>
              <Box sx={{ display: 'flex', gap: 1.5, alignItems: 'center', flexWrap: 'wrap' }}>
                <Typography variant="body2" color="text.secondary" sx={{ fontWeight: 700 }}>
                  يقينُ ثمنِ الشراءِ
                </Typography>
                <ToggleButtonGroup
                  size="small"
                  exclusive
                  value={form.costConfidence || null}
                  onChange={(_, next) => setForm({ ...form, costConfidence: next || '' })}
                >
                  {Object.entries(COST_CERTAINTY).map(([key, meta]) => (
                    <ToggleButton key={key} value={key} color={meta.color === 'default' ? 'standard' : meta.color}>
                      {meta.label}
                    </ToggleButton>
                  ))}
                </ToggleButtonGroup>
                {editing?.costBasis && (
                  <Chip size="small" variant="outlined" label={`المحفوظُ: ${editing.costBasis}`} />
                )}
              </Box>
              <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 0.5 }}>
                {COST_CERTAINTY[form.costConfidence]?.note
                  || 'لا وسمَ مُرسَلٌ: يبقى اليقينُ كما هوَ على البطاقةِ، والفراغُ «لا تُبدِّلْ» لا «اجعلْها مؤكدةً»'}
              </Typography>
            </Grid>
            {form.costConfidence === 'Confirmed' && (
              <Grid item xs={12}>
                <TextField
                  fullWidth label="المستندُ الذي يقومُ عليهِ الرقمُ" value={form.costReference}
                  onChange={(e) => setForm({ ...form, costReference: e.target.value })}
                  placeholder="رقمُ فاتورةِ موردٍ، أو ورقةُ جردٍ موقَّعةٌ، أو مصدرٌ مسمّىً"
                  helperText="بلا هذا الاسمِ يردُّ الخادمُ التأكيدَ: رقمٌ لا ورقةَ خلفَهُ تقديرٌ لا يقينٌ"
                  error={!form.costReference.trim()}
                />
              </Grid>
            )}
            {currencyChanged && (
              <>
                <Grid item xs={4}>
                  <TextField
                    fullWidth type="number" label="ليرةٌ لكل دولار (تحويلُ السعرين)"
                    value={priceConversion} placeholder={marketRate ? String(marketRate) : 'لا سعرٍ مسجَّل'}
                    onChange={(e) => setPriceConversion(e.target.value)}
                    disabled={pricesRewritten}
                    helperText={marketRate ? `آخر سعرٍ مسجَّل: ${Number(marketRate).toLocaleString('ar-SY')}` : 'سجّله من شاشة الصناديق أولاً'}
                  />
                </Grid>
                <Grid item xs={8}>
                  <FormControlLabel
                    control={
                      <Checkbox
                        checked={pricesRewritten}
                        onChange={(e) => setPricesRewritten(e.target.checked)}
                      />
                    }
                    label={`السعران بالأعلى مكتوبان أصلاً بـ${currencyLabel(form.priceCurrency)}، فلا تضربهما في سعرِ صرف`}
                  />
                </Grid>
              </>
            )}
            {!editing && (
              <Grid item xs={4}><TextField fullWidth type="number" label="الكمية الافتتاحية" value={form.quantity} onChange={(e) => setForm({ ...form, quantity: e.target.value })} /></Grid>
            )}
            <Grid item xs={4}><TextField fullWidth type="number" label="حد التنبيه" value={form.minStockAlert} onChange={(e) => setForm({ ...form, minStockAlert: e.target.value })} /></Grid>
            <Grid item xs={12}><TextField fullWidth multiline rows={2} label="الوصف" value={form.description} onChange={(e) => setForm({ ...form, description: e.target.value })} /></Grid>
            {editing && imagePreview && (
              <Grid item xs={12}>
                <Box display="flex" alignItems="center" gap={2}>
                  <Box
                    component="img"
                    src={imagePreview}
                    alt={form.name}
                    onClick={() => setZoom({ id: editing.id, name: form.name, href: imagePreview })}
                    title="اضغط لرؤية الصورة كاملة"
                    sx={{
                      width: 200, height: 200, objectFit: 'contain', cursor: 'zoom-in',
                      border: 1, borderColor: 'divider', borderRadius: 2, bgcolor: 'grey.100',
                    }}
                  />
                  <Typography variant="body2" color="text.secondary">
                    صورة المادة (تأتي مع استيراد شام تك بوس، وتظهر لعملائك في الكتالوج).
                  </Typography>
                </Box>
              </Grid>
            )}
          </Grid>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setDialogOpen(false)}>إلغاء</Button>
          <Button variant="contained" onClick={save}>حفظ</Button>
        </DialogActions>
      </Dialog>

      <Dialog open={stockOpen} onClose={() => setStockOpen(false)} maxWidth="xs" fullWidth>
        <DialogTitle>تعديل كمية — {editing?.name}</DialogTitle>
        <DialogContent>
          <Typography variant="caption" color="text.secondary" display="block" sx={{ mb: 1 }}>
            {warehouseId !== ''
              ? `الرفّ: ${warehouseName} — التسويةُ تُكتب عليه وحده`
              : 'بلا رفٍّ محدد: تُكتب التسوية في مستودع مركزك الافتراضي'}
          </Typography>
          <Grid container spacing={2} sx={{ mt: 0.5 }}>
            <Grid item xs={12}>
              <TextField fullWidth select label="العملية" value={stockForm.mode} onChange={(e) => setStockForm({ ...stockForm, mode: e.target.value })}>
                <MenuItem value="Add">إضافة</MenuItem>
                <MenuItem value="Subtract">طرح</MenuItem>
                <MenuItem value="Set">تعيين قيمة</MenuItem>
              </TextField>
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth type="number" label="الكمية" value={stockForm.quantity} onChange={(e) => setStockForm({ ...stockForm, quantity: e.target.value })} />
            </Grid>
            <Grid item xs={12}>
              <TextField fullWidth label="ملاحظات" value={stockForm.notes} onChange={(e) => setStockForm({ ...stockForm, notes: e.target.value })} />
            </Grid>
          </Grid>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setStockOpen(false)}>إلغاء</Button>
          <Button variant="contained" onClick={adjustStock}>تطبيق</Button>
        </DialogActions>
      </Dialog>

      <Dialog open={importOpen} onClose={() => { if (!importBusy) setImportOpen(false); }} maxWidth="lg" fullWidth>
        <DialogTitle>استيراد المواد من شام تك بوس</DialogTitle>
        <DialogContent>
          <input
            ref={posInput}
            type="file"
            hidden
            accept=".db,.sqlite,.sqlite3,.db3"
            onChange={(e) => { setImportFile(e.target.files?.[0] ?? null); setPreview(null); }}
          />
          <Alert severity="info" sx={{ mb: 2 }}>
            اختر ملف قاعدة البيانات نفسه (عادةً <b>local_pos.db</b>) — لا اختصار البرنامج ولا ملف ‎.exe.
            المعاينة لا تحفظ شيئاً، والباركود هو ما يفرّق المادة عن غيرها عند التكرار. عاين الملف أولاً ليتاح زر «تطبيق الاستيراد».
          </Alert>

          <Box display="flex" alignItems="center" gap={2} flexWrap="wrap" mb={2}>
            <Button variant="outlined" startIcon={<UploadFile />} onClick={() => posInput.current?.click()}>
              اختر ملف القاعدة
            </Button>
            <Typography variant="body2" color="text.secondary">
              {importFile ? `${importFile.name} — ${(importFile.size / 1024 / 1024).toFixed(2)} ميغابايت` : 'لم يُختر ملف بعد'}
            </Typography>
            <FormControlLabel
              control={<Checkbox checked={updateMatched} onChange={(e) => setUpdateMatched(e.target.checked)} />}
              label="حدّث الموجودة (الكمية والسعر والوصف والصورة)"
            />
          </Box>

          {importBusy && <LinearProgress sx={{ mb: 2 }} />}

          {preview && (
            <>
              <Box display="flex" gap={1} flexWrap="wrap" mb={1}>
                <Chip size="small" label={`الأسطر: ${preview.total}`} variant="outlined" />
                <Chip size="small" color="success" variant="outlined"
                  label={preview.applied ? `مُنشأ: ${preview.created}` : `جديدة: ${preview.willCreate}`} />
                <Chip size="small" color="info" variant="outlined"
                  label={preview.applied ? `محدَّث: ${preview.updated}` : `قابلة للتحديث: ${preview.willUpdate}`} />
                <Chip size="small" variant="outlined" label={`متجاهَلة: ${preview.skipped}`} />
                <Chip size="small" variant="outlined"
                  label={preview.applied ? `صور مكتوبة: ${preview.imagesWritten}` : `صور: ${preview.imagesFound}`} />
              </Box>
              <Box display="flex" gap={1} flexWrap="wrap" mb={1}>
                <Chip size="small" label={preview.hasImagesTable ? 'جدول الصور موجود' : 'لا جدول صور في هذا الملف'} variant="outlined" />
                <Chip size="small" label={preview.hasDescriptionColumn ? 'عمود الوصف موجود' : 'لا عمود وصف في هذا الملف'} variant="outlined" />
                {preview.ambiguousNames > 0 && (
                  <Chip size="small" color="warning" variant="outlined"
                    label={`${preview.ambiguousNames} اسم مكرر في القاعدة يُترك للمراجعة`} />
                )}
                {preview.unpriced > 0 && (
                  <Chip size="small" color="warning" variant="outlined"
                    label={`${preview.unpriced} بلا سعر بيع`} />
                )}
                {preview.unparsedNumbers > 0 && (
                  <Chip size="small" color="error" variant="outlined"
                    label={`${preview.unparsedNumbers} قيمة رقمية لم تُقرأ`} />
                )}
              </Box>
              {preview.warnings.map((w, i) => (
                <Alert key={i} severity="warning" sx={{ mb: 1 }}>{w}</Alert>
              ))}
              {preview.rowsTruncated && (
                <Typography variant="caption" color="text.secondary" display="block" sx={{ mb: 1 }}>
                  تُعرض أول 500 سطراً فقط؛ الاستيراد يشمل كل الأسطر.
                </Typography>
              )}
              <Box sx={{ maxHeight: 380, overflow: 'auto', border: 1, borderColor: 'divider', borderRadius: 2 }}>
                <Table size="small" stickyHeader>
                  <TableHead>
                    <TableRow>
                      <TableCell>#</TableCell>
                      <TableCell>الاسم</TableCell>
                      <TableCell>الباركود</TableCell>
                      <TableCell align="right">تكلفة</TableCell>
                      <TableCell align="right">بيع</TableCell>
                      <TableCell align="right">الكمية</TableCell>
                      <TableCell>المصير</TableCell>
                      <TableCell>ملاحظة</TableCell>
                    </TableRow>
                  </TableHead>
                  <TableBody>
                    {preview.rows.map((r) => (
                      <TableRow key={r.row} hover>
                        <TableCell>{r.row}</TableCell>
                        <TableCell>{r.name || '—'}</TableCell>
                        <TableCell><Typography fontFamily="monospace">{r.barcode || '—'}</Typography></TableCell>
                        <TableCell align="right">{Number(r.cost).toLocaleString()}</TableCell>
                        <TableCell align="right">{Number(r.price).toLocaleString()}</TableCell>
                        <TableCell align="right">
                          {r.action === 'update' && r.oldStock !== undefined && r.oldStock !== r.stock
                            ? `${r.oldStock} ← ${r.stock}`
                            : r.stock}
                        </TableCell>
                        <TableCell>
                          <Chip size="small" label={(ACTION[r.action] || ACTION.skip).label} color={(ACTION[r.action] || ACTION.skip).color} />
                        </TableCell>
                        <TableCell>
                          <Typography variant="caption" color="text.secondary">
                            {[r.reason, r.imageNote].filter(Boolean).join(' — ') || (r.imageBytes ? `صورة ${(r.imageBytes / 1024).toFixed(0)} ك.ب` : '')}
                          </Typography>
                        </TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              </Box>
            </>
          )}
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setImportOpen(false)} disabled={importBusy}>إغلاق</Button>
          <Button onClick={() => runImport(false)} disabled={importBusy || !importFile}>معاينة</Button>
          <Button
            variant="contained"
            color="warning"
            onClick={() => runImport(true)}
            disabled={importBusy || !importFile || (preview?.applied ?? false) || ((preview?.willCreate ?? 0) + (preview?.willUpdate ?? 0) === 0)}
          >
            تطبيق الاستيراد
          </Button>
        </DialogActions>
      </Dialog>

      <BarcodeScanner open={scanOpen} onClose={() => setScanOpen(false)} onDetected={onScan} />

      <Dialog open={Boolean(zoom)} onClose={() => setZoom(null)} maxWidth="md" fullWidth>
        <DialogTitle sx={{ pb: 1 }}>{zoom?.name}</DialogTitle>
        <DialogContent>
          {zoom && (
            <Box
              component="img"
              src={zoom.href}
              alt={zoom.name}
              sx={{ width: '100%', maxHeight: '72vh', objectFit: 'contain', bgcolor: 'grey.100', borderRadius: 2 }}
            />
          )}
        </DialogContent>
        <DialogActions>
          {zoom && (
            <Button startIcon={<Edit />} onClick={() => { const m = items.find((x) => x.id === zoom.id); setZoom(null); if (m) openEdit(m); }}>
              فتح البطاقة
            </Button>
          )}
          <Button onClick={() => setZoom(null)}>إغلاق</Button>
        </DialogActions>
      </Dialog>
    </Box>
  );
}

// «لا ثمنَ» و«ثمنٌ بلا ورقةٍ» و«ثمنٌ مُوقَّعٌ» ثلاثُ حالاتٍ لا واحدةٌ: رقمٌ في العمودِ
// وحدَهُ يقرؤُهُ المُشغِّلُ أمراً مفروغاً منهُ، فيمضي عامٌ كاملٌ وربحُهُ مبنيٌّ على
// بطاقاتٍ لم يسألْها أحدٌ. الوسمُ هنا هو خريطةُ العملِ المتبقِّي، لا زينةَ الجدولِ.
function CostTrust({ m }: { m: Material }) {
  const missing = !(Number(m.costPrice) > 0);
  const certainty = COST_CERTAINTY[m.costConfidence || 'Unknown'];
  return (
    <Box sx={{ display: 'flex', flexDirection: 'column', gap: 0.5, alignItems: 'flex-end' }}>
      <PriceMirror price={m.costPrice} currency={m.priceCurrency} liraValue={m.costPriceSyp} />
      <Tooltip title={missing ? 'لا يدخلُ هذا الرفُّ في قيمةٍ مُجمَّعةٍ، ولا يُمَّلُ لهُ صفرٌ' : certainty.note}>
        <Chip
          size="small"
          variant="outlined"
          color={missing ? 'warning' : certainty.color}
          label={missing ? 'بلا ثمنِ شراءٍ' : certainty.label}
        />
      </Tooltip>
    </Box>
  );
}
