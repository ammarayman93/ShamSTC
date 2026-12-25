import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import PriceMirror from './PriceMirror';
import {
  LINE_SNAPSHOT_MISSING, MANUAL_PRICE_LABEL, amount, liraMirror, priced,
} from '../services/money';

// المُصرِّفُ واحدٌ وثلاثُ شاشاتٍ تقرأُ منهُ: لو تفرَّقَ سطرُ الليرةِ في كلِّ شاشةٍ
// لصارتِ الشاشةُ تُخبِرُ بليرةٍ والخادِمُ يُقيِّدُ بأخرى. الاختبارُ هُنا على العقدِ
// لا على التنسيقِ — أيُّ رقمٍ يقرؤُهُ الموظّفُ يجبُ أن يكونَ رقمَ البطاقةِ لا رقمَ السوقِ.

describe('سطرا السعرِ: عملةُ البطاقةِ وفوقَها ليرتُها', () => {
  it('بطاقةٌ دولارِيَّةٌ بلقطةٍ: رقمُها بعملتِها وتحتَهُ ليرتُها المحسوبُ', () => {
    render(<PriceMirror price={120} currency="USD" liraValue={130000} />);
    expect(screen.getByText(priced(120, 'USD'))).toBeInTheDocument();
    expect(screen.getByTestId('price-mirror-line')).toHaveTextContent(liraMirror(130000, 'USD'));
  });

  it('بطاقةٌ دولارِيَّةٌ بلا سوقٍ محفوظٍ: السطرُ الثاني يُسمِّي الغيابَ ولا يصفرُ', () => {
    render(<PriceMirror price={120} currency="USD" liraValue={null} />);
    expect(screen.getByTestId('price-mirror-line')).toHaveTextContent('لا سعرَ صرفٍ مسجَّلاً');
  });

  it('سطرٌ في فاتورةٍ بلا لقطةٍ تاريخٌ لا صفرٌ: الشاشةُ تسمِّي اللقطةَ لا السوقَ', () => {
    render(<PriceMirror price={120} currency="USD" liraValue={null} missing={LINE_SNAPSHOT_MISSING} />);
    expect(screen.getByTestId('price-mirror-line')).toHaveTextContent(LINE_SNAPSHOT_MISSING);
  });

  it('بطاقةٌ ليرِيَّةٌ لا تُقلَّدُ بنفسِها: سطرٌ واحدٌ لا «ليرةٌ تحتَ ليرةٍ»', () => {
    render(<PriceMirror price={130000} currency="SYP" liraValue={130000} />);
    expect(screen.getByText(priced(130000, 'SYP'))).toBeInTheDocument();
    expect(screen.queryByTestId('price-mirror-line')).toBeNull();
  });

  it('شارةُ اليدِ تظهرُ عندَ priceManualOverride وحدَها', () => {
    const { rerender } = render(<PriceMirror price={120} currency="USD" liraValue={130000} manual />);
    expect(screen.getByTestId('manual-price-chip')).toHaveTextContent(MANUAL_PRICE_LABEL);
    rerender(<PriceMirror price={120} currency="USD" liraValue={130000} manual={false} />);
    expect(screen.queryByTestId('manual-price-chip')).toBeNull();
  });

  it('سطرُ السعرِ الموقَّعِ على السطرِ يُقرَأُ في تلميحِهِ لا في رأسِ الفاتورةِ', () => {
    render(<PriceMirror price={120} currency="USD" liraValue={126000} exchangeRate={1050} />);
    expect(screen.getByTestId('price-mirror-line')).toHaveAttribute(
      'title',
      expect.stringContaining(amount(1050, 0)),
    );
  });
});
