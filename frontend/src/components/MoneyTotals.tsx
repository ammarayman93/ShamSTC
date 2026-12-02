import { Box, Typography } from '@mui/material';
import { lira, priced } from '../services/money';

export interface CurrencyTotal {
  currency?: string | null;
  total?: number | string | null;
}

/**
 * قائمةُ أرقامٍ لا رقمٌ واحدٌ مُسمَّرٌ بليرة: الخادمُ يجمعُ داخلَ كلِّ عملةٍ ولا
 * يعبرُها، لأنَّ جمعَ خمسةِ آلافِ دولارٍ في خمسةِ ملايينِ ليرةٍ يُخرجُ عدداً لا
 * يساوي نقوداً ولا بضاعة. بلا هذهِ القائمةِ كانت الشاشةُ تُسمِّي الخلاصةَ ليرةً
 * لأنَّ الليرةَ عملةُ الدفاتر — وهوَ خطأٌ لا يظهرُ حتى يأتيَ من يسألُ عن الفرق.
 */
export default function MoneyTotals({ rows, variant }: { rows?: CurrencyTotal[] | null; variant?: 'h3' | 'h4' | 'h5' | 'h6' }) {
  const list = Array.isArray(rows) ? rows : [];
  const big = variant || (list.length > 1 ? 'h6' : 'h5');
  if (list.length === 0) return <Typography variant={big} fontWeight={700}>{lira(0)}</Typography>;
  return (
    <Box>
      {list.map((r) => (
        <Typography
          key={r.currency || 'SYP'}
          variant={big}
          fontWeight={700}
          sx={{ lineHeight: 1.35 }}
        >
          {priced(Number(r.total || 0), r.currency)}
        </Typography>
      ))}
    </Box>
  );
}
