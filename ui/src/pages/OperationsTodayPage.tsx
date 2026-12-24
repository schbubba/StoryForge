import { useState, type FormEvent } from 'react';
import { useNavigate } from 'react-router-dom';
import { operationsApi } from '../api/operationsApi';
import {
  ErrorNotice,
  LoadingState,
  PermissionDenied,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import { permissionRequiredText } from '../lib/permissions';
import {
  SessionPermissionsBoundary,
  useSessionPermissions,
} from '../lib/sessionPermissions';
import { useAsyncLoad } from '../lib/useAsyncLoad';
import {
  OperationsNav,
  parseJsonObject,
} from './operations/shared';
import { OperationsSection } from './OperationsTodayOperationsSection';
import { ClientsSection } from './OperationsTodayClientsSection';
import {
  AttentionNowSection,
  AtRiskSection,
  BottlenecksSection,
  DueTodaySection,
  OverdueSection,
} from './OperationsTodaySections';

export function OperationsTodayPage() {
  return (
    <SessionPermissionsBoundary>
      <OperationsTodayContent />
    </SessionPermissionsBoundary>
  );
}

function OperationsTodayContent() {
  const { can, permissions } = useSessionPermissions();
  const canRead = can('operations.read');
  const canWrite = can('operations.write');
  const navigate = useNavigate();
  const load = () =>
    Promise.all([
      operationsApi.operationsToday(),
      operationsApi.operationsOverdue(),
      operationsApi.atRiskView(),
      operationsApi.bottlenecks(),
      operationsApi.operations(),
      operationsApi.parties(),
      operationsApi.operationsHome().catch(() => null),
    ]).then(([today, overdue, atRisk, bottlenecks, operations, parties, home]) => ({
      today,
      overdue,
      atRisk,
      bottlenecks,
      operations: operations.items,
      parties: parties.items,
      home,
    }));
  const { data, error, busy, reload } = useAsyncLoad(load, canRead);
  const [operationTypeKey, setOperationTypeKey] = useState('engagement');
  const [title, setTitle] = useState('');
  const [fieldsText, setFieldsText] = useState(
    '{"engagement_summary":"","service_line":"advisory"}',
  );
  const [selectedPartyId, setSelectedPartyId] = useState('');
  const [partyName, setPartyName] = useState('');
  const [partyKind, setPartyKind] = useState('organization');
  const [partyError, setPartyError] = useState<string | null>(null);
  const [partyBusy, setPartyBusy] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  if (!canRead) {
    return (
      <>
        <PageHeader title="Operations today" />
        <PermissionDenied>
          {permissionRequiredText(
            'Viewing operations',
            'operations.read',
            permissions,
          ) ?? 'Operations need the operations.read permission.'}
        </PermissionDenied>
      </>
    );
  }

  const submitOperation = async (event: FormEvent) => {
    event.preventDefault();
    setFormError(null);
    let fields: Record<string, unknown>;
    try {
      fields = parseJsonObject(fieldsText);
    } catch (cause) {
      setFormError(cause instanceof Error ? cause.message : 'Invalid fields.');
      return;
    }
    setSubmitting(true);
    try {
      const created = await operationsApi.createOperation({
        operationTypeKey: operationTypeKey.trim(),
        title: title.trim(),
        partyId: selectedPartyId || undefined,
        fields,
      });
      setTitle('');
      navigate(`/operations/${encodeURIComponent(created.operationId)}`);
    } catch (cause) {
      setFormError(
        cause instanceof Error ? cause.message : 'Could not create operation.',
      );
    } finally {
      setSubmitting(false);
    }
  };

  const submitParty = async (event: FormEvent) => {
    event.preventDefault();
    setPartyError(null);
    setPartyBusy(true);
    try {
      const created = await operationsApi.createParty({
        displayName: partyName.trim(),
        kind: partyKind,
      });
      setPartyName('');
      setSelectedPartyId(created.partyId);
      reload();
    } catch (cause) {
      setPartyError(
        cause instanceof Error ? cause.message : 'Could not create client.',
      );
    } finally {
      setPartyBusy(false);
    }
  };

  return (
    <>
      <PageHeader
        title="Operations today"
        description="Work due in your local day, overdue items and waiting decisions."
      />
      <OperationsNav />
      {busy && !data && <LoadingState label="Loading today's operations…" />}
      {error && (
        <ErrorNotice
          error={error}
          title="Could not load operations"
          onRetry={reload}
        />
      )}
      {data && (
        <div className="operations-stack">
          {data.home && <AttentionNowSection home={data.home} />}
          <DueTodaySection today={data.today} />
          <OverdueSection overdue={data.overdue} />
          <AtRiskSection atRisk={data.atRisk} />
          <BottlenecksSection bottlenecks={data.bottlenecks} />
          <ClientsSection
            parties={data.parties}
            canWrite={canWrite}
            partyName={partyName}
            partyKind={partyKind}
            partyError={partyError}
            partyBusy={partyBusy}
            onPartyNameChange={setPartyName}
            onPartyKindChange={setPartyKind}
            onSubmit={submitParty}
          />
          <OperationsSection
            operations={data.operations}
            parties={data.parties}
            canWrite={canWrite}
            operationTypeKey={operationTypeKey}
            title={title}
            fieldsText={fieldsText}
            selectedPartyId={selectedPartyId}
            formError={formError}
            submitting={submitting}
            onOperationTypeKeyChange={setOperationTypeKey}
            onTitleChange={setTitle}
            onFieldsTextChange={setFieldsText}
            onSelectedPartyIdChange={setSelectedPartyId}
            onSubmit={submitOperation}
          />
        </div>
      )}
    </>
  );
}
