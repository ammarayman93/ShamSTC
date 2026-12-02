import { useEffect, useState } from 'react';
import {
  Box, Grid, Paper, Radio, RadioGroup, FormControlLabel, FormControl, InputLabel,
  Select, MenuItem, TextField, Typography, Chip,
} from '@mui/material';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';

export interface ReceivePointValue {
  /** '' = لم تُحدَّد بعد — صحن أو Dish أو علبة أو Box */
  receiveType: string;
  dishIp: string;
  distributionPointId: number | '';
  boxNumber: string;
}

export const emptyReceivePoint: ReceivePointValue = {
  receiveType: '',
  dishIp: '',
  distributionPointId: '',
  boxNumber: '',
};

/** IPv4 مكتوبٌ بخانات وأربع نقاط — اسم مضيف لا يكفي، فعنوان الصحن يُدهن به الماسح. */
export function isIPv4(value: string): boolean {
  const m = String(value || '').trim().match(/^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})$/);
  return !!m && m.slice(1).every((p) => Number(p) <= 255);
}

/**
 * نقطة الاستقبال على بطاقة المشترك: صحنٌ بعنوان إدارته، أو علبةٌ في نقطة توزيع
 * باسمها ورقمها. النقطتان تُداران من شاشة «نقاط التوزيع» — هنا يُنتقى الاسم فقط،
 * فكتابةُ اسمٍ حرٍّ كانت تُنتج «نقطة 3» في كل فرعٍ بمعنى مختلف.
 */
export function ReceivePointFields({
  value,
  onChange,
  disabled,
}: {
  value: ReceivePointValue;
  onChange: (patch: Partial<ReceivePointValue>) => void;
  disabled?: boolean;
}) {
  const [points, setPoints] = useState<any[]>([]);
  const [loaded, setLoaded] = useState(false);

  useEffect(() => {
    api.get('/clients/distribution-points/options')
      .then((res) => {
        const body = res.data;
        const list = Array.isArray(body) ? body : body?.data ?? body?.Data ?? [];
        setPoints(Array.isArray(list) ? list : []);
        noteRead('نقاط التوزيع');
      })
      // نقطةٌ لم تُعرَفْ لا تعني أنَّ لا نقطةً: من يرى الصمتَ «لا شيءَ» يكتبُ اسمَ
      // النقطةِ نصّاً حرّاً، فيصيرُ «نقطة 3» اسماً يتكرَّرُ في كلِّ فرعٍ بمعنىً مختلفٍ.
      .catch((err) => { noteUnread('نقاط التوزيع', err); setPoints([]); })
      .finally(() => setLoaded(true));
  }, []);

  const selected = points.find((p) => Number(p.id) === Number(value.distributionPointId));
  const type = value.receiveType === 'Dish' || value.receiveType === 'صحن'
    ? 'Dish' : (value.receiveType === 'Box' || value.receiveType === 'علبة' ? 'Box' : '');

  return (
    <Paper variant="outlined" sx={{ p: 2, bgcolor: type ? 'primary.50' : 'background.paper' }}>
      <Box display="flex" alignItems="center" gap={1} mb={1} flexWrap="wrap">
        <Typography variant="subtitle2" fontWeight={700}>نقطة الاستقبال</Typography>
        <Typography variant="caption" color="text.secondary">
          كيف يصل البث إلى البيت — صحنٌ بعنوانه أو علبةٌ في نقطة توزيع
        </Typography>
      </Box>

      <FormControl component="fieldset" size="small" disabled={disabled}>
        <RadioGroup
          row
          value={type}
          onChange={(e) => onChange({
            receiveType: e.target.value,
            // النوعُ يتبدّل: تُترك حقوله لا تُنقل، فيبقى عنوانُ صحنٍ على بطاقة علبة
            dishIp: e.target.value === 'Dish' ? value.dishIp : '',
            distributionPointId: e.target.value === 'Box' ? value.distributionPointId : '',
            boxNumber: e.target.value === 'Box' ? value.boxNumber : '',
          })}
        >
          <FormControlLabel value="" control={<Radio size="small" />} label="لم تُحدَّد" />
          <FormControlLabel value="Dish" control={<Radio size="small" />} label="صحن (IP)" />
          <FormControlLabel value="Box" control={<Radio size="small" />} label="من علبة" />
        </RadioGroup>
      </FormControl>

      {type === 'Dish' && (
        <Grid container spacing={2} mt={0.5}>
          <Grid item xs={12} md={6}>
            <TextField
              fullWidth
              size="small"
              disabled={disabled}
              label="IP الصحن المستقبِل *"
              value={value.dishIp}
              onChange={(e) => onChange({ dishIp: e.target.value.trim() })}
              error={value.dishIp.length > 0 && !isIPv4(value.dishIp)}
              helperText={
                value.dishIp.length > 0 && !isIPv4(value.dishIp)
                  ? 'أربع خانات بفواصل، مثال 192.168.10.44'
                  : 'عنوان إدارة الهوائي المستقبِل — مثال 192.168.10.44'
              }
            />
          </Grid>
        </Grid>
      )}

      {type === 'Box' && (
        <Grid container spacing={2} mt={0.5}>
          <Grid item xs={12} md={6}>
            <FormControl fullWidth size="small" disabled={disabled}>
              <InputLabel id="rp-point-label">اسم النقطة *</InputLabel>
              <Select
                labelId="rp-point-label"
                label="اسم النقطة *"
                value={value.distributionPointId === '' ? '' : Number(value.distributionPointId)}
                onChange={(e) => onChange({ distributionPointId: e.target.value === '' ? '' : Number(e.target.value) })}
              >
                <MenuItem value="">— اختر النقطة —</MenuItem>
                {points.map((p) => (
                  <MenuItem key={p.id} value={Number(p.id)}>
                    {p.name}{p.towerName ? ` — ${p.towerName}` : ''}
                  </MenuItem>
                ))}
              </Select>
              {loaded && points.length === 0 && (
                <Typography variant="caption" color="warning.main" sx={{ mt: 0.5 }}>
                  لا نقاط بعد — أضفها من شاشة «نقاط التوزيع» ثم أعد فتح هذه النافذة
                </Typography>
              )}
            </FormControl>
          </Grid>
          <Grid item xs={12} md={6}>
            <TextField
              fullWidth
              size="small"
              disabled={disabled}
              label="رقم العلبة *"
              value={value.boxNumber}
              onChange={(e) => onChange({ boxNumber: e.target.value })}
              helperText={
                selected && Number(selected.boxCount) > 0
                  ? `النقطة فيها ${Number(selected.boxCount)} علبة معدودة`
                  : 'الرقم المكتوب على العلبة نفسها'
              }
            />
          </Grid>
        </Grid>
      )}

      {type && (
        <Box mt={1}>
          <Chip
            size="small"
            color={type === 'Dish' ? 'info' : 'success'}
            label={type === 'Dish'
              ? `صحن: ${value.dishIp || 'بلا عنوان'}`
              : `${selected ? 'من ' + selected.name : 'بدون نقطة'}${value.boxNumber ? ` — علبة ${value.boxNumber}` : ''}`}
          />
        </Box>
      )}
    </Paper>
  );
}
