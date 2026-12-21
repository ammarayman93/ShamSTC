import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import RadioHistory from './RadioHistory';

const api = vi.hoisted(() => ({
  get: vi.fn(), post: vi.fn(), put: vi.fn(), patch: vi.fn(), delete: vi.fn(), request: vi.fn(),
}));
vi.mock('../services/api', () => ({ default: api }));
vi.mock('../components/RadioDeviceHistory', () => ({ default: () => <div data-testid="series" /> }));

// الجُمَلُ كما يكتبُها الخادمُ حرفيّاً: اللوحةُ ناقلَةٌ لا مُفسِّرة، فلو صاغتْ هي عبارةً
// لما بقيَ ما يُثبتُ أنَّ «مطفوءٌ بإعدادِ المالكِ» غيرُ «سكتتِ الجولةُ».
const SENTENCES: Record<string, { note: string; tone: string }> = {
  Off: {
    note: 'مطفوءٌ بإعدادِ المالكِ لا بعطلٍ: Radio:Telemetry:Enabled=false (في البيئة RADIO_TELEMETRY_ENABLED). لا دورةَ قراءةٍ، وما يُعرَضُ هنا عيِّناتٌ حُفظتْ قبلَ الإطفاءِ؛ وتُستأنَفُ بدورةٍ كلَّ 300 ثانيةً برفْعِ الإعدادِ.',
    tone: 'MuiAlert-standardInfo',
  },
  NoTarget: {
    note: 'مفعولٌ (Radio:Telemetry:Enabled=true) لكن لا بطاقةَ مؤهَّلةً واحدة: كلُّ البطاقاتِ خارجَ نطاقِ التصفيةِ (Radio:Telemetry:TargetDeviceIds/TargetTowerIds) أو بلا عنوانِ إدارةٍ أو غيرُ معتمدةِ الدورةِ — فلا عيِّناتٍ جديدةٍ متوقَّعةٌ ولا عطلَ يُبحثُ عنهُ.',
    tone: 'MuiAlert-standardWarning',
  },
  NoCycle: {
    note: 'مفعولٌ وفي نطاقِهِ 3 بطاقةً مؤهَّلةً، لكن لم تُختَمْ دورةٌ بعدُ على أيٍّ منها (الدورةُ كلَّ 300 ثانيةً) — انتظرْ جولةً أولى، أو اقرأْ سطرَ الجامعِ في سجلِّ الخدمةِ.',
    tone: 'MuiAlert-standardWarning',
  },
  Stalled: {
    note: 'مفعولٌ لكن الجولةَ ساكتةٌ منذَ 3 ساعةً (آخرُ قراءةٍ ناجحةٍ 2026-12-21 06:00، والدورةُ كلَّ 300 ثانيةً) — وآخرُ جوابٍ من البطاقاتِ: «Connection refused».',
    tone: 'MuiAlert-standardError',
  },
  Running: {
    note: 'يعملُ: آخرُ جولةٍ 2026-12-21 09:00 (قبلَ 1 دقيقةً)، وفي نطاقِهِ 12 بطاقةً مؤهَّلةً، والدورةُ كلَّ 300 ثانيةً.',
    tone: 'MuiAlert-standardSuccess',
  },
};

function mockBoard(state: string, lastCycleAt: string | null = '2026-12-21T09:00:00Z') {
  api.get.mockImplementation((url: string) => {
    if (url === '/radios') return Promise.resolve({ data: { success: true, data: [{ id: 7, name: 'راديو المزة' }] } });
    if (url === '/radios/telemetry/status') {
      return Promise.resolve({
        data: {
          success: true,
          data: {
            enabled: state !== 'Off', state, note: SENTENCES[state]?.note ?? 'الحالةُ غيرُ معروفةٍ هنا.',
            intervalSeconds: 300, sampleRetentionDays: 30, closedAlertRetentionDays: 90,
            devicesEligible: 12, storedSamples: 480, lastCycleAt,
          },
        },
      });
    }
    return Promise.reject(new Error(`Unexpected GET ${url}`));
  });
}

// الانتظارُ على الجملةِ لا على الدورِ: بطاقةُ «اختر جهازاً» تحملُ الدورَ نفسَهُ قبلَ أن تصلَ
// القراءةُ، فيُقرَأُ جوابُها جواباً عن الجامعِ وتُقطَعَ الشهادةُ على نصفِ الشاشةِ.
async function alertOf(note: string) {
  const message = await screen.findByText(note);
  return message.closest('.MuiAlert-root') as HTMLElement;
}

