import { useEffect, useState } from 'react';
import { Route, Routes } from 'react-router-dom';
import { api, ApiError } from './api/client';
import { ErrorBoundary } from './components/ErrorBoundary';
import { LoadingState } from './components/Feedback';
import { Layout } from './components/Layout';
import { CatalogPage } from './pages/CatalogPage';
import { LoginPage } from './pages/LoginPage';
import { NotFoundPage } from './pages/NotFoundPage';
import { ProjectPage } from './pages/ProjectPage';
import { ProjectsPage } from './pages/ProjectsPage';
import { SetupPage } from './pages/SetupPage';
import { RunPage } from './pages/RunPage';
import { RunsPage } from './pages/RunsPage';
import { SettingsPage } from './pages/SettingsPage';

function AppContent() {
  const [auth, setAuth] = useState<'loading' | 'login' | 'ready'>('loading');

  useEffect(() => {
    api
      .me()
      .then(() => setAuth('ready'))
      .catch((error: unknown) =>
        setAuth(error instanceof ApiError && error.status === 401 ? 'login' : 'ready'),
      );
  }, []);

  if (window.location.pathname === '/setup') {
    return <SetupPage />;
  }

  if (auth === 'loading') {
    return (
      <main className="connect error-shell">
        <LoadingState label="Checking the host session…" />
      </main>
    );
  }

  if (auth === 'login') {
    return <LoginPage />;
  }

  return (
    <Routes>
      <Route element={<Layout />}>
        <Route index element={<CatalogPage />} />
        <Route path="projects" element={<ProjectsPage />} />
        <Route path="projects/:projectId" element={<ProjectPage />} />
        <Route path="runs" element={<RunsPage />} />
        <Route path="runs/:runId" element={<RunPage />} />
        <Route path="settings" element={<SettingsPage />} />
        <Route path="*" element={<NotFoundPage />} />
      </Route>
    </Routes>
  );
}

export default function App() {
  return (
    <ErrorBoundary>
      <AppContent />
    </ErrorBoundary>
  );
}
