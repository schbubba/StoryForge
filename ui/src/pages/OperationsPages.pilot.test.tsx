import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { DecisionsPage } from './DecisionsPage';
import { DefinitionsPage } from './DefinitionsPage';
import { OperationDetailPage } from './OperationDetailPage';
import {
  buildPilotDecision,
  buildPilotOperation,
  buildPilotRecord,
  buildPilotTimelineEntry,
  buildPilotWorkItem,
  createPilotFetchMock,
  createPilotState,
  importedPilotDefinitions,
} from '../test/operationsPagesTestFixtures';
import { OperationsTodayPage } from './OperationsTodayPage';
import { QueueDetailPage } from './QueueDetailPage';
import { QueuesPage } from './QueuesPage';
import { WorkItemDetailPage } from './WorkItemDetailPage';
import { WorkItemsPage } from './WorkItemsPage';

afterEach(() => vi.unstubAllGlobals());

function renderPilotApp(initialPath = '/operations') {
  return render(
    <MemoryRouter initialEntries={[initialPath]}>
      <Routes>
        <Route path="/operations" element={<OperationsTodayPage />} />
        <Route path="/operations/definitions" element={<DefinitionsPage />} />
        <Route
          path="/operations/:operationId"
          element={<OperationDetailPage />}
        />
        <Route path="/operations/work-items" element={<WorkItemsPage />} />
        <Route
          path="/operations/work-items/:workItemId"
          element={<WorkItemDetailPage />}
        />
        <Route path="/operations/decisions" element={<DecisionsPage />} />
        <Route path="/operations/queues" element={<QueuesPage />} />
        <Route
          path="/operations/queues/:queueId"
          element={<QueueDetailPage />}
        />
      </Routes>
    </MemoryRouter>,
  );
}

