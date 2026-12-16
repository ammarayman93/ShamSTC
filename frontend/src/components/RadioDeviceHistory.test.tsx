import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import RadioDeviceHistory from './RadioDeviceHistory';
import RadioSeriesChart from './RadioSeriesChart';

const mocks = vi.hoisted(() => ({ get: vi.fn(), chart: vi.fn(), line: vi.fn() }));
vi.mock('../services/api', () => ({ default: { get: mocks.get } }));
vi.mock('recharts', () => ({
  ResponsiveContainer: ({ children }: any) => <div>{children}</div>,
  ComposedChart: (props: any) => { mocks.chart(props); return <div>{props.children}</div>; },
  Line: (props: any) => { mocks.line(props); return <span>{props.name}</span>; },
  CartesianGrid: () => null, XAxis: () => null, YAxis: () => null,
  Tooltip: () => null, Legend: () => null,
}));
const body = (points: any[], samples = 2) => ({ data: { data: { window: '24h', samples, stepMinutes: 15, emptyBuckets: 1, points } } });

describe('سجل قياسات الراديو', () => {
  beforeEach(() => vi.clearAllMocks());
  it('يحافظ على الفجوة ولا يرسم مقياساً بلا قراءة', () => {
    const { container } = render(<RadioSeriesChart series={{ window: '24h', points: [
      { at: '2026-12-17T10:00:00Z', signalDbm: -60 },
      { at: '2026-12-17T10:15:00Z', signalDbm: null },
    ] }} height={300} />);
    const props = mocks.chart.mock.calls.at(-1)![0];
    expect(props.data.map((p: any) => p.signal)).toEqual([-60, null]);
    expect(mocks.line.mock.calls.every(([p]) => p.connectNulls === false)).toBe(true);
    expect(screen.queryByText('الضوضاء')).not.toBeInTheDocument();
    expect(container.querySelector('[dir="ltr"]')).toHaveStyle({ height: '300px' });
  });
  it('يعرض الوصول وحده دون اختلاق قياسات رقمية', () => {
    render(<RadioSeriesChart series={{ points: [{ isUp: true }, { isUp: null }, { isUp: false }] }} />);
    expect(mocks.chart.mock.calls.at(-1)![0].data.map((p: any) => p.availability)).toEqual([1, null, 0]);
  });
  it('يحمّل النافذة المختارة ويعرض فراغاً محايداً', async () => {
    mocks.get.mockResolvedValue(body([], 0));
    render(<RadioDeviceHistory deviceId={8} />);
    expect(await screen.findByText('لا عينات محفوظة في هذه النافذة')).toBeInTheDocument();
    await userEvent.click(screen.getByText('أسبوع'));
    await waitFor(() => expect(mocks.get).toHaveBeenLastCalledWith('/radios/8/series', { params: { window: '7d' } }));
    expect(screen.queryByText(/جامع.*مطفأ/)).not.toBeInTheDocument();
  });
  it('لا يسمح للطلب السابق باستبدال نافذة أحدث', async () => {
    let oldResolve: (value: any) => void = () => {};
    mocks.get.mockImplementationOnce(() => new Promise((resolve) => { oldResolve = resolve; }));
    mocks.get.mockResolvedValue(body([{ signalDbm: -55 }]));
    render(<RadioDeviceHistory deviceId={8} />);
    await userEvent.click(screen.getByText('أسبوع'));
    await waitFor(() => expect(mocks.chart.mock.calls.at(-1)?.[0].data[0].signal).toBe(-55));
    oldResolve(body([{ signalDbm: -95 }]));
    await waitFor(() => expect(mocks.chart.mock.calls.at(-1)![0].data[0].signal).toBe(-55));
  });
  it('لا يعرض رفض الخادم كنافذة بلا عينات', async () => {
    mocks.get.mockResolvedValue({ data: { success: false, data: null } });
    render(<RadioDeviceHistory deviceId={8} />);
    expect(await screen.findByRole('alert')).toHaveTextContent('تعذّرت قراءة السجل التاريخي');
    expect(screen.queryByText('لا عينات محفوظة في هذه النافذة')).not.toBeInTheDocument();
  });
  it('يعرض خطأ عربياً بدلاً من رسالة النقل الأجنبية', async () => {
    mocks.get.mockRejectedValue(new Error('Network Error'));
    render(<RadioDeviceHistory deviceId={8} />);
    expect(await screen.findByRole('alert')).toHaveTextContent('تعذّرت قراءة السجل التاريخي');
    expect(screen.queryByText('Network Error')).not.toBeInTheDocument();
  });
});
