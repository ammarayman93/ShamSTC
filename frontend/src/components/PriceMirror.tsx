import { Box, Chip, Tooltip, Typography } from '@mui/material';
import {
  MANUAL_PRICE_HINT, MANUAL_PRICE_LABEL, amount, manualPrice, pricePair,
} from '../services/money';

/**
 * رقمٌ بعملةِ المستندِ وسطرٌ تحته بالليرةِ. البطاقةُ تُعرَضُ بعملتِها والسطرُ ما وُقِّعَ
 * عليهِ يومَهُ، فلا يُعادُ تقييمُ تاريخٍ بسوقٍ متأخّرٍ ولا يُختلَقُ صفرٌ حيثُ لا لقطةَ:
 * «لا سعرَ صرفٍ» غيرُ «لا ثمنَ»، والأولى تُلوَّنُ لأنَّ الموظّفَ يحتاجُ أن يسألَ عنها.
 *
 * الشارةُ لبطاقةٍ كُتِبَت ليرتُها بيدِ موظفٍ: رقمُها الليرِيُّ يتحرَّكُ معَ السوقِ كلَّ
 * صباحٍ دونَ أن يلمسَ أحدٌ رقمَ البطاقةِ، فبلا شارةٍ يُقرأُ ذلكَ خطأً في الحسابِ.
 */
export default function PriceMirror({
  price, currency, liraValue, exchangeRate, manual, strong = false, missing,
}: {
  price: number | string | null | undefined;
  currency?: string | null;
  liraValue?: number | string | null;
  exchangeRate?: number | string | null;
  manual?: boolean | null;
  strong?: boolean;
  missing?: string;
}) {
  const pair = pricePair(price, currency, liraValue, missing);
  return (
    <Box sx={{ minWidth: 0 }}>
      <Typography variant="body2" fontWeight={strong ? 600 : 400} noWrap title={pair.main}>
        {pair.main}
      </Typography>
      {pair.sub && (
        <Typography
          variant="caption"
          data-testid="price-mirror-line"
          display="block"
          noWrap
          color={pair.mirrored ? 'text.secondary' : 'warning.main'}
          title={exchangeRate ? `سعرُ الصرفِ الموقَّعُ على هذا السطرِ: ${amount(Number(exchangeRate), 0)}` : undefined}
        >
          {pair.sub}
        </Typography>
      )}
      {manualPrice(manual) && (
        <Tooltip title={MANUAL_PRICE_HINT}>
          <Chip
            size="small"
            data-testid="manual-price-chip"
            label={MANUAL_PRICE_LABEL}
            color="warning"
            variant="outlined"
            sx={{ mt: 0.25, maxWidth: '100%' }}
          />
        </Tooltip>
      )}
    </Box>
  );
}
