import { useState } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import type { ArtifactDecision } from '../api/client';
import { reply } from '../test/reply';
import { SessionPermissionsProvider } from '../lib/sessionPermissions';
import { ArtifactReviewPanel } from './ArtifactReviewPanel';

const ratingsUrl =
  '/api/artifacts/outline/versions/1/ratings?projectId=project_1';
const decisionUrl =
  '/api/artifacts/outline/versions/1/decision?projectId=project_1';
const revisionsUrl = '/api/projects/project_1/revisions';
const requestRevisionUrl =
  '/api/artifacts/outline/versions/1/revisions?projectId=project_1';

const revision = {
  revisionId: 'qrev_1',
  projectId: 'project_1',
  artifactId: 'outline',
  sourceVersion: 1,
  resultVersion: 2,
  instruction: 'Tighten the outline.',
  actor: 'sam',
  status: 'requested',
  createdAt: '2026-12-14T00:00:00Z',
  decidedAt: null,
  decidedBy: null,
  activeVersion: 1,
};

function stubFetch(extra: Record<string, unknown> = {}) {
  const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    const method = (init?.method ?? 'GET').toUpperCase();
    const key = `${method} ${url}`;
    if (key in extra) {
      const value = extra[key];
      const resolved =
        typeof value === 'function' ? (value as () => unknown)() : value;
      return Promise.resolve(
        resolved instanceof Response ? resolved : reply(resolved),
      );
    }
    if (url === ratingsUrl && method === 'GET') {
      return Promise.resolve(reply({ ratings: [], count: 0, average: null }));
    }
    if (url === revisionsUrl && method === 'GET') {
      return Promise.resolve(reply({ revisions: [], count: 0 }));
    }
    return Promise.resolve(reply({ error: 'not found' }, 404));
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

function renderPanel(
  props: {
    decision?: ArtifactDecision | null;
    actor?: string | null;
    scopes?: string[] | null;
  } = {},
) {
  const onDecisionRecorded = vi.fn();
  const onOpenVersion = vi.fn();
  const onRevisionChanged = vi.fn();
  const onArtifactsChanged = vi.fn();
  render(
    <MemoryRouter>
      <SessionPermissionsProvider
        identity={{
          actor: props.actor === undefined ? 'owner' : (props.actor ?? undefined),
          scopes:
            props.scopes === undefined
              ? ['read', 'run', 'approve', 'admin']
              : (props.scopes ?? []),
        }}
      >
        <ArtifactReviewPanel
          projectId="project_1"
          artifactId="outline"
          version={1}
          decision={props.decision ?? null}
          onDecisionRecorded={onDecisionRecorded}
          onOpenVersion={onOpenVersion}
          onRevisionChanged={onRevisionChanged}
          onArtifactsChanged={onArtifactsChanged}
        />
      </SessionPermissionsProvider>
    </MemoryRouter>,
  );
  return {
    onDecisionRecorded,
    onOpenVersion,
    onRevisionChanged,
    onArtifactsChanged,
  };
}

afterEach(() => vi.unstubAllGlobals());

describe('ArtifactReviewPanel', () => {
  it('shows the current decision, actor and note without another decision form', async () => {
    stubFetch();
    renderPanel({
      decision: {
        artifactId: 'outline',
        version: 1,
        decision: 'approved',
        comment: 'Ready for the episode.',
        actor: 'sam',
        decidedAt: '2026-12-14T00:00:00Z',
      },
    });

    expect(screen.getByText(/Approved/)).toBeInTheDocument();
    expect(screen.getByText('sam')).toBeInTheDocument();
    expect(screen.getByText('Note: Ready for the episode.')).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Record decision' }),
    ).not.toBeInTheDocument();
    expect(
      screen.getByText(/Artifact review actions are separate from run approvals/),
    ).toBeInTheDocument();
    expect(await screen.findByText('No ratings yet.')).toBeInTheDocument();
    expect(
      await screen.findByText('No revision requests for this artifact yet.'),
    ).toBeInTheDocument();
  });

  it('requires confirmation and records an artifact approval with its note', async () => {
    const recorded: ArtifactDecision = {
      artifactId: 'outline',
      version: 1,
      decision: 'approved',
      comment: 'Looks good.',
      actor: 'owner',
      decidedAt: '2026-12-14T00:00:00Z',
    };
    const fetchMock = stubFetch({
      [`POST ${decisionUrl}`]: recorded,
    });
    const { onDecisionRecorded } = renderPanel();

    fireEvent.click(screen.getByLabelText('Approve'));
    fireEvent.change(screen.getByLabelText('Decision note (optional)'), {
      target: { value: 'Looks good.' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Record decision' }));

    const dialog = screen.getByRole('dialog');
    expect(dialog).toHaveTextContent('Approve artifact version?');
    expect(dialog).toHaveTextContent('Looks good.');
    expect(dialog).toHaveTextContent('It does not release a run.');

    fireEvent.click(screen.getByRole('button', { name: 'Approve artifact' }));

    expect(await screen.findByText('Artifact version approved.')).toBeInTheDocument();
    expect(onDecisionRecorded).toHaveBeenCalledWith(recorded);
    const call = fetchMock.mock.calls.find(
      ([url, init]) =>
        String(url) === decisionUrl && init?.method === 'POST',
    );
    expect(JSON.parse(String(call?.[1]?.body))).toEqual({
      decision: 'approved',
      comment: 'Looks good.',
      actor: 'owner',
    });
  });

  it('records an artifact rejection after confirmation', async () => {
    const recorded: ArtifactDecision = {
      artifactId: 'outline',
      version: 1,
      decision: 'rejected',
      comment: null,
      actor: 'owner',
      decidedAt: '2026-12-14T00:00:00Z',
    };
    const fetchMock = stubFetch({
      [`POST ${decisionUrl}`]: recorded,
    });
    const { onDecisionRecorded } = renderPanel();

    fireEvent.click(screen.getByLabelText('Reject'));
    fireEvent.click(screen.getByRole('button', { name: 'Record decision' }));
    expect(screen.getByRole('dialog')).toHaveTextContent(
      'Reject artifact version?',
    );
    fireEvent.click(screen.getByRole('button', { name: 'Reject artifact' }));

    expect(
      await screen.findByText('Artifact version rejected.'),
    ).toBeInTheDocument();
    expect(onDecisionRecorded).toHaveBeenCalledWith(recorded);
    const call = fetchMock.mock.calls.find(
      ([url, init]) =>
        String(url) === decisionUrl && init?.method === 'POST',
    );
    expect(JSON.parse(String(call?.[1]?.body))).toEqual({
      decision: 'rejected',
      actor: 'owner',
    });
  });

  it('keeps the note and choice when a decision conflicts', async () => {
    stubFetch({
      [`POST ${decisionUrl}`]: new Response(
        JSON.stringify({
          error: "Artifact 'outline@1' already has a 'approved' decision.",
        }),
        {
          status: 409,
          headers: {
            'Content-Type': 'application/json',
            'X-Request-Id': 'req_conflict',
          },
        },
      ),
    });
    renderPanel();

    fireEvent.click(screen.getByLabelText('Approve'));
    const note = screen.getByLabelText(
      'Decision note (optional)',
    ) as HTMLTextAreaElement;
    fireEvent.change(note, { target: { value: 'Keep this note.' } });
    fireEvent.click(screen.getByRole('button', { name: 'Record decision' }));
    fireEvent.click(screen.getByRole('button', { name: 'Approve artifact' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Decision conflict');
    expect(alert).toHaveTextContent("already has a 'approved' decision");
    expect(alert).toHaveTextContent('req_conflict');
    expect(note.value).toBe('Keep this note.');
    expect(screen.getByLabelText('Approve')).toBeChecked();
  });

  it('shows the winning decision and kept draft after a conflict refresh', async () => {
    const winning: ArtifactDecision = {
      artifactId: 'outline',
      version: 1,
      decision: 'approved',
      comment: 'Already approved elsewhere.',
      actor: 'sam',
      decidedAt: '2026-12-14T00:00:00Z',
    };
    stubFetch({
      [`POST ${decisionUrl}`]: new Response(
        JSON.stringify({
          error: "Artifact 'outline@1' already has a 'approved' decision.",
        }),
        {
          status: 409,
          headers: {
            'Content-Type': 'application/json',
            'X-Request-Id': 'req_conflict',
          },
        },
      ),
    });
    const onDecisionRecorded = vi.fn();
    const onOpenVersion = vi.fn();
    const onRevisionChanged = vi.fn();
    function ConflictHarness() {
      const [decision, setDecision] = useState<ArtifactDecision | null>(null);
      return (
        <ArtifactReviewPanel
          projectId="project_1"
          artifactId="outline"
          version={1}
          decision={decision}
          onDecisionRecorded={onDecisionRecorded}
          onDecisionConflict={() => setDecision(winning)}
          onOpenVersion={onOpenVersion}
          onRevisionChanged={onRevisionChanged}
        />
      );
    }
    render(
      <MemoryRouter>
        <SessionPermissionsProvider
          identity={{ actor: 'owner', scopes: ['read', 'run', 'approve', 'admin'] }}
        >
          <ConflictHarness />
        </SessionPermissionsProvider>
      </MemoryRouter>,
    );

    fireEvent.click(screen.getByLabelText('Approve'));
    fireEvent.change(screen.getByLabelText('Decision note (optional)'), {
      target: { value: 'My draft note.' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Record decision' }));
    fireEvent.click(screen.getByRole('button', { name: 'Approve artifact' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Decision conflict');
    expect(await screen.findByText('sam')).toBeInTheDocument();
    expect(screen.getByText('Approve')).toBeInTheDocument();
    expect(screen.getByText('My draft note.')).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Record decision' }),
    ).not.toBeInTheDocument();
  });

  it('adds a human rating and updates the summary', async () => {
    const created = {
      ratingId: 7,
      score: 4,
      note: 'Strong pacing.',
      actor: 'owner',
      createdAt: '2026-12-14T00:00:00Z',
    };
    const fetchMock = stubFetch({
      [`POST ${ratingsUrl}`]: created,
    });
    renderPanel();
    expect(await screen.findByText('No ratings yet.')).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText('Score'), { target: { value: '4' } });
    fireEvent.change(screen.getByLabelText('Rating note (optional)'), {
      target: { value: 'Strong pacing.' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Add rating' }));

    expect(await screen.findByText('Rating added.')).toBeInTheDocument();
    expect(screen.getByText('4/5')).toBeInTheDocument();
    expect(screen.getByText(/by owner/)).toBeInTheDocument();
    expect(screen.getByText(/average from 1 rating/)).toBeInTheDocument();
    const call = fetchMock.mock.calls.find(
      ([url, init]) => String(url) === ratingsUrl && init?.method === 'POST',
    );
    expect(JSON.parse(String(call?.[1]?.body))).toEqual({
      score: 4,
      note: 'Strong pacing.',
      actor: 'owner',
    });
    expect(
      (screen.getByLabelText('Score') as HTMLSelectElement).value,
    ).toBe('');
  });

  it('clears a failed ratings load and reloads the authoritative list after rating', async () => {
    const created = {
      ratingId: 9,
      score: 5,
      note: null,
      actor: 'owner',
      createdAt: '2026-12-14T00:00:00Z',
    };
    let ratingReads = 0;
    stubFetch({
      [`GET ${ratingsUrl}`]: () => {
        ratingReads += 1;
        if (ratingReads === 1) {
          return new Response(
            JSON.stringify({ error: 'Ratings unavailable.' }),
            {
              status: 500,
              headers: {
                'Content-Type': 'application/json',
                'X-Request-Id': 'req_ratings',
              },
            },
          );
        }
        return { ratings: [created], count: 1, average: 5 };
      },
      [`POST ${ratingsUrl}`]: created,
    });
    renderPanel();

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Ratings unavailable.');
    expect(alert).toHaveTextContent('req_ratings');
    fireEvent.change(screen.getByLabelText('Score'), { target: { value: '5' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add rating' }));

    expect(await screen.findByText('Rating added.')).toBeInTheDocument();
    expect(await screen.findByText('5/5')).toBeInTheDocument();
    expect(screen.queryByText('Ratings unavailable.')).not.toBeInTheDocument();
    expect(ratingReads).toBe(2);
  });

  it('clears a failed revisions load and reloads after requesting a revision', async () => {
    const created = {
      ...revision,
      revisionId: 'qrev_reloaded',
      status: 'requested',
      actor: 'owner',
      instruction: 'Rewrite the ending.',
    };
    let revisionReads = 0;
    stubFetch({
      [`GET ${revisionsUrl}`]: () => {
        revisionReads += 1;
        if (revisionReads === 1) {
          return new Response(
            JSON.stringify({ error: 'Revisions unavailable.' }),
            {
              status: 500,
              headers: {
                'Content-Type': 'application/json',
                'X-Request-Id': 'req_revisions',
              },
            },
          );
        }
        return { revisions: [created], count: 1 };
      },
      [`POST ${requestRevisionUrl}`]: created,
    });
    const { onArtifactsChanged } = renderPanel();

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Revisions unavailable.');
    expect(alert).toHaveTextContent('req_revisions');
    fireEvent.change(screen.getByLabelText('Revision instruction'), {
      target: { value: 'Rewrite the ending.' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Request revision' }));

    expect(
      await screen.findByText(
        'Revision requested. Version 2 is ready for review.',
      ),
    ).toBeInTheDocument();
    expect(await screen.findByText('qrev_reloaded')).toBeInTheDocument();
    expect(
      screen.queryByText('Revisions unavailable.'),
    ).not.toBeInTheDocument();
    expect(revisionReads).toBe(2);
    expect(onArtifactsChanged).toHaveBeenCalled();
  });

  it('requests a revision and shows it as pending', async () => {
    const created = {
      ...revision,
      revisionId: 'qrev_new',
      resultVersion: 2,
      status: 'requested',
      actor: 'owner',
      instruction: 'Tighten the opening.',
    };
    const fetchMock = stubFetch({
      [`POST ${requestRevisionUrl}`]: created,
    });
    const { onArtifactsChanged } = renderPanel();
    expect(
      await screen.findByText('No revision requests for this artifact yet.'),
    ).toBeInTheDocument();

    const instruction = screen.getByLabelText(
      'Revision instruction',
    ) as HTMLTextAreaElement;
    fireEvent.change(instruction, {
      target: { value: 'Tighten the opening.' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Request revision' }));

    expect(
      await screen.findByText(
        'Revision requested. Version 2 is ready for review.',
      ),
    ).toBeInTheDocument();
    expect(screen.getByText('qrev_new')).toBeInTheDocument();
    expect(screen.getByText('Pending')).toBeInTheDocument();
    expect(instruction.value).toBe('');
    expect(onArtifactsChanged).toHaveBeenCalled();
    const call = fetchMock.mock.calls.find(
      ([url, init]) =>
        String(url) === requestRevisionUrl && init?.method === 'POST',
    );
    expect(JSON.parse(String(call?.[1]?.body))).toEqual({
      instruction: 'Tighten the opening.',
      actor: 'owner',
    });
  });

  it('keeps the instruction when missing content stops a revision request', async () => {
    stubFetch({
      [`POST ${requestRevisionUrl}`]: new Response(
        JSON.stringify({
          error: "Artifact 'outline@1' has no stored content.",
        }),
        {
          status: 404,
          headers: {
            'Content-Type': 'application/json',
            'X-Request-Id': 'req_missing',
          },
        },
      ),
    });
    const { onArtifactsChanged } = renderPanel();

    const instruction = screen.getByLabelText(
      'Revision instruction',
    ) as HTMLTextAreaElement;
    fireEvent.change(instruction, { target: { value: 'Rewrite this.' } });
    fireEvent.click(screen.getByRole('button', { name: 'Request revision' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Artifact content missing');
    expect(alert).toHaveTextContent("has no stored content");
    expect(alert).toHaveTextContent('req_missing');
    expect(instruction.value).toBe('Rewrite this.');
    expect(onArtifactsChanged).not.toHaveBeenCalled();
  });

  it('accepts a revision and rolls it back through confirmations', async () => {
    const accepted = {
      ...revision,
      status: 'accepted',
      decidedAt: '2026-12-14T00:05:00Z',
      decidedBy: 'owner',
      activeVersion: 2,
    };
    const rolledBack = {
      ...accepted,
      status: 'rolled_back',
      decidedAt: '2026-12-14T00:10:00Z',
      activeVersion: 1,
    };
    const fetchMock = stubFetch({
      [`GET ${revisionsUrl}`]: { revisions: [revision], count: 1 },
      'POST /api/revisions/qrev_1/accept': accepted,
      'POST /api/revisions/qrev_1/rollback': rolledBack,
    });
    const { onRevisionChanged } = renderPanel();

    expect(await screen.findByText('qrev_1')).toBeInTheDocument();
    fireEvent.click(
      screen.getByRole('button', { name: 'Accept revision qrev_1' }),
    );
    expect(screen.getByRole('dialog')).toHaveTextContent('Accept revision?');
    fireEvent.click(screen.getByRole('button', { name: 'Accept revision' }));

    expect(await screen.findByText('Accepted')).toBeInTheDocument();
    expect(screen.getByText(/Accepted by owner/)).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: 'Open version 2' }),
    ).toBeInTheDocument();
    expect(onRevisionChanged).toHaveBeenCalledTimes(1);

    fireEvent.click(
      screen.getByRole('button', { name: 'Roll back revision qrev_1' }),
    );
    expect(screen.getByRole('dialog')).toHaveTextContent(
      'Roll back revision?',
    );
    fireEvent.click(
      screen.getByRole('button', { name: 'Roll back revision' }),
    );

    expect(await screen.findByText('Rolled back')).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Roll back revision qrev_1' }),
    ).not.toBeInTheDocument();
    expect(onRevisionChanged).toHaveBeenCalledTimes(2);
    expect(
      fetchMock.mock.calls.filter(
        ([url, init]) =>
          String(url) === '/api/revisions/qrev_1/accept' &&
          init?.method === 'POST',
      ),
    ).toHaveLength(1);
    expect(
      fetchMock.mock.calls.filter(
        ([url, init]) =>
          String(url) === '/api/revisions/qrev_1/rollback' &&
          init?.method === 'POST',
      ),
    ).toHaveLength(1);
  });

  it('rejects a requested revision and shows the rejected state', async () => {
    const rejected = {
      ...revision,
      status: 'rejected',
      decidedAt: '2026-12-14T00:05:00Z',
      decidedBy: 'owner',
      activeVersion: 1,
    };
    stubFetch({
      [`GET ${revisionsUrl}`]: { revisions: [revision], count: 1 },
      'POST /api/revisions/qrev_1/reject': rejected,
    });
    renderPanel();

    expect(await screen.findByText('qrev_1')).toBeInTheDocument();
    fireEvent.click(
      screen.getByRole('button', { name: 'Reject revision qrev_1' }),
    );
    expect(screen.getByRole('dialog')).toHaveTextContent('Reject revision?');
    fireEvent.click(screen.getByRole('button', { name: 'Reject revision' }));

    expect(await screen.findByText('Rejected')).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Accept revision qrev_1' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Reject revision qrev_1' }),
    ).not.toBeInTheDocument();
  });

  it('shows a clear conflict when a revision action is stale', async () => {
    stubFetch({
      [`GET ${revisionsUrl}`]: { revisions: [revision], count: 1 },
      'POST /api/revisions/qrev_1/accept': new Response(
        JSON.stringify({
          error: "Revision 'qrev_1' is 'accepted', so it cannot be accepted.",
        }),
        {
          status: 409,
          headers: {
            'Content-Type': 'application/json',
            'X-Request-Id': 'req_revision_conflict',
          },
        },
      ),
    });
    renderPanel();

    expect(await screen.findByText('qrev_1')).toBeInTheDocument();
    fireEvent.click(
      screen.getByRole('button', { name: 'Accept revision qrev_1' }),
    );
    fireEvent.click(screen.getByRole('button', { name: 'Accept revision' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Revision conflict');
    expect(alert).toHaveTextContent("cannot be accepted");
    expect(alert).toHaveTextContent('req_revision_conflict');
  });

  it('requires the matching scope for each review action', async () => {
    stubFetch({
      [`GET ${revisionsUrl}`]: { revisions: [revision], count: 1 },
    });
    renderPanel({ actor: 'tablet', scopes: ['read', 'run'] });

    expect(await screen.findByText('qrev_1')).toBeInTheDocument();
    expect(
      screen.getByText(/Recording an artifact decision needs the approve scope/),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        /Accepting, rejecting or rolling back a revision needs the approve scope/,
      ),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Accept revision qrev_1' }),
    ).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Add rating' })).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: 'Request revision' }),
    ).toBeInTheDocument();
    await waitFor(() =>
      expect(screen.queryByText('No revision requests for this artifact yet.')).not.toBeInTheDocument(),
    );
  });
});
