import { useCallback, useEffect, useMemo, useState } from 'react';
import {
  Box, Typography, Paper, Grid, TextField, Button, Switch, FormControlLabel,
  Alert, Tab, Tabs, Chip, IconButton, Tooltip, Divider, Checkbox, LinearProgress,
  Table, TableBody, TableCell, TableContainer, TableHead, TableRow,
} from '@mui/material';
import {
  Business as BusinessIcon, Print as PrintIcon, Notifications as NotifyIcon,
  Backup as BackupIcon, Speed as SpeedIcon, Save as SaveIcon, Undo as UndoIcon,
  Refresh as RefreshIcon, Download as DownloadIcon, VerifiedUser as VerifyIcon,
  UploadFile as UploadIcon, WarningAmber as WarnIcon, CloudSync as DriveIcon,
  Schedule as ScheduleIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import { useAuth } from '../context/AuthContext';

interface CatalogItem {
  key: string;
  group: string;
  label: string;
  kind: 'text' | 'multiline' | 'email' | 'phone' | 'int' | 'bool' | string;
  value: string;
  stored: boolean;
  isDefault: boolean;
  default: string;
  hint?: string | null;
  usedBy?: string | null;
  min?: number | null;
  max?: number | null;
  maxLength?: number | null;
  required?: boolean;
}

interface CatalogGroup { key: string; label: string; description?: string | null; items: CatalogItem[] }
interface ForeignRow { key: string; value: string | null }

interface BackupRow {
  name: string;
  size: number;
  createdAt: string;
  modifiedAt?: string;
  encrypted?: boolean;
  restorable?: boolean;
}

interface BackupStatus {
  encryptionEnabled: boolean;
  offsiteEnabled: boolean;
  offsiteRequested?: boolean;
  offsiteState?: string;
  backupDirectory: string;
  retentionDays: number;
  // ما تراه الشاشةُ هو ما تدفَعُهُ الخلفيةُ فعلاً: لا قائمةٌ مفترضةٌ من ملفِ git.
  serverConfig?: {
    enabled: boolean;
    root: string;
    files: { relative: string; bytes: number }[];
  } | null;
  last: {
    at: string;
    success: boolean;
    plainFile?: string | null;
    encryptedFile?: string | null;
    keyRingFile?: string | null;
    configFile?: string | null;
    verified?: boolean | null;
    sha256?: string | null;
    localKept?: number | null;
    remoteKept?: number | null;
    error?: string | null;
    note?: string | null;
  } | null;
}

// الحالةُ كما هي لا كما في الملف: «مضبوطٌ» شيءٌ و«دُفع ورُوجع» شيءٌ آخر،
// والفارقُ بينهما نسخةٌ ضائعةٌ يظنُّ صاحبُها أنها في Drive.
const OFFSITE_STATE: Record<string, { color: 'success' | 'warning' | 'error' | 'default'; label: string }> = {
  off: { color: 'default', label: 'بلا دفع خارجي' },
  waiting: { color: 'warning', label: 'دفعٌ خارجي مضبوط — لم يعمل بعد' },
  'blocked-no-encryption': { color: 'error', label: 'دفعٌ خارجي مضبوط والتشفير مطفأ: لا تخرج نسخة' },
  pushing: { color: 'success', label: 'دفعٌ خارجي مؤكَّدٌ في آخر تشغيل' },
  failing: { color: 'error', label: 'الدفعُ الخارجي يفشل' },
};

// وجهةُ الرفعِ كما قرّرتْها الخلفيةُ الآن: ما في اللوحةِ وما بقيَ من ملفِ الإعداداتِ
// خلفَهُ، وأيُّهما يحكمُ — لأنَّ شاشةً تعرضُ أحدهما وتكتبُ الآخرَ تُضيّعُ نسخةً كاملة.
interface DriveInfo {
  panelRemote: string;
  panelEnabled: boolean;
  remote: string;
  source: string;
  requested: boolean;
  canPush: boolean;
  state: string;
  tool: string;
  toolFound: boolean;
  keepCount: number;
  encryptionEnabled: boolean;
  env: { enabled: boolean; remote: string };
}

function driveView(d: DriveInfo | null): { color: 'success' | 'warning' | 'error' | 'default'; label: string } {
  if (!d) return { color: 'default', label: 'لم تُقرأ الوجهة بعد' };
  return OFFSITE_STATE[d.state] ?? { color: 'default', label: d.state };
}

// الوجهةُ عندَ rclone سطرٌ واحدٌ «اسمُ الاتصالِ:المجلدُ»، لكنَّها عندَ اليدِ التي
// تكتبُها قرارانِ: أيُّ حسابِ Google، وأينَ داخلَهُ. سطرٌ واحدٌ يخطئُ في موضعِ
// النقطتينِ فيصيرُ الحسابُ مجلداً والمجلدُ حساباً، والحقلانِ لا يخطئانِ.
// التصديرُ للاختبارِ لا للاستعمالِ خارجَ الصفحةِ.
export function splitRemote(value?: string | null): { account: string; folder: string } {
  const v = (value ?? '').trim();
  if (!v) return { account: '', folder: '' };
  const i = v.indexOf(':');
  if (i < 0) return { account: v, folder: '' };
  return { account: v.slice(0, i), folder: v.slice(i + 1) };
}

export function joinRemote(account?: string | null, folder?: string | null): string {
  const a = (account ?? '').trim();
  if (!a) return '';
  const f = (folder ?? '').trim().replace(/^\/+/, '').replace(/\/+$/, '');
  return f ? `${a}:${f}` : `${a}:`;
}

// القيمةُ المحفوظةُ تُقارَنُ بعدَ أن تمرَّ على التصحيحِ الذي تمرُّ على الكتابةِ: لولا
// ذلك بقيتْ وجهةٌ مكتوبةٌ بشرطةٍ مائلةٍ زائدةٍ في طرفِها تبدو معدّلةً إلى الأبدِ.
const canonicalRemote = (value?: string | null) => {
  const { account, folder } = splitRemote(value);
  return account ? joinRemote(account, folder) : '';
};

interface RuntimeRow { key: string; label: string; value?: string | null; hint?: string | null }
interface RuntimeSection { title: string; note?: string | null; rows: RuntimeRow[] }
interface RuntimeInfo {
  environment: string;
  version: string;
  utcNow: string;
  localNow: string;
  machine: string;
  requiresRestart: boolean;
  sections: RuntimeSection[];
}

// معاينةُ لحظةِ القطعِ لا تُساوي تطبيقَها: عددٌ قبلَ الكتابةِ خبرٌ، وعددُ ما تحرّكَ
// بعدَها خبرٌ آخر، وسطورٌ ماضيةٌ بقيتْ كما هي خبرٌ ثالثٌ — فلا تُقرأ واحدةٌ مكانَ الأخرى.
interface ExpiryRepair {
  applied: boolean;
  midnightAhead: number;
  leftPast: number;
  moved: number;
  shown: number;
  radiusFailures: string[];
  sample: { id: number; username: string; from: string; to: string }[];
  message: string;
}

const GROUP_ICONS: Record<string, JSX.Element> = {
  brand: <BusinessIcon />,
  print: <PrintIcon />,
  notify: <NotifyIcon />,
};

// خطأ الحمل الثنائي: نقطة النهاية ترجع ApiResponse عربي عند الفشل، فلولا قراءة
// الـ Blob يدوياً لضاع سبب refusal وظهر «فشل» وحده.
async function blobError(blob: Blob): Promise<string> {
  try {
    const parsed = JSON.parse(await blob.text());
    return parsed?.message || parsed?.data || 'تعذّر تنفيذ الطلب.';
  } catch {
    return 'تعذّر تنفيذ الطلب.';
  }
}

function messageOf(e: any, fallback: string): string {
  const d = e?.response?.data;
  if (typeof d === 'string' && d) return d;
  if (d?.message) return d.message;
  if (d?.data && typeof d.data === 'string') return d.data;
  return fallback;
}

function bytes(n: number): string {
  if (n == null) return '—';
  if (n < 1024) return `${n} بايت`;
  if (n < 1024 * 1024) return `${(n / 1024).toLocaleString('ar-EG', { maximumFractionDigits: 1 })} ك.ب`;
  return `${(n / 1048576).toLocaleString('ar-EG', { maximumFractionDigits: 2 })} م.ب`;
}

function daysAr(n?: number | null): string {
  if (n == null) return '—';
  if (n <= 0) return 'بلا حذف';
  if (n === 1) return 'يومٌ واحد';
  if (n === 2) return 'يومين';
  return n <= 10 ? `${n} أيام` : `${n} يوماً`;
}

function stamp(iso?: string | null): string {
  if (!iso) return '—';
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? iso : d.toLocaleString('ar-EG');
}

function offsiteView(s: BackupStatus | null): { color: 'success' | 'warning' | 'error' | 'default'; label: string } {
  const known = s?.offsiteState ? OFFSITE_STATE[s.offsiteState] : undefined;
  if (known) return known;
  return s?.offsiteEnabled
    ? { color: 'success', label: 'دفع خارجي مفعّل' }
    : { color: 'default', label: 'بلا دفع خارجي' };
}

// «مطفأةٌ» شيءٌ و«مفعّلةٌ ولا ملفَّ تحتَ الجذرِ» شيءٌ آخرَ: الثانيةُ مونتاجٌ ناقصٌ على
// السيرفرِ، أي أنَّ القرصَ لو ماتَ الليلةَ تُعادُ الشبكةُ من الصفرِ مع أنَّ النسخةَ خضراء.
function configView(s: BackupStatus | null): { color: 'success' | 'warning' | 'default'; label: string } {
  const c = s?.serverConfig;
  if (!c) return { color: 'default', label: 'حزمةُ الإعدادِ غيرُ معروفةٍ بعد' };
  if (!c.enabled) return { color: 'default', label: 'حزمةُ إعدادِ المضيفِ مطفأةٌ' };
  if (c.files.length === 0) return { color: 'warning', label: 'حزمةُ الإعدادِ مفعّلةٌ ولا ملفَّ تحت الجذر' };
  return { color: 'success', label: `إعدادُ المضيفِ في الحزمة: ${c.files.length} ملفّاً` };
}

export default function Settings() {
  // البطاقةُ الأخيرةُ في تبويب التشغيل تكتبُ في تواريخِ الاشتراكِ، وبابُها في الخادمِ
  // `[Authorize(Roles = "Admin")]` فوقَ الرمزِ: شاشةٌ تراها لغيرِ المديرِ زرٌّ يوعِدُ ثم 403.
  const { isAdmin } = useAuth();
  const [tab, setTab] = useState(0);
  const [groups, setGroups] = useState<CatalogGroup[]>([]);
  const [foreign, setForeign] = useState<ForeignRow[]>([]);
  const [foreignNote, setForeignNote] = useState<string | null>(null);
  const [draft, setDraft] = useState<Record<string, string>>({});

  const [runtime, setRuntime] = useState<RuntimeInfo | null>(null);
  const [status, setStatus] = useState<BackupStatus | null>(null);
  const [backups, setBackups] = useState<BackupRow[]>([]);
  // الوجهةُ في حالةٍ واحدةٍ لا ثلاث: ما قرأته الشاشةُ وما كتبتْه اليدُ، لأنَّ
  // تحديثَ الحالةِ بعدَ نسخةٍ لا يملكُ أن يمحوَ وجهةً كُتبتْ ولم تُحفظ بعد.
  const [drive, setDrive] = useState<{ info: DriveInfo | null; account: string; folder: string; enabled: boolean }>({
    info: null, account: '', folder: '', enabled: true,
  });
  const [restoreFile, setRestoreFile] = useState<File | null>(null);
  const [restoreAck, setRestoreAck] = useState(false);
  const [expiry, setExpiry] = useState<ExpiryRepair | null>(null);

  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState('');
  const [error, setError] = useState('');
  const [toast, setToast] = useState('');

  const TAB_BACKUP = groups.length;
  const TAB_RUNTIME = groups.length + 1;

  const flash = (msg: string) => {
    setToast(msg);
    setError('');
    window.setTimeout(() => setToast(''), 4500);
  };

  const loadCatalog = useCallback(async () => {
    try {
      const res = await api.get('/settings/catalog');
      const data = res.data?.data ?? {};
      setGroups(data.groups ?? []);
      setForeign(data.foreignKeys ?? []);
      setForeignNote(data.foreignNote ?? null);
      setDraft({});
    } catch (e) {
      setError(messageOf(e, 'تعذّر تحميل إعدادات النظام.'));
    } finally {
      setLoading(false);
    }
  }, []);

  const loadBackups = useCallback(async () => {
    try {
      const res = await api.get('/backup/list');
      setBackups(res.data?.data ?? []);
    } catch (e) {
      setError(messageOf(e, 'تعذّر قراءة مجلد النسخ.'));
    }
  }, []);

  const loadStatus = useCallback(async () => {
    try {
      const res = await api.get('/backup/status');
      setStatus(res.data?.data ?? null);
      noteRead('حالة النسخ الاحتياطي');
    } catch (err) {
      // «لا نسخةَ بعدَ» و«لم نقرأْ حالةَ النسخةِ» خبرانِ مختلفانِ على شاشةِ المدير.
      noteUnread('حالة النسخ الاحتياطي', err);
      setStatus(null);
    }
  }, []);

  // الوجهةُ تُقرأ من نقطة النسخِ لا من الكتالوج: ما تراه الشاشةُ هو ما قرّرتْه
  // الخلفيةُ فعلاً — بما فيها بقايا متغيّراتِ البيئةِ حين تتركُ اللوحةُ الحقلَ فارغاً.
  const loadDrive = useCallback(async () => {
    try {
      const res = await api.get('/backup/drive');
      const info: DriveInfo | null = res.data?.data ?? null;
      setDrive((prev) => {
        const untouched = !prev.info
          || (canonicalRemote(joinRemote(prev.account, prev.folder)) === canonicalRemote(prev.info.panelRemote)
              && prev.enabled === (prev.info.panelEnabled ?? true));
        const stored = splitRemote(info?.panelRemote);
        return untouched
          ? { info, account: stored.account, folder: stored.folder, enabled: info?.panelEnabled ?? true }
          : { ...prev, info };
      });
    } catch (e) {
      setError(messageOf(e, 'تعذّر قراءة وجهة الرفع.'));
    }
  }, []);

  const loadRuntime = useCallback(async () => {
    try {
      const res = await api.get('/settings/runtime');
      setRuntime(res.data?.data ?? null);
    } catch (e) {
      setError(messageOf(e, 'تعذّر قراءة قيم التشغيل.'));
    }
  }, []);

  // العدُّ من الخادمِ لا من الشاشةِ: سؤالُ «كم سطراً ينتهي فجراً؟» عن القاعدةِ كلِّها،
  // فلو عدّتْ ما حمّلتهِ الصفحةُ لَجازَ أن يظهرَ الصفرُ جواباً وهو لم يُسألْ.
  const readExpiry = useCallback(async () => {
    setBusy('expiry');
    try {
      const res = await api.post('/subscriptions/normalize-expiry-time', null, { params: { apply: false } });
      setExpiry(res.data?.data ?? null);
      noteRead('لحظة قطع الاشتراك');
    } catch (err) {
      noteUnread('لحظة قطع الاشتراك', err);
      setError(messageOf(err, 'لم تُقرأ سطورُ الاشتراكاتِ، فلا عددَ عندنا ولا صفرَ.'));
    } finally {
      setBusy('');
    }
  }, []);

  const repairExpiry = async () => {
    setBusy('expiry-apply');
    try {
      const res = await api.post('/subscriptions/normalize-expiry-time', null, { params: { apply: true } });
      const data = (res.data?.data ?? {}) as ExpiryRepair;
      setExpiry(data);
      if (data.radiusFailures?.length) noteUnread('لحظة قطع الاشتراك');
      else noteRead('لحظة قطع الاشتراك');
      flash(data.message ?? 'لم يرجعِ الخادمُ جواباً، فلا يُقالُ نُقلتِ السطورُ ولا يُقالُ بقيتْ.');
    } catch (e) {
      setError(messageOf(e, 'لم تُكتبْ سطورٌ: تعذّر الطلبُ قبلَ أن يصلَ الخادمَ.'));
    } finally {
      setBusy('');
    }
  };

  useEffect(() => {
    loadCatalog();
    loadBackups();
    loadStatus();
    loadRuntime();
    loadDrive();
  }, [loadCatalog, loadBackups, loadStatus, loadRuntime, loadDrive]);

  const valueOf = (item: CatalogItem) =>

    Object.prototype.hasOwnProperty.call(draft, item.key) ? draft[item.key] : item.value;

  const setValue = (item: CatalogItem, next: string) => {
    setDraft((prev) => {
      const copy = { ...prev };
      if (next === item.value) delete copy[item.key];
      else copy[item.key] = next;
      return copy;
    });
  };

  const revert = (item: CatalogItem) => {
    setDraft((prev) => {
      const copy = { ...prev };
      delete copy[item.key];
      return copy;
    });
  };

  const dirtyIn = (groupKey: string) =>
    (groups.find((g) => g.key === groupKey)?.items ?? []).filter((i) => i.key in draft).length;

  const activeGroup = tab < TAB_BACKUP ? groups[tab] : null;
  const activeDirty = activeGroup ? dirtyIn(activeGroup.key) : 0;

  // الحقلانِ سطرٌ واحدٌ عندَ الحفظِ، فالتعديلُ يُقاسُ على السطرِ لا على الحقلِ: حسابٌ
  // كُتبَ ثم مُحيَ يعودُ إلى ما كانَ عندَه فلا يبقى زرُّ «احفظ» مضغوطاً بلا شيءٍ يُحفظ.
  const driveComposed = joinRemote(drive.account, drive.folder);
  const driveDirty = canonicalRemote(driveComposed) !== canonicalRemote(drive.info?.panelRemote)
    || drive.enabled !== (drive.info?.panelEnabled ?? true);
  // اتصالٌ بلا مجلدٍ قرارٌ ناقصٌ لا وجهةٌ كاملة: «drive:» ترفضُها القاعدةُ، فلتُرفضْ
  // هنا حيثَ يكتبُها المشغّلُ وبيدَه أن يُتمَّها، لا بعدَ رحلةٍ إلى الخادمِ تردُّ بسطرٍ تقنيٍّ.
  const driveFolderMissing = drive.account.trim().length > 0 && drive.folder.trim().length === 0;

  const revertDrive = () => {
    const stored = splitRemote(drive.info?.panelRemote);
    setDrive({ info: drive.info, account: stored.account, folder: stored.folder, enabled: drive.info?.panelEnabled ?? true });
  };

  const saveGroup = async (groupKey: string) => {
    const items = (groups.find((g) => g.key === groupKey)?.items ?? []).filter((i) => i.key in draft);
    if (items.length === 0) return;
    setBusy('save');
    try {
      const values: Record<string, string> = {};
      items.forEach((i) => { values[i.key] = draft[i.key]; });
      const res = await api.put('/settings/bulk', { values });
      const body = res.data?.data;
      flash(typeof body === 'string' ? body : body?.message ?? res.data?.message ?? 'تم الحفظ.');
      await loadCatalog();
    } catch (e) {
      setError(messageOf(e, 'لم يُحفظ شيء: رُفضت القيمة قبل الكتابة.'));
    } finally {
      setBusy('');
    }
  };

  const download = async (url: string, fallbackName: string, method: 'get' | 'post' = 'get') => {
    setBusy('download');
    try {
      const res = method === 'post'
        ? await api.post(url, {}, { responseType: 'blob' })
        : await api.get(url, { responseType: 'blob' });
      if (res.data?.type && String(res.data.type).indexOf('json') >= 0) {
        setError(await blobError(res.data));
        return;
      }
      const disposition = res.headers?.['content-disposition'] || '';
      const named = /filename\*?=(?:UTF-8'')?"?([^";]+)"?/i.exec(disposition);
      const link = document.createElement('a');
      link.href = window.URL.createObjectURL(new Blob([res.data]));
      link.download = named ? decodeURIComponent(named[1]) : fallbackName;
      document.body.appendChild(link);
      link.click();
      link.remove();
      window.URL.revokeObjectURL(link.href);
      flash('نُزّل الملف إلى جهازك.');
    } catch (e: any) {
      setError(e?.response?.data instanceof Blob ? await blobError(e.response.data) : messageOf(e, 'فشل التنزيل.'));
    } finally {
      setBusy('');
    }
  };

  const runBackup = async () => {
    setBusy('backup');
    try {
      const res = await api.post('/backup/run');
      flash(res.data?.message ?? 'اكتملت النسخة الاحتياطية.');
    } catch (e) {
      setError(messageOf(e, 'فشلت النسخة الاحتياطية.'));
    } finally {
      setBusy('');
      await Promise.all([loadBackups(), loadStatus(), loadDrive()]);
    }
  };

  // الوجهةُ تُكتبُ من مسارِ الحفظِ نفسه الذي تعرفه اللوحة: صيغةٌ تُنظَّفُ وتُرفَضُ
  // قبلَ الكتابة، فسطرُ تدقيقٍ بعدَها — لا حقلٌ جانبيٌّ يكتبُ في القاعدةِ سراً.
  const saveDrive = async () => {
    if (driveFolderMissing) {
      setError('اكتبِ المجلدَ داخلَ الحسابِ أو اتركِ الحقلَينِ فارغَينِ ليحكمَ ملفُ الإعداداتِ.');
      return;
    }
    setBusy('drive');
    try {
      const res = await api.put('/settings/bulk', {
        values: {
          backup_drive_remote: driveComposed,
          backup_drive_enabled: drive.enabled ? 'true' : 'false',
        },
      });
      const body = res.data?.data;
      flash(typeof body === 'string' ? body : body?.message ?? res.data?.message ?? 'حُفظت وجهةُ الرفع.');
    } catch (e) {
      setError(messageOf(e, 'لم تُحفظ الوجهة: رُفضت القيمة قبل الكتابة.'));
    } finally {
      setBusy('');
      await Promise.all([loadDrive(), loadStatus()]);
    }
  };

  const testDrive = async () => {
    setBusy('drive-test');
    try {
      const res = await api.post('/backup/drive/test');
      const d = res.data?.data ?? {};
      if (d.ok) flash(d.message ?? 'الوجهةُ تعمل: دُفع ملفٌ وسُحِبَ من عندَها.');
      else setError(d.message ?? 'لم تنجح التجربةُ على الوجهة.');
    } catch (e) {
      setError(messageOf(e, 'تعذّرت تجربةُ الوجهة.'));
    } finally {
      setBusy('');
      await Promise.all([loadDrive(), loadStatus()]);
    }
  };

  const verifyBackup = async (name: string) => {
    setBusy(`verify:${name}`);
    try {
      const res = await api.post(`/backup/verify/${encodeURIComponent(name)}`);
      const d = res.data?.data ?? {};
      flash(`النسخة تُفتح وسليمة — بصمتها ${String(d.restoredSha256 ?? '').slice(0, 12)}…`);
    } catch (e) {
      setError(messageOf(e, 'تعذّر فتح النسخة.'));
    } finally {
      setBusy('');
      await loadStatus();
    }
  };

  const restore = async () => {
    if (!restoreFile || !restoreAck) return;
    const form = new FormData();
    form.append('file', restoreFile);
    const url = restoreFile.name.toLowerCase().endsWith('.enc') ? '/backup/restore-encrypted' : '/backup/restore';
    setBusy('restore');
    try {
      const res = await api.post(url, form, { headers: { 'Content-Type': 'multipart/form-data' } });
      flash(typeof res.data?.data === 'string' ? res.data.data : res.data?.message ?? 'تمت الاستعادة.');
      setRestoreFile(null);
      setRestoreAck(false);
    } catch (e) {
      setError(messageOf(e, 'فشلت الاستعادة.'));
    } finally {
      setBusy('');
      await loadBackups();
    }
  };

  const renderField = (item: CatalogItem) => {
    const current = valueOf(item);
    const isDirty = item.key in draft;
    const helperParts: string[] = [];
    if (item.hint) helperParts.push(item.hint);
    if (item.kind === 'int' && (item.min != null || item.max != null)) {
      helperParts.push(`القيم المقبولة من ${item.min ?? '—'} إلى ${item.max ?? '—'}.`);
    }
    if (item.maxLength && item.kind !== 'int') helperParts.push(`حتى ${item.maxLength} حرفاً.`);

    return (
      <Grid item xs={12} md={item.kind === 'multiline' ? 12 : 6} key={item.key}>
        <Box sx={{ display: 'flex', alignItems: 'center', gap: 1, mb: 0.75, flexWrap: 'wrap' }}>
          <Typography variant="subtitle2" sx={{ fontWeight: 700 }}>{item.label}</Typography>
          {item.required && <Chip size="small" color="warning" label="مطلوب" />}
          {!item.stored && (
            <Tooltip title="لا سطر بهذا المفتاح في القاعدة: تُخدم القيمة الافتراضية مباشرة.">
              <Chip size="small" variant="outlined" label="بلا سطر محفوظ" />
            </Tooltip>
          )}
          {item.stored && !item.isDefault && (
            <Chip size="small" color={isDirty ? 'info' : 'default'} label={`المحفوظ: ${item.value || '(فارغ)'}`} />
          )}
          {isDirty && (
            <Button size="small" startIcon={<UndoIcon />} onClick={() => revert(item)}>تراجع</Button>
          )}
        </Box>

        {item.kind === 'bool' ? (
          <Paper variant="outlined" sx={{ px: 1.5, py: 0.5, borderRadius: 2, borderColor: 'divider' }}>
            <FormControlLabel
              control={
                <Switch
                  checked={current === 'true'}
                  onChange={(e) => setValue(item, e.target.checked ? 'true' : 'false')}
                />
              }
              label={<Typography variant="body2">{current === 'true' ? 'مفعّل' : 'متوقّف'}</Typography>}
            />
          </Paper>
        ) : (
          <TextField
            fullWidth
            size="small"
            multiline={item.kind === 'multiline'}
            minRows={2}
            type={item.kind === 'int' ? 'number' : 'text'}
            value={current}
            onChange={(e) => setValue(item, e.target.value)}
            helperText={helperParts.join(' ')}
          />
        )}

        <Box sx={{ display: 'flex', alignItems: 'center', gap: 1, mt: 0.5, flexWrap: 'wrap' }}>
          {item.usedBy && <Chip size="small" variant="outlined" color="primary" label={`يُقرأ في: ${item.usedBy}`} />}
          {current !== (item.default ?? '') && (
            <Button size="small" onClick={() => setValue(item, item.default ?? '')}>أعِدْها افتراضية</Button>
          )}
        </Box>
      </Grid>
    );
  };

  const dirtyCount = useMemo(() => Object.keys(draft).length, [draft]);

  if (loading) return <LinearProgress sx={{ borderRadius: 2 }} />;

  return (
    <Box>
      <Box sx={{ display: 'flex', alignItems: 'flex-start', justifyContent: 'space-between', gap: 2, mb: 2, flexWrap: 'wrap' }}>
        <Box>
          <Typography variant="h4" sx={{ fontWeight: 700 }}>إعدادات النظام</Typography>
          <Typography variant="body2" color="text.secondary">
            كل حقلٍ هنا يقرأه سطرٌ في الخلفية لحظة حفظه — ما لا يُقرأ لا يُعرض.
          </Typography>
        </Box>
        <Box sx={{ display: 'flex', gap: 1, alignItems: 'center' }}>
          {dirtyCount > 0 && <Chip color="warning" label={`${dirtyCount} تعديلٌ لم يُحفظ`} />}
          <Button variant="outlined" size="small" startIcon={<RefreshIcon />} onClick={loadCatalog}>
            إعادة تحميل
          </Button>
        </Box>
      </Box>

      {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
      {toast && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setToast('')}>{toast}</Alert>}

      <Paper sx={{ borderRadius: 3, overflow: 'hidden' }}>
        <Tabs
          value={tab}
          onChange={(_, v) => setTab(v)}
          variant="scrollable"
          scrollButtons="auto"
          sx={{ borderBottom: (t) => `1px solid ${t.palette.divider}` }}
        >
          {groups.map((g) => (
            <Tab
              key={g.key}
              icon={GROUP_ICONS[g.key] ?? <BusinessIcon />}
              iconPosition="start"
              label={
                <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.75 }}>
                  {g.label}
                  {dirtyIn(g.key) > 0 && (
                    <Box component="span" sx={{ width: 8, height: 8, borderRadius: '50%', bgcolor: 'warning.main' }} />
                  )}
                </Box>
              }
            />
          ))}
          <Tab icon={<BackupIcon />} iconPosition="start" label="النسخ الاحتياطي" />
          <Tab icon={<SpeedIcon />} iconPosition="start" label="قيم التشغيل" />
        </Tabs>

        {activeGroup && (
          <Box sx={{ p: { xs: 2, md: 3 } }}>
            <Typography variant="body2" color="text.secondary" sx={{ mb: 2.5 }}>
              {activeGroup.description}
            </Typography>
            <Grid container spacing={3}>
              {activeGroup.items.map(renderField)}
            </Grid>

            <Box
              sx={{
                position: 'sticky',
                bottom: 0,
                mt: 3,
                px: 2,
                py: 1.5,
                borderRadius: 2,
                bgcolor: (t) => (activeDirty > 0 ? t.palette.action.hover : 'transparent'),
                display: 'flex',
                alignItems: 'center',
                justifyContent: 'space-between',
                gap: 2,
                flexWrap: 'wrap',
              }}
            >
              <Typography variant="body2" color="text.secondary">
                {activeDirty > 0
                  ? `${activeDirty} حقل معدَّل في هذا التبويب — لا يُطبَّق شيء قبل الحفظ.`
                  : 'لا تعديلات معلّقة في هذا التبويب.'}
              </Typography>
              <Box sx={{ display: 'flex', gap: 1 }}>
                <Button size="small" startIcon={<UndoIcon />} disabled={activeDirty === 0} onClick={() => setDraft({})}>
                  تراجع الكل
                </Button>
                <Button
                  size="small"
                  variant="contained"
                  startIcon={<SaveIcon />}
                  disabled={activeDirty === 0 || busy === 'save'}
                  onClick={() => saveGroup(activeGroup.key)}
                  sx={{ minWidth: 150 }}
                >
                  {busy === 'save' ? 'جارٍ الحفظ…' : 'حفظ التغييرات'}
                </Button>
              </Box>
            </Box>

            {foreign.length > 0 && (
              <Box sx={{ mt: 3 }}>
                <Divider sx={{ mb: 2 }} />
                <Alert severity="info" sx={{ mb: 1.5 }}>{foreignNote}</Alert>
                <TableContainer component={Paper} variant="outlined" sx={{ borderRadius: 2, maxHeight: 240 }}>
                  <Table size="small" sx={{ minWidth: 420 }}>
                    <TableHead>
                      <TableRow>
                        <TableCell>المفتاح</TableCell>
                        <TableCell>القيمة المخزَّنة</TableCell>
                      </TableRow>
                    </TableHead>
                    <TableBody>
                      {foreign.map((f) => (
                        <TableRow key={f.key}>
                          <TableCell sx={{ fontFamily: 'monospace', direction: 'ltr', textAlign: 'right' }}>{f.key}</TableCell>
                          <TableCell>{f.value || '(فارغ)'}</TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                </TableContainer>
              </Box>
            )}
          </Box>
        )}

        {tab === TAB_BACKUP && (
          <Box sx={{ p: { xs: 2, md: 3 } }}>
            <Box sx={{ display: 'flex', alignItems: 'flex-start', justifyContent: 'space-between', gap: 2, flexWrap: 'wrap', mb: 2 }}>
              <Box>
                <Typography variant="h6" sx={{ fontWeight: 700 }}>خطّ النسخ الاحتياطي</Typography>
                <Typography variant="body2" color="text.secondary">
                  المجلد: <Box component="span" dir="ltr" sx={{ fontFamily: 'monospace' }}>{status?.backupDirectory ?? '—'}</Box>
                  {' · '}الاحتفاظ {daysAr(status?.retentionDays)}
                </Typography>
              </Box>
              <Box sx={{ display: 'flex', gap: 1, flexWrap: 'wrap' }}>
                <Chip
                  size="small"
                  color={status?.encryptionEnabled ? 'success' : 'default'}
                  label={status?.encryptionEnabled ? 'التشفير مفعّل' : 'التشفير متوقّف'}
                />
                <Chip
                  size="small"
                  color={offsiteView(status).color}
                  label={offsiteView(status).label}
                />
                <Chip
                  size="small"
                  color={configView(status).color}
                  label={configView(status).label}
                />
              </Box>
            </Box>

            {status?.last ? (
              <Alert severity={status.last.success ? 'success' : 'error'} sx={{ mb: 2 }}>
                آخر تشغيل {stamp(status.last.at)} — {status.last.success ? 'نجح' : 'فشل'}
                {status.last.encryptedFile ? ` · المشفّرة: ${status.last.encryptedFile}` : ''}
                {status.last.keyRingFile ? ' · وحلقةُ المفاتيح مغلّفة' : ''}
                {status.last.configFile ? ' · وإعدادُ المضيفِ مغلّف' : ''}
                {status.last.verified ? ' · فُتحّت وتطابقت' : ''}
                {status.last.error ? ` · ${status.last.error}` : ''}
              </Alert>
            ) : (
              <Alert severity="warning" sx={{ mb: 2 }}>لم يُشغَّل خطّ النسخ بعد ضمن هذه العملية — الأزرار تنسخ الآن.</Alert>
            )}

            {/* ما يدخلُ الحزمةَ بالاسمِ: «نسخةٌ كاملةٌ» دعوى، وقائمةُ الملفاتِ إثباتٌ. */}
            {status?.serverConfig && (
              <Paper variant="outlined" sx={{ p: 2, mb: 2, borderRadius: 2 }}>
                <Typography variant="subtitle2" sx={{ fontWeight: 700, mb: 0.5 }}>
                  إعدادُ المضيفِ داخلَ النسخةِ المشفّرةِ
                </Typography>
                <Typography variant="body2" color="text.secondary" sx={{ mb: 1 }}>
                  الجذرُ المقروءُ: <Box component="span" dir="ltr" sx={{ fontFamily: 'monospace' }}>{status.serverConfig.root || 'غير مضبوط'}</Box>
                  {' · '}هنا ملفٌّ لا يُحفَظُ في git، وبلا حِفظِهِ تُعادُ الشبكةُ من الصفرِ لا بياناتُها فقط.
                </Typography>
                {status.serverConfig.files.length > 0 ? (
                  <Box component="ul" sx={{ m: 0, pl: 2, '& li': { fontFamily: 'monospace' } }} dir="ltr">
                    {status.serverConfig.files.map((f) => (
                      <Box component="li" key={f.relative} sx={{ fontSize: 13 }}>
                        {f.relative} <Box component="span" sx={{ color: 'text.disabled' }}>({(f.bytes / 1024).toFixed(1)} kB)</Box>
                      </Box>
                    ))}
                  </Box>
                ) : (
                  <Typography variant="body2" color="warning.main">
                    لا ملفَّ تحتَ هذا الجذرِ — لن تُنشأَ حزمةُ إعدادٍ هذه الليلةَ.
                  </Typography>
                )}
              </Paper>
            )}

            <Box sx={{ display: 'flex', gap: 1, flexWrap: 'wrap', mb: 2 }}>
              <Button variant="contained" startIcon={<BackupIcon />} disabled={busy === 'backup'} onClick={runBackup}>
                {busy === 'backup' ? 'جارٍ النسخ…' : 'نسخة الآن حسب الخطّ'}
              </Button>
              <Button
                variant="outlined"
                startIcon={<DownloadIcon />}
                disabled={busy === 'download'}
                onClick={() => download('/backup/create', 'backup.sql', 'post')}
              >
                نسخة وتحميل
              </Button>
              <Button variant="outlined" startIcon={<RefreshIcon />} onClick={() => { loadBackups(); loadStatus(); loadDrive(); }}>
                تحديث القائمة
              </Button>
            </Box>

            <Paper variant="outlined" sx={{ p: 2, mb: 2, borderRadius: 2 }}>
              <Box sx={{ display: 'flex', alignItems: 'center', gap: 1, flexWrap: 'wrap', mb: 1 }}>
                <DriveIcon fontSize="small" />
                <Typography variant="subtitle1" sx={{ fontWeight: 700 }}>
                  نسخةٌ دوريّةٌ في Google Drive
                </Typography>
                <Box sx={{ flex: 1 }} />
                <Chip size="small" color={driveView(drive.info).color} label={driveView(drive.info).label} />
                {drive.info && (
                  <Chip
                    size="small"
                    variant="outlined"
                    label={drive.info.source === 'panel' ? 'اللوحةُ تحكم' : 'ملفُ الإعداداتِ يحكم'}
                  />
                )}
              </Box>

              <Grid container spacing={2} alignItems="flex-start">
                <Grid item xs={12} sm={6} md={4}>
                  <TextField
                    fullWidth
                    size="small"
                    dir="ltr"
                    label="حساب Google — اسم الاتصال"
                    placeholder="drive"
                    value={drive.account}
                    onChange={(e) => setDrive((p) => ({ ...p, account: e.target.value }))}
                    inputProps={{ maxLength: 64, style: { fontFamily: 'monospace' } }}
                    helperText="هو ما هيّأته على السيرفر بأمرِ rclone config: لكلِّ حسابِ Google اتصالٌ باسمٍ — drive لأولِها وdrive2 لثانيِها."
                  />
                </Grid>
                <Grid item xs={12} sm={6} md={4}>
                  <TextField
                    fullWidth
                    size="small"
                    dir="ltr"
                    label="المجلد داخل الحساب"
                    placeholder="ShamSTC/Backups"
                    value={drive.folder}
                    error={driveFolderMissing}
                    onChange={(e) => setDrive((p) => ({ ...p, folder: e.target.value }))}
                    inputProps={{ maxLength: 128, style: { fontFamily: 'monospace' } }}
                    helperText={driveFolderMissing
                      ? 'بلا مجلدٍ لا وجهةَ كاملة: اكتب اسمَ المجلد، أو اتركِ الحقلَينِ فارغَينِ ليحكمَ ملفُ الإعداداتِ.'
                      : 'يُنشئُه السيرفرُ إن لم يكن موجوداً، والطريقُ قد يتعمّق: ShamSTC/Backups.'}
                  />
                </Grid>
                <Grid item xs={12} md={4}>
                  <FormControlLabel
                    control={
                      <Switch
                        checked={drive.enabled}
                        onChange={(e) => setDrive((p) => ({ ...p, enabled: e.target.checked }))}
                      />
                    }
                    label="رفعٌ دوريٌّ بعدَ كل نسخة"
                  />
                  <Typography variant="caption" color="text.secondary" sx={{ display: 'block' }}>
                    إطفاءٌ لا حذف: الوجهةُ تبقى مكتوبةً ولا يخرجُ شيء، وأحدثُ {drive.info?.keepCount ?? '—'} نسخةٍ
                    تُحفظُ في الوجهة. {' '}
                    {drive.info ? `${drive.info.tool}${drive.info.toolFound ? '' : ' — لا وجودَ له في الحاوية'}` : ''}
                  </Typography>
                </Grid>
              </Grid>

              {/* السطرُ الذي تقرأهُ الأداةُ لا الحقلانِ: من رأى «drive:ShamSTC» عرفَ أنَّ
                  النقطتينِ في مكانِهما قبلَ أن يضغطَ الحفظ، فليسَ عليه أن يخمّنَ ماذا
                  سيُرسَلُ إلى السيرفرِ ليكتشفَ أنه كتبَ المجلدَ مكانَ الحساب. */}
              <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 1 }}>
                الوجهةُ كما تذهبُ إلى الأداة: {' '}
                <Box component="span" dir="ltr" sx={{ fontFamily: 'monospace', fontWeight: 700 }}>
                  {driveComposed || '(لا وجهةَ في اللوحة — يحكمُ ما في ملفِ الإعداداتِ)'}
                </Box>
                {drive.info && drive.info.source === 'env' && (drive.info.env?.remote || '')
                  ? ` — والحكمُ اليومَ لمتغيّرِ البيئةِ ${drive.info.env.remote} لأنَّ اللوحةَ فارغة.`
                  : ''}
              </Typography>

              {drive.info && !drive.info.encryptionEnabled && (
                <Alert severity="warning" sx={{ mt: 1 }}>
                  التشفيرُ مطفأٌ الآن فلا تخرجُ نسخةٌ إلى أيِّ وجهةٍ إطلاقاً — افتحْه من تبويب النسخِ أولاً.
                </Alert>
              )}
              {drive.info && drive.info.source === 'env' && !drive.info.canPush && !drive.info.env?.enabled && (
                <Alert severity="info" sx={{ mt: 1 }}>
                  لا وجهةَ مكتوبةً في اللوحةِ ولا دفعٌ مضبوطٌ في البيئة: الخطُّ يعملُ محليّاً وحسب.
                </Alert>
              )}

              <Box sx={{ display: 'flex', gap: 1, mt: 1.5, flexWrap: 'wrap' }}>
                <Button
                  variant={driveDirty ? 'contained' : 'text'}
                  startIcon={<SaveIcon />}
                  disabled={!driveDirty || busy === 'drive'}
                  onClick={saveDrive}
                >
                  {busy === 'drive' ? 'جارٍ الحفظ…' : 'حفظُ الوجهة'}
                </Button>
                <Button variant="outlined" startIcon={<DriveIcon />} disabled={busy === 'drive-test'} onClick={testDrive}>
                  {busy === 'drive-test' ? 'تُجرَّب…' : 'تجربةُ الوجهةِ الآن'}
                </Button>
                {driveDirty && (
                  <Button startIcon={<UndoIcon />} onClick={revertDrive}>تراجع</Button>
                )}
              </Box>
              <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 1 }}>
                التجربةُ تدفعُ ملفاً وسطيّاً صغيراً وتراجِعُ حجمَه ثم تمحوه: لا تلمسُ القاعدةَ ولا شيئاً من النسخ.
              </Typography>
            </Paper>

            <TableContainer component={Paper} variant="outlined" sx={{ borderRadius: 2, maxHeight: 340 }}>
              <Table size="small" sx={{ minWidth: 640 }}>
                <TableHead>
                  <TableRow>
                    <TableCell>الملف</TableCell>
                    <TableCell>الحجم</TableCell>
                    <TableCell>الإنشاء</TableCell>
                    <TableCell>النوع</TableCell>
                    <TableCell align="right">إجراءات</TableCell>
                  </TableRow>
                </TableHead>
                <TableBody>
                  {backups.length === 0 && (
                    <TableRow>
                      <TableCell colSpan={5}>
                        <Typography variant="body2" color="text.secondary" sx={{ py: 2, textAlign: 'center' }}>
                          لا ملفات في مجلد النسخ بعد — أنشئ نسخة للبدء.
                        </Typography>
                      </TableCell>
                    </TableRow>
                  )}
                  {backups.map((b) => (
                    <TableRow key={b.name}>
                      <TableCell sx={{ fontFamily: 'monospace', fontSize: 13, direction: 'ltr', textAlign: 'right' }}>{b.name}</TableCell>
                      <TableCell>{bytes(b.size)}</TableCell>
                      <TableCell>{stamp(b.createdAt)}</TableCell>
                      <TableCell>
                        <Chip
                          size="small"
                          color={b.encrypted ? 'success' : 'default'}
                          label={b.encrypted ? 'مشفّرة' : 'نصّ صريح'}
                        />
                      </TableCell>
                      <TableCell align="right">
                        <Tooltip title="تحميل">
                          <IconButton size="small" onClick={() => download(`/backup/download/${encodeURIComponent(b.name)}`, b.name)}>
                            <DownloadIcon fontSize="small" />
                          </IconButton>
                        </Tooltip>
                        <Tooltip title="إثبات أنها تُفتح وتُطابق بصمتها — لا تلمس القاعدة">
                          <span>
                            <IconButton
                              size="small"
                              aria-label="تحقق من سلامة النسخة"
                              disabled={!b.encrypted || busy === `verify:${b.name}`}
                              onClick={() => verifyBackup(b.name)}
                            >
                              <VerifyIcon fontSize="small" />
                            </IconButton>
                          </span>
                        </Tooltip>
                      </TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </TableContainer>

            <Paper
              variant="outlined"
              sx={{
                mt: 3,
                p: 2,
                borderRadius: 2,
                borderColor: (t) => (restoreFile && !restoreAck ? t.palette.error.main : t.palette.divider),
              }}
            >
              <Box sx={{ display: 'flex', alignItems: 'center', gap: 1, mb: 1 }}>
                <WarnIcon color="error" fontSize="small" />
                <Typography variant="subtitle2" sx={{ fontWeight: 700 }}>استعادة من ملف</Typography>
              </Box>
              <Typography variant="body2" color="text.secondary" sx={{ mb: 1.5 }}>
                الاستعادة تكتب فوق القاعدة الحالية كلها ولا رجعة فيها. ارفع ملف sql. أو حزمة enc مشفّرة.
              </Typography>
              <Box sx={{ display: 'flex', gap: 1.5, alignItems: 'center', flexWrap: 'wrap' }}>
                <Button component="label" variant="outlined" startIcon={<UploadIcon />} sx={{ maxWidth: 340 }}>
                  {restoreFile ? restoreFile.name : 'اختر ملفاً'}
                  <input
                    hidden
                    type="file"
                    accept=".sql,.enc"
                    onChange={(e) => {
                      setRestoreFile(e.target.files?.[0] ?? null);
                      setRestoreAck(false);
                    }}
                  />
                </Button>
                <FormControlLabel
                  control={
                    <Checkbox
                      checked={restoreAck}
                      onChange={(e) => setRestoreAck(e.target.checked)}
                      disabled={!restoreFile}
                    />
                  }
                  label={<Typography variant="body2">أفهم أن القاعدة ستُستبدل بأكملها.</Typography>}
                />
                <Box sx={{ flex: 1 }} />
                <Button
                  variant="contained"
                  color="error"
                  disabled={!restoreFile || !restoreAck || busy === 'restore'}
                  onClick={restore}
                >
                  {busy === 'restore' ? 'جارٍ الاستعادة…' : 'استعادة الآن'}
                </Button>
              </Box>
            </Paper>
          </Box>
        )}

        {tab === TAB_RUNTIME && (
          <Box sx={{ p: { xs: 2, md: 3 } }}>
            <Box sx={{ display: 'flex', gap: 1, flexWrap: 'wrap', mb: 2 }}>
              <Chip size="small" label={`البيئة: ${runtime?.environment ?? '—'}`} />
              <Chip size="small" label={`الإصدار: ${runtime?.version ?? '—'}`} />
              <Chip size="small" label={`الجهاز: ${runtime?.machine ?? '—'}`} />
              <Chip size="small" label={`وقت الخادم: ${stamp(runtime?.localNow)}`} />
            </Box>
            <Alert severity="info" sx={{ mb: 2 }}>
              هذه قيمٌ من appsettings.json ومن متغيّرات البيئة، لا من جدول الإعدادات: تُعدَّل هناك وتتطلّب
              إعادة تشغيل حتى تسري، فاللوحة تعرضها للقراءة فقط حتى لا يعدو عليها المدير ثم يحفظ.
            </Alert>

            {(runtime?.sections ?? []).map((section) => (
              <Box key={section.title} sx={{ mb: 3 }}>
                <Typography variant="subtitle1" sx={{ fontWeight: 700 }}>{section.title}</Typography>
                {section.note && (
                  <Typography variant="body2" color="text.secondary" sx={{ mb: 1 }}>{section.note}</Typography>
                )}
                <TableContainer component={Paper} variant="outlined" sx={{ borderRadius: 2, overflowX: 'auto' }}>
                  <Table size="small" sx={{ minWidth: 560 }}>
                    <TableHead>
                      <TableRow>
                        <TableCell sx={{ width: '34%' }}>المفتاح</TableCell>
                        <TableCell sx={{ width: '28%' }}>القيمة الفعّالة</TableCell>
                        <TableCell>ملاحظة</TableCell>
                      </TableRow>
                    </TableHead>
                    <TableBody>
                      {section.rows.map((row) => (
                        <TableRow key={row.key}>
                          <TableCell>
                            <Box dir="ltr" sx={{ fontFamily: 'monospace', fontSize: 12.5, textAlign: 'left' }}>{row.key}</Box>
                            <Typography variant="caption" color="text.secondary">{row.label}</Typography>
                          </TableCell>
                          <TableCell sx={{ fontWeight: 600 }}>{row.value ?? '—'}</TableCell>
                          <TableCell>
                            <Typography variant="caption" color="text.secondary">{row.hint ?? ''}</Typography>
                          </TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                </TableContainer>
              </Box>
            ))}

            {isAdmin && (
              <>
              <Divider sx={{ my: 3 }} />

              <Paper variant="outlined" sx={{ p: 2, borderRadius: 2 }}>
                <Box sx={{ display: 'flex', alignItems: 'center', gap: 1, mb: 1 }}>
                  <ScheduleIcon color="action" fontSize="small" />
                  <Typography variant="subtitle2" sx={{ fontWeight: 700 }}>لحظةُ قطعِ الاشتراك</Typography>
                </Box>
                <Typography variant="body2" color="text.secondary" sx={{ mb: 1.5 }}>
                  القطعُ الآليُّ ينظرُ إلى ساعةِ السطرِ لا إلى يومِهِ وحدَهُ: سطرٌ ينتهي عند صفرِ
                  الدقيقةِ يُقطعُ منتصفَ الليلِ، والسياسةُ أن يكونَ القطعُ ظهراً. هنا تُعَدُّ
                  السطورُ المنتهيةُ فجراً، ثم تُوحَّدُ لحظتُها على 12:00 ويصلُ التاريخُ الجديدُ إلى RADIUS.
                </Typography>
                <Alert severity="info" sx={{ mb: 1.5 }}>
                  الجداولُ أعلاه قراءةٌ فقط، وهذهِ البطاقةُ تكتبُ: معاينةٌ لا تمسُّ سطراً، ثم تطبيقٌ
                  ينقلُ ما لم يحنْ وقتَهُ. أما ما مضى وقتُهُ فقد قُطعَ فعلاً، فيُترَكُ كما وقعَ
                  ويُعدُّ شاهداً لا مهمّةً معلّقةً — تحريكُهُ كان يفتحُ شهادةَ مَن انقطعَ.
                </Alert>

                <Box sx={{ display: 'flex', gap: 1, flexWrap: 'wrap', alignItems: 'center' }}>
                  <Button variant="outlined" startIcon={<RefreshIcon />} disabled={busy === 'expiry'} onClick={readExpiry}>
                    {busy === 'expiry' ? 'جارٍ العدُّ…' : 'كم سطراً ينتهي فجراً؟'}
                  </Button>
                  <Button
                    variant="contained"
                    startIcon={<ScheduleIcon />}
                    disabled={
                      !expiry
                      || expiry.applied
                      || (expiry.midnightAhead ?? 0) === 0
                      || busy === 'expiry-apply'
                      || busy === 'expiry'
                    }
                    onClick={repairExpiry}
                  >
                    {busy === 'expiry-apply' ? 'جارٍ التوحيدُ…' : 'وحّدِ اللحظةَ على الظهرِ'}
                  </Button>
                  {!expiry && busy !== 'expiry' && (
                    <Chip size="small" label="لم تُعَدَّ السطورُ بعدُ" />
                  )}
                </Box>

                {expiry && (
                  <Box sx={{ mt: 2 }}>
                    <Box sx={{ display: 'flex', gap: 1, flexWrap: 'wrap', mb: 1 }}>
                      <Chip
                        size="small"
                        color={expiry.applied ? 'success' : 'default'}
                        label={expiry.applied
                          ? `تطبيقٌ: وُحِّدتْ لحظةُ ${expiry.moved} اشتراكاً على 12:00`
                          : (expiry.midnightAhead ?? 0) === 0
                            ? 'معاينةٌ: لا سطرَ ينتهي فجراً'
                            : `معاينةٌ: ${expiry.midnightAhead} سطراً ينتهي فجراً ولم يحنْ بعدُ`}
                      />
                      <Chip size="small" label={`مضى وقتُها فبقيتْ كما هي: ${expiry.leftPast ?? 0}`} />
                      {(expiry.midnightAhead ?? 0) > (expiry.shown ?? 0) && (
                        <Chip size="small" color="warning" label={`أُحصيَ الكلُّ وعُرِضَ ${expiry.shown} فقط`} />
                      )}
                    </Box>

                    {(expiry.radiusFailures?.length ?? 0) > 0 && (
                      <Alert severity="warning" sx={{ mb: 1 }}>
                        السطورُ في القاعدةِ صارتْ ظهراً، لكنَّ سطرَ الانتهاءِ لم يصلْ إلى RADIUS
                        لـ{expiry.radiusFailures.length} — الشبكةُ تقطعُ هؤلاءِ على الفجرِ حتى يُعادَ الطلبُ:
                        {' '}{expiry.radiusFailures.join('، ')}
                      </Alert>
                    )}

                    {(expiry.sample?.length ?? 0) > 0 && (
                      <TableContainer component={Paper} variant="outlined" sx={{ borderRadius: 2, maxHeight: 260, overflowX: 'auto' }}>
                        <Table size="small" sx={{ minWidth: 520 }}>
                          <TableHead>
                            <TableRow>
                              <TableCell sx={{ width: 90 }}>المعرّف</TableCell>
                              <TableCell>اسمُ المستخدم</TableCell>
                              <TableCell>من</TableCell>
                              <TableCell>إلى</TableCell>
                            </TableRow>
                          </TableHead>
                          <TableBody>
                            {expiry.sample.map((s) => (
                              <TableRow key={s.id}>
                                <TableCell>{s.id}</TableCell>
                                <TableCell sx={{ fontFamily: 'monospace', fontSize: 12.5 }}>{s.username ?? '—'}</TableCell>
                                <TableCell>{stamp(s.from)}</TableCell>
                                <TableCell sx={{ fontWeight: 600 }}>{stamp(s.to)}</TableCell>
                              </TableRow>
                            ))}
                          </TableBody>
                        </Table>
                      </TableContainer>
                    )}
                  </Box>
                )}
              </Paper>
              </>
            )}
          </Box>
        )}
      </Paper>
    </Box>
  );
}
