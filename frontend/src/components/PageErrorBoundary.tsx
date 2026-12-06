import { Component, type ErrorInfo, type ReactNode } from 'react';
import { Alert, AlertTitle, Box, Button } from '@mui/material';
import { Refresh as RefreshIcon } from '@mui/icons-material';

type Props = { children: ReactNode };
type State = { error: Error | null };

const RELOAD_MARK = 'shamstc:stale-chunk-reload';
const RELOAD_WINDOW_MS = 15000;

/**
 * بعدَ كلِّ نشرٍ يتغيّرُ اسمُ الحزمةِ (`Subscriber360-<hash>.js`)، والمتصفحُ الذي تركَ
 * الصفحةَ مفتوحةً يطلبُ الاسمَ القديمَ فيأخذُ ٤٠٤. و`React.lazy` يحفظُ الوعدَ المرفوضَ،
 * فزرُّ «إعادةِ المحاولةِ» يسقطُ على الرفضِ نفسِهِ ولا يعيدُ الطلبَ: تحميلُ الصفحةِ من
 * جديدٍ هو ما يجلبُ `index.html` الذي يعرفُ الأسماءَ الجديدة.
 */
const isStaleChunk = (error: Error) =>
    /dynamically imported module|Loading (chunk|CSS chunk)|Failed to fetch dynamically|Importing a module script failed/i
        .test(`${error?.name} ${error?.message}`);

const justReloaded = () =>
    Date.now() - Number(sessionStorage.getItem(RELOAD_MARK) || '0') < RELOAD_WINDOW_MS;

// صفحة واحدة مكسورة ما لازم تُبيضّ التطبيق كله: بدّل الشاشة الفارغة ببطاقة خطأ مع إعادة محاولة.
export default class PageErrorBoundary extends Component<Props, State> {
    state: State = { error: null };

    static getDerivedStateFromError(error: Error): State {
        return { error };
    }

    componentDidCatch(error: Error, info: ErrorInfo) {
        console.error('Page crashed:', error, info.componentStack);
        // نافذةُ خمسةَ عشرَ ثانيةً تمنعُ الدورةَ المفتوحةَ: إن عادَ الفشلُ بعدَ التحديثِ
        // فالسببُ غيرُ اسمِ الحزمةِ، والبطاقةُ تُقرأُ ولا يُعادُ تحميلُ الشاشةِ بلا نهاية.
        if (isStaleChunk(error) && !justReloaded()) {
            sessionStorage.setItem(RELOAD_MARK, String(Date.now()));
            window.location.reload();
        }
    }

    render() {
        const { error } = this.state;
        if (!error) return this.props.children;
        const stale = isStaleChunk(error);
        return (
            <Box sx={{ maxWidth: 640, mx: 'auto', mt: 4 }}>
                <Alert
                    severity={stale ? 'warning' : 'error'}
                    action={
                        <Button
                            color="inherit"
                            size="small"
                            startIcon={<RefreshIcon />}
                            onClick={() => this.setState({ error: null })}
                        >
                            إعادة المحاولة
                        </Button>
                    }
                >
                    <AlertTitle>{stale ? 'جرى نشرُ نسخةٍ جديدةٍ من اللوحة' : 'تعذّر عرض هذه الصفحة'}</AlertTitle>
                    {stale
                        ? 'كانت الصفحةُ مفتوحةً قبلَ النشرِ فطلبَت ملفاً لم يعد موجوداً — تُحدَّثُ الصفحةُ الآنَ من تلقاءِ نفسها، وإن تكرَّرَ فحدِّثْها بيدِكَ.'
                        : (error.message || 'خطأ غير متوقع أثناء العرض.')}
                </Alert>
            </Box>
        );
    }
}