describe('Operations pilot flow', () => {
  it('imports an explicit sample from definitions with an idempotency key', async () => {
    const state = createPilotState();
    const fetchMock = createPilotFetchMock(state);
    vi.stubGlobal('fetch', fetchMock);
    const user = userEvent.setup();
    renderPilotApp('/operations/definitions');

    expect(
      await screen.findByText('Professional services client intake'),
    ).toBeInTheDocument();
    await user.click(
      screen.getByRole('button', {
        name: 'Import sample professional-services v1',
      }),
    );
    expect(
      await screen.findByText(/Imported professional-services v1/),
    ).toBeInTheDocument();
    expect(
      await screen.findAllByText('engagement_intake'),
    ).not.toHaveLength(0);
    const importCall = fetchMock.mock.calls.find(([input]) =>
      String(input).includes('/definition-samples/import'),
    );
    expect(importCall?.[1]?.headers).toMatchObject({
      'Idempotency-Key': expect.stringContaining('definition-sample'),
    });
  });

  it('creates a client and engagement operation from Today', async () => {
    const state = createPilotState(importedPilotDefinitions());
    vi.stubGlobal('fetch', createPilotFetchMock(state));
    const user = userEvent.setup();
    renderPilotApp('/operations/definitions');

    await user.click(await screen.findByRole('link', { name: 'Today' }));
    expect(
      await screen.findByText('No operations yet. Create one below.'),
    ).toBeInTheDocument();
    expect(screen.getByText('No clients yet.')).toBeInTheDocument();
    await user.type(screen.getByLabelText('Client name'), 'Acme Corp');
    await user.click(screen.getByRole('button', { name: 'Create client' }));
    await waitFor(() => expect(state.parties).toHaveLength(1));
    await user.selectOptions(
      screen.getByLabelText('Client (party, optional)'),
      state.parties[0].partyId,
    );
    await user.type(screen.getByLabelText('Title'), 'Acme engagement');
    await user.click(screen.getByRole('button', { name: 'Create operation' }));

    expect(
      await screen.findByRole('heading', { name: 'Acme engagement' }),
    ).toBeInTheDocument();
    expect(state.operations[0].partyId).toBe(state.parties[0].partyId);
    const operationId = state.operations[0].operationId;
    expect(await screen.findByText('operation.created')).toBeInTheDocument();
    expect(
      screen.getByRole('link', { name: `operation ${operationId}` }),
    ).toHaveAttribute('href', `/operations/${operationId}`);
  });

  it('focuses a deep-linked decision in the decision inbox', async () => {
    const state = createPilotState({
      workItems: [buildPilotWorkItem()],
      decisions: [buildPilotDecision()],
    });
    vi.stubGlobal('fetch', createPilotFetchMock(state));
    renderPilotApp('/operations/decisions?decision=dec_1');

    expect(await screen.findByText('Approve intake?')).toBeInTheDocument();
    const row = document.getElementById('decision-dec_1');
    expect(row).toHaveAttribute('aria-current', 'true');
    await waitFor(() =>
      expect(document.activeElement?.id).toBe('decision-dec_1'),
    );
  });

  it('adds a typed engagement intake record with definition fields', async () => {
    const state = createPilotState({
      ...importedPilotDefinitions(),
      operations: [buildPilotOperation()],
    });
    vi.stubGlobal('fetch', createPilotFetchMock(state));
    const user = userEvent.setup();
    renderPilotApp('/operations/op_1');

    await user.type(await screen.findByLabelText('client_name'), 'Acme');
    await user.selectOptions(screen.getByLabelText('urgency'), 'normal');
    await user.click(screen.getByRole('button', { name: 'Add record' }));

    expect(await screen.findByText(/client_name: Acme/)).toBeInTheDocument();
    expect(state.records).toHaveLength(1);
    expect(state.records[0].recordTypeKey).toBe('engagement_intake');
    expect(state.records[0].data).toEqual({
      client_name: 'Acme',
      urgency: 'normal',
    });
  });

  it('creates a queue and work item, assigns it, and requests a decision', async () => {
    const state = createPilotState({
      ...importedPilotDefinitions(),
      operations: [buildPilotOperation()],
    });
    vi.stubGlobal('fetch', createPilotFetchMock(state));
    const user = userEvent.setup();
    renderPilotApp('/operations/queues');
    const operationId = state.operations[0].operationId;

    expect(
      await screen.findByRole('heading', { name: 'Queues' }),
    ).toBeInTheDocument();
    expect(await screen.findByText('No queues yet.')).toBeInTheDocument();
    await user.type(screen.getByLabelText('Name'), 'Intake queue');
    await user.click(screen.getByRole('button', { name: 'Create queue' }));
    expect(
      await screen.findByRole('heading', { name: 'Intake queue' }),
    ).toBeInTheDocument();
    expect(state.queues[0].name).toBe('Intake queue');

    await user.click(screen.getByRole('link', { name: 'Work items' }));
    expect(
      await screen.findByText('No work items match this view.'),
    ).toBeInTheDocument();
    await user.type(screen.getByLabelText('Title'), 'Prepare intake pack');
    await user.type(
      screen.getByLabelText('Operation ID (optional)'),
      operationId,
    );
    await user.selectOptions(
      screen.getByLabelText('Queue (optional)'),
      state.queues[0].queueId,
    );
    await user.type(
      screen.getByLabelText('Due at (ISO 8601, optional)'),
      '2026-12-22T08:00:00Z',
    );
    await user.click(screen.getByRole('button', { name: 'Create work item' }));
    expect(
      await screen.findByRole('heading', { name: 'Prepare intake pack' }),
    ).toBeInTheDocument();
    expect(state.workItems[0].operationId).toBe(operationId);
    expect(state.workItems[0].queueId).toBe(state.queues[0].queueId);
    expect(state.workItems[0].dueAt).toBe('2026-12-22T08:00:00.000Z');

    await user.selectOptions(
      screen.getByLabelText('Target status'),
      'in_progress',
    );
    await user.click(screen.getByRole('button', { name: 'Assign' }));
    await waitFor(() =>
      expect(state.workItems[0].assigneeType).toBe('person'),
    );
    expect(state.workItems[0].assigneeId).toBe('user_owner');
    expect(await screen.findByText('person: user_owner')).toBeInTheDocument();

    await user.type(screen.getByLabelText('Prompt'), 'Approve intake?');
    await user.click(
      screen.getByRole('button', { name: 'Request decision' }),
    );
    expect(await screen.findByText('Approve intake?')).toBeInTheDocument();
    expect(state.workItems[0].status).toBe('waiting_for_decision');
  });

  it('records a decision from the decision inbox and shows its outcome', async () => {
    const state = createPilotState({
      ...importedPilotDefinitions(),
      operations: [buildPilotOperation()],
      workItems: [buildPilotWorkItem({ status: 'waiting_for_decision' })],
      decisions: [buildPilotDecision()],
    });
    vi.stubGlobal('fetch', createPilotFetchMock(state));
    const user = userEvent.setup();
    renderPilotApp('/operations/decisions');

    expect(
      await screen.findByRole('heading', { name: 'Decision inbox' }),
    ).toBeInTheDocument();
    expect(await screen.findByText('Prepare intake pack')).toBeInTheDocument();
    await user.click(
      screen.getByRole('button', { name: 'Record decision' }),
    );
    await waitFor(() => expect(state.decisions[0].status).toBe('recorded'));
    expect(state.decisions[0].outcome).toBe('approved');
    await user.selectOptions(screen.getByLabelText('Status'), 'recorded');
    await waitFor(() =>
      expect(
        screen.queryByText(/No decisions match this filter\./),
      ).not.toBeInTheDocument(),
    );
    expect(
      await screen.findByText(
        (_content, element) =>
          element?.tagName === 'P' &&
          (element.textContent?.includes('approved') ?? false),
      ),
    ).toBeInTheDocument();
  });

  it('shows overdue work and operation timeline events after a decision', async () => {
    const timelineLinks = [
      { type: 'operation' as const, id: 'op_1' },
      { type: 'work_item' as const, id: 'wi_1' },
    ];
    const state = createPilotState({
      ...importedPilotDefinitions(),
      operations: [buildPilotOperation()],
      records: [buildPilotRecord()],
      workItems: [
        buildPilotWorkItem({
          status: 'in_progress',
          assigneeType: 'person',
          assigneeId: 'user_owner',
          dueAt: '2026-12-22T08:00:00.000Z',
        }),
      ],
      decisions: [
        buildPilotDecision({
          status: 'recorded',
          outcome: 'approved',
          deciderUserId: 'user_owner',
          decidedAt: '2026-12-22T09:14:00Z',
          updatedAt: '2026-12-22T09:14:00Z',
        }),
      ],
      timeline: [
        buildPilotTimelineEntry(1, 'op_1', 'operation.created'),
        buildPilotTimelineEntry(2, 'op_1', 'record.created', [
          { type: 'operation', id: 'op_1' },
          { type: 'record', id: 'rec_1' },
        ]),
        buildPilotTimelineEntry(3, 'op_1', 'work_item.created', timelineLinks),
        buildPilotTimelineEntry(4, 'op_1', 'work_item.assigned', timelineLinks),
        buildPilotTimelineEntry(5, 'op_1', 'decision.requested', timelineLinks),
        buildPilotTimelineEntry(6, 'op_1', 'decision.recorded', timelineLinks),
      ],
    });
    vi.stubGlobal('fetch', createPilotFetchMock(state));
    const user = userEvent.setup();
    renderPilotApp('/operations');

    expect(
      await screen.findByRole('heading', { name: 'Operations today' }),
    ).toBeInTheDocument();
    expect(await screen.findByText('Overdue')).toBeInTheDocument();
    expect(
      (await screen.findAllByText('Prepare intake pack')).length,
    ).toBeGreaterThan(0);
    await user.click(screen.getByRole('link', { name: 'Acme engagement' }));
    expect(
      await screen.findByRole('heading', { name: 'Acme engagement' }),
    ).toBeInTheDocument();
    expect(await screen.findByText('record.created')).toBeInTheDocument();
    expect(
      await screen.findByText('decision.requested'),
    ).toBeInTheDocument();
    expect(await screen.findByText('decision.recorded')).toBeInTheDocument();
  });

  it('completes a short pilot smoke path from sample import to decision', async () => {
    const state = createPilotState();
    vi.stubGlobal('fetch', createPilotFetchMock(state));
    const user = userEvent.setup();
    renderPilotApp('/operations/definitions');

    await user.click(
      await screen.findByRole('button', {
        name: 'Import sample professional-services v1',
      }),
    );
    await user.click(await screen.findByRole('link', { name: 'Today' }));
    await user.type(await screen.findByLabelText('Client name'), 'Acme Corp');
    await user.click(screen.getByRole('button', { name: 'Create client' }));
    await waitFor(() => expect(state.parties).toHaveLength(1));
    await user.selectOptions(
      screen.getByLabelText('Client (party, optional)'),
      state.parties[0].partyId,
    );
    await user.type(screen.getByLabelText('Title'), 'Acme engagement');
    await user.click(screen.getByRole('button', { name: 'Create operation' }));
    await screen.findByRole('heading', { name: 'Acme engagement' });
    await user.type(await screen.findByLabelText('client_name'), 'Acme');
    await user.selectOptions(screen.getByLabelText('urgency'), 'normal');
    await user.click(screen.getByRole('button', { name: 'Add record' }));
    await screen.findByText(/client_name: Acme/);
    await user.click(screen.getByRole('link', { name: 'Queues' }));
    await user.type(await screen.findByLabelText('Name'), 'Intake queue');
    await user.click(screen.getByRole('button', { name: 'Create queue' }));
    await screen.findByRole('heading', { name: 'Intake queue' });
    await user.click(screen.getByRole('link', { name: 'Work items' }));
    await user.type(
      await screen.findByLabelText('Title'),
      'Prepare intake pack',
    );
    await user.type(
      screen.getByLabelText('Operation ID (optional)'),
      state.operations[0].operationId,
    );
    await user.selectOptions(
      screen.getByLabelText('Queue (optional)'),
      state.queues[0].queueId,
    );
    await user.type(
      screen.getByLabelText('Due at (ISO 8601, optional)'),
      '2026-12-22T08:00:00Z',
    );
    await user.click(screen.getByRole('button', { name: 'Create work item' }));
    await screen.findByRole('heading', { name: 'Prepare intake pack' });
    await user.selectOptions(
      screen.getByLabelText('Target status'),
      'in_progress',
    );
    await user.click(screen.getByRole('button', { name: 'Assign' }));
    await waitFor(() =>
      expect(state.workItems[0].assigneeType).toBe('person'),
    );
    await user.type(screen.getByLabelText('Prompt'), 'Approve intake?');
    await user.click(
      screen.getByRole('button', { name: 'Request decision' }),
    );
    await screen.findByText('Approve intake?');
    await user.click(screen.getByRole('link', { name: 'Decisions' }));
    await user.click(
      await screen.findByRole('button', { name: 'Record decision' }),
    );
    await waitFor(() => expect(state.decisions[0].status).toBe('recorded'));
    expect(
      await screen.findByRole('heading', { name: 'Decision inbox' }),
    ).toBeInTheDocument();
  });
});
