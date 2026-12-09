import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import TowerRouterActions from './TowerRouterActions';

const mocks = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), ask: vi.fn() }));
vi.mock('../services/api', () => ({ default: { get: mocks.get, post: mocks.post } }));
vi.mock('./Confirm', () => ({ useConfirm: () => mocks.ask }));
beforeEach(() => { vi.resetAllMocks(); mocks.ask.mockResolvedValue(true); });

it('يقرأ الإعدادات عند الطلب ويعرض القسم الفارغ وغير المتاح', async () => {
  mocks.get.mockResolvedValue({ data: { data: { readAt: '2026-12-08T12:00:00Z', sections: [
    { key: 'interfaces', title: 'الواجهات', fields: ['name'], rows: [{ name: 'ether4' }], truncated: false },
    { key: 'routes', title: 'المسارات', fields: [], rows: [], truncated: false },
    { key: 'hotspot', title: 'البوابة', fields: [], rows: [], error: 'القسم غير متاح', truncated: false },
  ] } } });
  render(<TowerRouterActions deviceId={17} name="سيرفر القياس" onChanged={vi.fn()} />);
  expect(mocks.get).not.toHaveBeenCalled();
  await userEvent.click(screen.getByRole('button', { name: 'إعدادات السيرفر' }));
  expect(await screen.findByText('ether4')).toBeInTheDocument();
  expect(screen.getByText('لا سجلات في هذا القسم')).toBeInTheDocument();
  expect(screen.getByText('القسم غير متاح')).toBeInTheDocument();
  expect(mocks.post).not.toHaveBeenCalled();
  expect(mocks.get).toHaveBeenCalledWith('/mikrotik-devices/17/configuration', { timeout: 60000 });
});

it('يظهر فشل القراءة ويتيح إعادة المحاولة', async () => {
  mocks.get.mockRejectedValue({ response: { data: { message: 'تعذر الاتصال بالراوتر' } } });
  render(<TowerRouterActions deviceId={17} name="سيرفر القياس" onChanged={vi.fn()} />);
  await userEvent.click(screen.getByRole('button', { name: 'إعدادات السيرفر' }));
  expect(await screen.findByText('تعذر الاتصال بالراوتر')).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'إعادة القراءة' })).toBeEnabled();
});

it('يمرر نتيجة الاكتشاف للبرج دون تغيير إعدادات الراوتر', async () => {
  const onChanged = vi.fn();
  mocks.post.mockResolvedValue({ data: { data: { equipmentSeen: 2 }, message: 'أضيف جهازان إلى الجرد' } });
  render(<TowerRouterActions deviceId={17} name="سيرفر القياس" onChanged={onChanged} />);
  await userEvent.click(screen.getByRole('button', { name: 'قراءة التجهيزات' }));
  expect(await screen.findByText('أضيف جهازان إلى الجرد')).toBeInTheDocument();
  expect(onChanged).toHaveBeenCalledWith('أضيف جهازان إلى الجرد', false);
  expect(mocks.post).toHaveBeenCalledWith('/mikrotik-devices/17/scan-tower', {}, { timeout: 120000 });
});

it('لا يمسح الجرد عند إلغاء الطلب ولا يحوّل فشل القراءة إلى نجاح', async () => {
  mocks.ask.mockResolvedValueOnce(false);
  const onChanged = vi.fn();
  mocks.post.mockResolvedValue({ data: { data: { readFailure: 'لم يجب السيرفر' } } });
  render(<TowerRouterActions deviceId={17} name="سيرفر القياس" onChanged={onChanged} />);
  await userEvent.click(screen.getByRole('button', { name: 'قراءة التجهيزات' }));
  expect(mocks.post).not.toHaveBeenCalled();
  await userEvent.click(screen.getByRole('button', { name: 'قراءة التجهيزات' }));
  expect(await screen.findByText('لم يجب السيرفر')).toBeInTheDocument();
  expect(onChanged).toHaveBeenCalledWith('لم يجب السيرفر', true);
});
