import { useEffect, useState } from 'react';
import {
  Button, Dialog, DialogActions, DialogContent, DialogContentText, DialogTitle, TextField,
} from '@mui/material';

// الحارسُ في الخادمِ يرفضُ الحذفَ إذا لم يُسمَّ سببٌ، لكنَّ الرفضَ بعدَ الضغطِ يتركُ
// الموظّفَ أمامَ رسالةِ خطأٍ لا أمامَ قرارٍ يتّخذُهُ. هنا يُسألُ السببُ قبلَ الإرسالِ
// ويرتبطُ بهِ زرُّ التنفيذِ، فمَن لا يملكُ سبباً يكتبُهُ لا يمحُو مستنداً له أثرٌ.
// السببُ لا يُبعَثُ وحدهُ زينةً: يُحفَظُ في سجلِّ التدقيقِ وفي notes الحركةِ العاكسةِ،
// فهو الشاهدُ الوحيدُ على مَن قرَّرَ النقضَ ولماذا.

export const REASON_LIMIT = 180;

export type DeletionTarget = {
  id: number;
  number: string;
};

interface Props {
  target: DeletionTarget | null;
  partyLabel: string;
  onCancel: () => void;
  onConfirm: (id: number, reason: string) => void;
}

export default function DeleteReasonDialog({ target, partyLabel, onCancel, onConfirm }: Props) {
  const [reason, setReason] = useState('');

  useEffect(() => {
    if (target) setReason('');
  }, [target]);

  const stated = reason.trim();

  return (
    <Dialog open={!!target} onClose={onCancel} maxWidth="sm" fullWidth>
      <DialogTitle>حذفٌ بمسؤوليَّةٍ</DialogTitle>
      <DialogContent>
        <DialogContentText sx={{ lineHeight: 1.8, mb: 2 }}>
          فاتورةُ {partyLabel} «{target?.number || '—'}» خلَّفتْ حركاتٍ وقيوداً في الدفترِ،
          فحذفُها محوٌ للشاهدِ. السببُ الذي تكتبُهُ يبقى في سجلِّ التدقيقِ وفي حركةِ العكسِ.
        </DialogContentText>
        <TextField
          fullWidth
          multiline
          minRows={3}
          autoFocus
          label="سببُ الحذفِ"
          value={reason}
          onChange={(e) => setReason(e.target.value)}
          helperText={`لا يُنفَّذُ الحذفُ قبلَ أن تسمِيَ سبباً يُنسبُ إليكَ (${REASON_LIMIT} حرفاً كحدٍّ أقصى)`}
          inputProps={{ maxLength: REASON_LIMIT }}
        />
      </DialogContent>
      <DialogActions>
        <Button onClick={onCancel} color="inherit">تراجع</Button>
        <Button
          color="error"
          variant="contained"
          disabled={!stated}
          onClick={() => target && onConfirm(target.id, stated)}
        >
          حذفٌ نهائيٌّ
        </Button>
      </DialogActions>
    </Dialog>
  );
}
