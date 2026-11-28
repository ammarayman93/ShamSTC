import { ReactNode } from 'react';
import { Navigate } from 'react-router-dom';
import { useAuth } from '../context/AuthContext';
import { CircularProgress, Box } from '@mui/material';

interface PrivateRouteProps {
  children: ReactNode;
  /** «staff» للوحة الإدارة و«client» للبوابة: توكن العميل لا يدخل مسارات الموظفين */
  scope?: 'staff' | 'client';
}

export default function PrivateRoute({ children, scope }: PrivateRouteProps) {
  const { isAuthenticated, loading, isClient } = useAuth();

  if (loading) {
    return (
      <Box display="flex" justifyContent="center" alignItems="center" minHeight="100vh">
        <CircularProgress />
      </Box>
    );
  }

  if (!isAuthenticated) return <Navigate to="/login" replace />;
  if (scope === 'staff' && isClient) return <Navigate to="/portal" replace />;
  if (scope === 'client' && !isClient) return <Navigate to="/dashboard" replace />;

  return <>{children}</>;
}