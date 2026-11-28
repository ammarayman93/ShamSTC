import { Component, type ErrorInfo, type ReactNode } from 'react';
import { Alert, AlertTitle, Box, Button } from '@mui/material';
import { Refresh as RefreshIcon } from '@mui/icons-material';

type Props = { children: ReactNode };
type State = { error: Error | null };

// صفحة واحدة مكسورة ما لازم تُبيضّ التطبيق كله: بدّل الشاشة الفارغة ببطاقة خطأ مع إعادة محاولة.
export default class PageErrorBoundary extends Component<Props, State> {
    state: State = { error: null };

    static getDerivedStateFromError(error: Error): State {
        return { error };
    }

    componentDidCatch(error: Error, info: ErrorInfo) {
        console.error('Page crashed:', error, info.componentStack);
    }

    render() {
        const { error } = this.state;
        if (!error) return this.props.children;
        return (
            <Box sx={{ maxWidth: 640, mx: 'auto', mt: 4 }}>
                <Alert
                    severity="error"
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
                    <AlertTitle>تعذّر عرض هذه الصفحة</AlertTitle>
                    {error.message || 'خطأ غير متوقع أثناء العرض.'}
                </Alert>
            </Box>
        );
    }
}
