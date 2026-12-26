import { useEffect, useState } from 'react';
import { Route, Routes } from 'react-router-dom';
import { api, ApiError, type Me } from './api/client';
import { onSessionExpired } from './api/session';
import { SessionPermissionsProvider } from './lib/sessionPermissions';
import { OrganizationProvider } from './lib/organizationContext';
import { ErrorBoundary } from './components/ErrorBoundary';
import { LoadingState } from './components/Feedback';
import { Layout } from './components/Layout';
import { ApprovalsPage } from './pages/ApprovalsPage';
import { ArtifactsPage } from './pages/ArtifactsPage';
import { BatchPage } from './pages/BatchPage';
import { BatchesPage } from './pages/BatchesPage';
import { CalendarPage } from './pages/CalendarPage';
import { CatalogPage } from './pages/CatalogPage';
import { DecisionsPage } from './pages/DecisionsPage';
import { DefinitionsPage } from './pages/DefinitionsPage';
import { LoginPage } from './pages/LoginPage';
import { NotFoundPage } from './pages/NotFoundPage';
import { OperationDetailPage } from './pages/OperationDetailPage';
import { OperationsCalendarsPage } from './pages/OperationsCalendarsPage';
import { OperationsIntegrationsPage } from './pages/OperationsIntegrationsPage';
import { OperationsReportsPage } from './pages/OperationsReportsPage';
import { OperationsResourcesPage } from './pages/OperationsResourcesPage';
import { OperationsTodayPage } from './pages/OperationsTodayPage';
import { OrganizationsPage } from './pages/OrganizationsPage';
import { ProjectPage } from './pages/ProjectPage';
import { ProjectsPage } from './pages/ProjectsPage';
import { QueueDetailPage } from './pages/QueueDetailPage';
import { QueuesPage } from './pages/QueuesPage';
import { ReportingPage } from './pages/ReportingPage';
import { RulesFailuresPage } from './pages/RulesFailuresPage';
import { SetupPage } from './pages/SetupPage';
import { RunPage } from './pages/RunPage';
import { RunsPage } from './pages/RunsPage';
import { SettingsPage } from './pages/SettingsPage';
import { WorkflowBuilderPage } from './pages/WorkflowBuilderPage';
import { WorkItemDetailPage } from './pages/WorkItemDetailPage';
import { WorkItemsPage } from './pages/WorkItemsPage';

interface AuthState {
  status: 'loading' | 'login' | 'ready';
  expired: boolean;
}

function AppContent() {
  const [auth, setAuth] = useState<AuthState>({ status: 'loading', expired: false });
  const [identity, setIdentity] = useState<Me | null>(null);
  const setup = window.location.pathname === '/setup';

  useEffect(() => {
    if (setup) {
      return;
    }

    const unsubscribe = onSessionExpired(() => {
      setIdentity(null);
      setAuth((current) =>
        current.status === 'login'
          ? current
          : { status: 'login', expired: true },
      );
    });
    api
      .me()
      .then((me) => {
        setIdentity(me);
        setAuth((current) =>
          current.status === 'login'
            ? current
            : { status: 'ready', expired: false },
        );
      })
      .catch((error: unknown) => {
        setIdentity(null);
        setAuth((current) =>
          current.status === 'login'
            ? current
            : error instanceof ApiError && error.status === 401
              ? { status: 'login', expired: false }
              : { status: 'ready', expired: false },
        );
      });
    return unsubscribe;
  }, [setup]);

  if (setup) {
    return <SetupPage />;
  }

  if (auth.status === 'loading') {
    return (
      <main className="connect error-shell">
        <LoadingState label="Checking the host session…" />
      </main>
    );
  }

  if (auth.status === 'login') {
    return (
      <LoginPage
        notice={
          auth.expired ? 'Your session expired. Sign in again to continue.' : null
        }
      />
    );
  }

  return (
    <SessionPermissionsProvider identity={identity}>
      <OrganizationProvider
        identity={identity}
        onIdentityChange={(next) => setIdentity(next)}
      >
        <Routes>
          <Route element={<Layout />}>
            <Route index element={<CatalogPage />} />
            <Route path="workflow-builder" element={<WorkflowBuilderPage />} />
            <Route path="projects" element={<ProjectsPage />} />
            <Route path="projects/:projectId" element={<ProjectPage />} />
            <Route path="artifacts" element={<ArtifactsPage />} />
            <Route path="runs" element={<RunsPage />} />
            <Route path="runs/:runId" element={<RunPage />} />
            <Route path="approvals" element={<ApprovalsPage />} />
            <Route path="batches" element={<BatchesPage />} />
            <Route path="batches/:batchId" element={<BatchPage />} />
            <Route path="calendar" element={<CalendarPage />} />
            <Route path="operations" element={<OperationsTodayPage />} />
            <Route path="operations/work-items" element={<WorkItemsPage />} />
            <Route
              path="operations/work-items/:workItemId"
              element={<WorkItemDetailPage />}
            />
            <Route path="operations/queues" element={<QueuesPage />} />
            <Route
              path="operations/queues/:queueId"
              element={<QueueDetailPage />}
            />
            <Route path="operations/decisions" element={<DecisionsPage />} />
            <Route path="operations/definitions" element={<DefinitionsPage />} />
            <Route path="operations/rules" element={<RulesFailuresPage />} />
            <Route
              path="operations/calendars"
              element={<OperationsCalendarsPage />}
            />
            <Route
              path="operations/resources"
              element={<OperationsResourcesPage />}
            />
            <Route
              path="operations/integrations"
              element={<OperationsIntegrationsPage />}
            />
            <Route
              path="operations/reports"
              element={<OperationsReportsPage />}
            />
            <Route
              path="operations/:operationId"
              element={<OperationDetailPage />}
            />
            <Route path="reporting" element={<ReportingPage />} />
            <Route path="organizations" element={<OrganizationsPage />} />
            <Route path="settings" element={<SettingsPage />} />
            <Route path="*" element={<NotFoundPage />} />
          </Route>
        </Routes>
      </OrganizationProvider>
    </SessionPermissionsProvider>
  );
}

export default function App() {
  return (
    <ErrorBoundary>
      <AppContent />
    </ErrorBoundary>
  );
}