describe('سجل قياسات الراديو — بطاقةُ حالةِ الجامعِ تروي ما قالَهُ الخادمُ', () => {
  beforeEach(() => {
    vi.resetAllMocks();
  });

  it.each(Object.keys(SENTENCES))('تعرضُ جملةُ الحالةِ %s كما وردتْ وتُلوَّنُ بلونِها وحده', async (state) => {
    mockBoard(state);
    render(<MemoryRouter initialEntries={['/radios/history']}><RadioHistory /></MemoryRouter>);

    // اللونُ على جذرِ البطاقةِ لا على وعاءِ النصِّ: فذلكَ ما يراهُ الناظرُ أخضرُ أم أحمر.
    const message = await screen.findByText(SENTENCES[state].note);
    expect(message.closest('.MuiAlert-root')).toHaveClass(SENTENCES[state].tone);
    // لا جملةٌ من عندِ اللوحةِ تُغطّي الجملةَ ولا حالةٌ تُلوَّنُ بلونِ جارتِها.
    for (const other of Object.keys(SENTENCES).filter((key) => key !== state)) {
      expect(screen.queryByText(SENTENCES[other].note)).not.toBeInTheDocument();
    }
  });

  it('تسمّي المفتاحَ لا العطلَ حينَ يكونُ الصمتُ قراراً، ولا تقولُ «متوقف» بغيرِ سببٍ', async () => {
    mockBoard('Off');
    render(<MemoryRouter initialEntries={['/radios/history']}><RadioHistory /></MemoryRouter>);

    const alert = await alertOf(SENTENCES.Off.note);
    expect(alert).toHaveTextContent('Radio:Telemetry:Enabled=false');
    expect(alert).toHaveTextContent('RADIO_TELEMETRY_ENABLED');
    expect(document.body.textContent).not.toMatch(/جامع القياسات متوقف/);
    expect(alert).not.toHaveClass('MuiAlert-standardError');
  });

  it('تنقلُ جوابَ البطاقةِ الخامَ إلى الناظرِ عندَ السكونِ دونَ أن تُضيفَ عليهِ تشخيصاً', async () => {
    mockBoard('Stalled');
    render(<MemoryRouter initialEntries={['/radios/history']}><RadioHistory /></MemoryRouter>);

    const alert = await alertOf(SENTENCES.Stalled.note);
    expect(alert).toHaveTextContent('«Connection refused»');
    expect(alert).toHaveClass('MuiAlert-standardError');
    expect(document.body.textContent).not.toMatch(/وصلة|كابل|مقبس/);
  });

  it('تعرضُ التاريخَ المقيسَ لا تاريخَ الافتراضِ، وتُبقِي الصامتةَ بلا تاريخٍ علامةَ صمتٍ لا صفر', async () => {
    mockBoard('NoCycle', null);
    render(<MemoryRouter initialEntries={['/radios/history']}><RadioHistory /></MemoryRouter>);

    const alert = await alertOf(SENTENCES.NoCycle.note);
    expect(alert).toHaveTextContent('لم تُختَمْ دورةٌ بعدُ');
    expect(alert).toHaveTextContent('آخر دورة: —');
    expect(alert).toHaveTextContent('الاحتفاظ: 30 يوماً');
  });

  it('تكتفيُ بالحيادِ حينَ يأتيها حالٌ لا تعرفُهُ، فلا تخترعُ أخضرَ ولا أحمر', async () => {
    api.get.mockImplementation((url: string) => Promise.resolve({
      data: { success: true, data: url === '/radios' ? [{ id: 7, name: 'راديو المزة' }] : {
        enabled: true, state: 'Drifting', note: 'حالٌ لم تعرفْهُ اللوحةُ بعدُ.', lastCycleAt: '2026-12-21T09:00:00Z',
        sampleRetentionDays: 30,
      } },
    }));
    render(<MemoryRouter initialEntries={['/radios/history']}><RadioHistory /></MemoryRouter>);

    const message = await screen.findByText('حالٌ لم تعرفْهُ اللوحةُ بعدُ.');
    expect(message.closest('.MuiAlert-root')).toHaveClass('MuiAlert-standardInfo');
  });

  it('لا تكتبُ شيئاً: قراءتانِ فقط ولاحفظةَ في الجامعِ ولا في الأسطولِ', async () => {
    mockBoard('Running');
    render(<MemoryRouter initialEntries={['/radios/history']}><RadioHistory /></MemoryRouter>);
    await screen.findByText(SENTENCES.Running.note);

    expect(api.get.mock.calls.map(([url]) => url)).toEqual(['/radios', '/radios/telemetry/status']);
    for (const method of [api.post, api.put, api.patch, api.delete, api.request]) {
      expect(method).not.toHaveBeenCalled();
    }
  });
});
