import { createContext, useCallback, useContext, useRef, useState, type ReactNode } from 'react';
import { Button, Dialog, DialogActions, DialogContent, DialogContentText, DialogTitle } from '@mui/material';

// حوارُ المتصفح الأصلي (window.confirm) يحجب الصفحةَ بلغة النظام وبخطٍّ لا يشبه اللوحة،
// وعلى شاشة نقطة البيع يتحوّل إلى مربع أندرويد لا يمكن لموظف الكاشير أن يتخطّاه بخطأ.
// هنا يبقى التأكيدُ داخل السمة، ومفتوحاً حتى يُجاب — والإجابةُ الوحيدة المقبولة صريحة.

interface Opts {
    title?: string;
    confirmText?: string;
    danger?: boolean;
}

type Ask = (text: string, opts?: Opts) => Promise<boolean>;

const confirmContext = createContext<Ask>(async () => false);

export function ConfirmProvider({ children }: { children: ReactNode }) {
    const [question, setQuestion] = useState<{ text: string } & Opts | null>(null);
    const resolver = useRef<((v: boolean) => void) | null>(null);

    const answer = useCallback((value: boolean) => {
        const settle = resolver.current;
        resolver.current = null;
        setQuestion(null);
        settle?.(value);
    }, []);

    // سؤالٌ فوق سؤالٍ مفتوح (نقرةٌ مزدوجة): يُجاب الأولُ بالرفض ولا يعلّق انتظاره.
    const ask = useCallback<Ask>((text, opts) => {
        answer(false);
        return new Promise<boolean>((resolve) => {
            resolver.current = resolve;
            setQuestion({ text, ...opts });
        });
    }, [answer]);

    return (
        <confirmContext.Provider value={ask}>
            {children}
            <Dialog open={!!question} onClose={() => answer(false)} maxWidth="xs" fullWidth>
                <DialogTitle>{question?.title || 'تأكيد العملية'}</DialogTitle>
                <DialogContent>
                    <DialogContentText sx={{ whiteSpace: 'pre-line', lineHeight: 1.8 }}>{question?.text}</DialogContentText>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => answer(false)} color="inherit">تراجع</Button>
                    <Button onClick={() => answer(true)} variant="contained" color={question?.danger ? 'error' : 'primary'} autoFocus>
                        {question?.confirmText || 'تأكيد'}
                    </Button>
                </DialogActions>
            </Dialog>
        </confirmContext.Provider>
    );
}

export const useConfirm = () => useContext(confirmContext);
