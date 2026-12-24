import type { ReactElement } from 'react';
import { fireEvent, render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { describe, expect, it, vi } from 'vitest';
import type {
  AtRiskView,
  BottleneckView,
  Commitment,
  DecisionInboxItem,
  Operation,
  OperationsHome,
  OverdueView,
  Party,
  TodayView,
  WorkItem,
} from '../api/operationsApi';
import { ClientsSection } from './OperationsTodayClientsSection';
import { OperationsSection } from './OperationsTodayOperationsSection';
import {
  AtRiskSection,
  AttentionNowSection,
  BottlenecksSection,
  DueTodaySection,
  OverdueSection,
} from './OperationsTodaySections';

const party: Party = {
  partyId: 'party_1',
  organizationId: 'org_1',
  displayName: 'Acme',
  kind: 'organization',
  createdAt: '2026-12-22T09:00:00Z',
  updatedAt: '2026-12-22T09:00:00Z',
};

const workItem: WorkItem = {
  workItemId: 'wi_1',
  organizationId: 'org_1',
  kind: 'task',
  title: 'Follow up',
  status: 'open',
  priority: 'normal',
  readyForCompletion: true,
  completionBlockers: [],
  version: 1,
  createdAt: '2026-12-22T09:00:00Z',
  updatedAt: '2026-12-22T09:00:00Z',
};

const commitment: Commitment = {
  commitmentId: 'com_1',
  organizationId: 'org_1',
  operationId: 'op_1',
  kind: 'service',
  title: 'Deliver report',
  state: 'promised',
  timeZone: 'UTC',
  createdAt: '2026-12-22T09:00:00Z',
  updatedAt: '2026-12-22T09:00:00Z',
};

const waitingDecision: DecisionInboxItem = {
  decision: {
    decisionId: 'dec_1',
    organizationId: 'org_1',
    workItemId: 'wi_1',
    prompt: 'Approve the exception?',
    status: 'open',
    createdAt: '2026-12-22T09:00:00Z',
    updatedAt: '2026-12-22T09:00:00Z',
  },
  workItemTitle: 'Follow up',
  workItemStatus: 'waiting_for_decision',
};

const operation: Operation = {
  operationId: 'op_1',
  organizationId: 'org_1',
  operationTypeKey: 'engagement',
  operationTypeVersion: 1,
  title: 'Client intake',
  state: 'active',
  priority: 'normal',
  fields: { service_line: 'advisory', engagement_summary: 'Kickoff' },
  createdAt: '2026-12-22T09:00:00Z',
  updatedAt: '2026-12-22T09:00:00Z',
};

function renderInRouter(ui: ReactElement) {
  return render(<MemoryRouter>{ui}</MemoryRouter>);
}

describe('Operations today sections', () => {
  it('renders attention counts and filtered entry links', () => {
    const home: OperationsHome = {
      asOf: '2026-12-23T10:00:00Z',
      timeZone: 'UTC',
      counts: {
        dueToday: 1,
        overdueWorkItems: 7,
        openWorkItems: 12,
        atRiskCommitments: 2,
        breachedCommitments: 3,
        waitingDecisions: 4,
        failedRuleRuns: 5,
        failedIntegrationActions: 6,
        reservationConflicts: 8,
        unclaimedQueueWork: 9,
        failedLinkedRuns: 10,
      },
    };
    renderInRouter(<AttentionNowSection home={home} />);
    expect(screen.getByRole('heading', { name: 'Attention now' })).toBeInTheDocument();
    expect(screen.getByRole('rowheader', { name: 'Overdue work' }).closest('tr')).toHaveTextContent('7');
    expect(screen.getByRole('link', { name: 'View overdue work' })).toHaveAttribute(
      'href',
      '/operations/work-items?view=overdue',
    );
  });

  it('renders due-today items, commitments and decisions', () => {
    const today: TodayView = {
      asOf: '2026-12-23T10:00:00Z',
      timeZone: 'UTC',
      dayStart: '2026-12-23T00:00:00Z',
      dayEnd: '2026-12-24T00:00:00Z',
      dueToday: [workItem],
      dueCommitments: [commitment],
      waitingDecisions: [waitingDecision],
    };
    renderInRouter(<DueTodaySection today={today} />);
    expect(screen.getByRole('link', { name: 'Follow up' })).toHaveAttribute(
      'href',
      '/operations/work-items/wi_1',
    );
    expect(screen.getByText('Due commitments')).toBeInTheDocument();
    expect(screen.getByText(/Deliver report/)).toBeInTheDocument();
    expect(screen.getByText('Waiting decisions')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Approve the exception?' })).toBeInTheDocument();
  });

  it('renders overdue work, commitments and decisions', () => {
    const overdue: OverdueView = {
      asOf: '2026-12-23T10:00:00Z',
      timeZone: 'UTC',
      workItems: [workItem],
      commitments: [commitment],
      decisions: [waitingDecision],
    };
    renderInRouter(<OverdueSection overdue={overdue} />);
    expect(screen.getByRole('heading', { name: 'Overdue' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Follow up' })).toBeInTheDocument();
    expect(screen.getByText(/Deliver report/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Approve the exception?' })).toBeInTheDocument();
  });

  it('renders at-risk commitments and bottleneck queues', () => {
    const atRisk: AtRiskView = {
      asOf: '2026-12-23T10:00:00Z',
      timeZone: 'UTC',
      items: [
        {
          commitment,
          operationTypeKey: 'engagement',
          riskStatus: 'at_risk',
          reasonCode: 'due_soon',
        },
      ],
    };
    const bottlenecks: BottleneckView = {
      asOf: '2026-12-23T10:00:00Z',
      timeZone: 'UTC',
      upcomingWindowEnd: '2026-12-24T00:00:00Z',
      oldestOpenAgeSeconds: 120,
      openWorkItems: 3,
      overdueWorkItems: 1,
      upcomingDueWorkItems: 2,
      overdueCommitments: 0,
      openDecisions: 1,
      queues: [
        {
          queueId: 'queue_1',
          name: 'Triage',
          openItems: 3,
          overdueItems: 1,
          waitingDecisions: 0,
          oldestOpenAgeSeconds: 120,
        },
      ],
    };
    const { rerender } = renderInRouter(<AtRiskSection atRisk={atRisk} />);
    expect(screen.getByRole('listitem')).toHaveTextContent('at_risk (due_soon)');
    expect(screen.getByRole('link', { name: 'operation' })).toHaveAttribute('href', '/operations/op_1');
    rerender(
      <MemoryRouter>
        <BottlenecksSection bottlenecks={bottlenecks} />
      </MemoryRouter>,
    );
    expect(screen.getByText(/Open work 3/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Triage' })).toHaveAttribute(
      'href',
      '/operations/queues/queue_1',
    );
  });

  it('renders client and operation forms according to write permission', () => {
    const submitParty = vi.fn();
    const submitOperation = vi.fn();
    render(
      <MemoryRouter>
        <ClientsSection
          parties={[]}
          canWrite
          partyName=""
          partyKind="organization"
          partyError={null}
          partyBusy={false}
          onPartyNameChange={() => {}}
          onPartyKindChange={() => {}}
          onSubmit={submitParty}
        />
        <OperationsSection
          operations={[]}
          parties={[party]}
          canWrite
          operationTypeKey="engagement"
          title=""
          fieldsText="{}"
          selectedPartyId=""
          formError={null}
          submitting={false}
          onOperationTypeKeyChange={() => {}}
          onTitleChange={() => {}}
          onFieldsTextChange={() => {}}
          onSelectedPartyIdChange={() => {}}
          onSubmit={submitOperation}
        />
      </MemoryRouter>,
    );
    expect(screen.getByText('No clients yet.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Create client' })).toBeInTheDocument();
    expect(screen.getByText('No operations yet. Create one below.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Create operation' })).toBeInTheDocument();
    fireEvent.submit(screen.getByRole('button', { name: 'Create client' }).closest('form')!);
    expect(submitParty).toHaveBeenCalledOnce();
  });

  it('hides write controls when the session cannot write', () => {
    render(
      <MemoryRouter>
        <ClientsSection
          parties={[party]}
          canWrite={false}
          partyName=""
          partyKind="organization"
          partyError={null}
          partyBusy={false}
          onPartyNameChange={() => {}}
          onPartyKindChange={() => {}}
          onSubmit={() => {}}
        />
        <OperationsSection
          operations={[operation]}
          parties={[party]}
          canWrite={false}
          operationTypeKey="engagement"
          title=""
          fieldsText="{}"
          selectedPartyId=""
          formError={null}
          submitting={false}
          onOperationTypeKeyChange={() => {}}
          onTitleChange={() => {}}
          onFieldsTextChange={() => {}}
          onSelectedPartyIdChange={() => {}}
          onSubmit={() => {}}
        />
      </MemoryRouter>,
    );
    expect(screen.getByText('Acme (organization)')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Create client' })).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Client intake' })).toHaveAttribute(
      'href',
      '/operations/op_1',
    );
    expect(
      screen.getByText('Creating operations needs the operations.write permission.'),
    ).toBeInTheDocument();
  });
});
