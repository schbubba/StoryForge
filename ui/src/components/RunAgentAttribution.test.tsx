import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import type { WorkflowRunDetail } from '../api/client';
import { reply } from '../test/reply';
import { RunPage } from '../pages/RunPage';

const sha = 'a'.repeat(64);

const agentRun: WorkflowRunDetail = {
  runId: 'run_1',
  workflowId: 'short-drama-episode',
  workflowVersion: '1.0.0',
  status: 'succeeded',
  error: null,
  createdAt: '2026-12-12T00:00:00Z',
  updatedAt: '2026-12-12T00:01:00Z',
  steps: [],
  approvals: [],
  pendingStepId: null,
  projectId: 'proj_1',
  executingAgentId: 'agent_1',
  executingAgentName: 'CEO',
  executingAgentInstructionRevision: 3,
  executingAgentInstructionSha256: sha,
};

const humanRun: WorkflowRunDetail = {
  ...agentRun,
  executingAgentId: null,
  executingAgentName: null,
  executingAgentInstructionRevision: null,
  executingAgentInstructionSha256: null,
};

const project = {
  projectId: 'proj_1',
  name: 'Project one',
  description: null,
  status: 'active',
  createdAt: '2026-12-12T00:00:00Z',
  updatedAt: '2026-12-12T00:00:00Z',
  organizationId: 'org_1',
};

function renderRun() {
  return render(
    <MemoryRouter initialEntries={['/runs/run_1']}>
      <Routes>
        <Route path="/runs/:runId" element={<RunPage />} />
      </Routes>
    </MemoryRouter>,
  );
}

afterEach(() => vi.unstubAllGlobals());

describe('RunPage agent attribution', () => {
  it('shows attribution and the snapshot name, and loads the historical revision', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({
            mode: 'Network',
            actor: 'viewer',
            kind: 'user',
            scopes: ['read'],
            permissions: ['project.read', 'organization.agents.read'],
          }),
        );
      }
      if (url === '/api/projects/proj_1') {
        return Promise.resolve(reply(project));
      }
      if (url === '/api/organizations/org_1/agents') {
        return Promise.resolve(
          reply([
            {
              agentId: 'agent_1',
              name: 'Renamed agent',
              instructions: 'CURRENT INSTRUCTIONS',
            },
          ]),
        );
      }
      if (
        url ===
        '/api/organizations/org_1/agents/agent_1/revisions/3'
      ) {
        return Promise.resolve(
          reply({
            agentId: 'agent_1',
            revision: 3,
            instructions: 'Historical instructions for rev 3',
            instructionsSha256: sha,
            createdByUserId: 'u_owner',
            createdAt: '2026-12-10T00:00:00Z',
          }),
        );
      }
      if (url === '/api/runs/run_1') {
        return Promise.resolve(reply(agentRun));
      }
      if (url.endsWith('/steps')) {
        return Promise.resolve(reply({ runId: 'run_1', steps: [] }));
      }
      if (url.endsWith('/artifacts')) {
        return Promise.resolve(reply([]));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    const user = userEvent.setup();

    renderRun();

    const agentSection = await screen.findByRole('region', {
      name: 'Executing agent',
    });
    expect(within(agentSection).getByText('agent_1')).toBeInTheDocument();
    expect(within(agentSection).getByText('CEO')).toBeInTheDocument();
    expect(within(agentSection).getByText('3')).toBeInTheDocument();
    expect(within(agentSection).getByText(sha)).toBeInTheDocument();

    expect(fetchMock).not.toHaveBeenCalledWith(
      '/api/organizations/org_1/agents',
      expect.anything(),
    );
    expect(screen.queryByText('Renamed agent')).not.toBeInTheDocument();
    expect(
      screen.queryByText('CURRENT INSTRUCTIONS'),
    ).not.toBeInTheDocument();

    const revisionButton = await within(agentSection).findByRole('button', {
      name: 'View instruction revision',
    });
    await user.click(revisionButton);

    expect(
      await within(agentSection).findByText(
        'Historical instructions for rev 3',
      ),
    ).toBeInTheDocument();
    expect(
      within(agentSection).getByText('Instruction revision 3'),
    ).toBeInTheDocument();
    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/organizations/org_1/agents/agent_1/revisions/3',
        expect.anything(),
      ),
    );
    expect(
      screen.queryByText('CURRENT INSTRUCTIONS'),
    ).not.toBeInTheDocument();
  });

  it('shows the unavailable revision state on 404 and keeps run detail visible', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({
            mode: 'Network',
            actor: 'viewer',
            kind: 'user',
            scopes: ['read'],
            permissions: ['project.read', 'organization.agents.read'],
          }),
        );
      }
      if (url === '/api/projects/proj_1') {
        return Promise.resolve(reply(project));
      }
      if (url === '/api/organizations/org_1/agents/agent_1/revisions/3') {
        return Promise.resolve(
          reply(
            { error: "Revision '3' was not found for agent 'agent_1'." },
            404,
          ),
        );
      }
      if (url === '/api/runs/run_1') {
        return Promise.resolve(reply(agentRun));
      }
      if (url.endsWith('/steps')) {
        return Promise.resolve(reply({ runId: 'run_1', steps: [] }));
      }
      if (url.endsWith('/artifacts')) {
        return Promise.resolve(reply([]));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    const user = userEvent.setup();

    renderRun();

    const agentSection = await screen.findByRole('region', {
      name: 'Executing agent',
    });
    const revisionButton = await within(agentSection).findByRole('button', {
      name: 'View instruction revision',
    });
    await user.click(revisionButton);

    expect(
      await within(agentSection).findByText(
        /Instruction text for revision 3 is unavailable/,
      ),
    ).toBeInTheDocument();
    expect(within(agentSection).getByText('CEO')).toBeInTheDocument();
    expect(within(agentSection).getByText(sha)).toBeInTheDocument();
    expect(
      screen.getAllByText(/short-drama-episode@1\.0\.0/).length,
    ).toBeGreaterThan(0);
    expect(
      screen.queryByText('Current instructions'),
    ).not.toBeInTheDocument();
  });

  it('hides the agent block for a human or plain service run', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/runs/run_1') {
        return Promise.resolve(reply(humanRun));
      }
      if (url.endsWith('/steps')) {
        return Promise.resolve(reply({ runId: 'run_1', steps: [] }));
      }
      if (url.endsWith('/artifacts')) {
        return Promise.resolve(reply([]));
      }
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({
            mode: 'Network',
            actor: 'viewer',
            kind: 'user',
            scopes: ['read'],
            permissions: ['project.read', 'organization.agents.read'],
          }),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderRun();

    expect(
      await screen.findAllByText(/short-drama-episode@1\.0\.0/),
    ).not.toHaveLength(0);
    expect(
      screen.queryByRole('region', { name: 'Executing agent' }),
    ).not.toBeInTheDocument();
    expect(screen.queryByText('Executing agent')).not.toBeInTheDocument();
    expect(
      fetchMock.mock.calls.some(
        ([input]) => String(input) === '/api/projects/proj_1',
      ),
    ).toBe(false);
  });

  it('keeps the revision link when the project lookup fails', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({
            mode: 'Network',
            actor: 'viewer',
            kind: 'user',
            scopes: ['read'],
            permissions: ['project.read', 'organization.agents.read'],
            activeOrganizationId: 'org_1',
          }),
        );
      }
      if (url === '/api/projects/proj_1') {
        return Promise.resolve(reply({ error: 'Project unavailable.' }, 500));
      }
      if (url === '/api/organizations/org_1/agents/agent_1/revisions/3') {
        return Promise.resolve(
          reply({
            agentId: 'agent_1',
            revision: 3,
            instructions: 'Fallback revision instructions',
            instructionsSha256: sha,
            createdByUserId: 'u_owner',
            createdAt: '2026-12-10T00:00:00Z',
          }),
        );
      }
      if (url === '/api/runs/run_1') {
        return Promise.resolve(reply(agentRun));
      }
      if (url.endsWith('/steps')) {
        return Promise.resolve(reply({ runId: 'run_1', steps: [] }));
      }
      if (url.endsWith('/artifacts')) {
        return Promise.resolve(reply([]));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    const user = userEvent.setup();

    renderRun();

    const agentSection = await screen.findByRole('region', {
      name: 'Executing agent',
    });
    const revisionButton = await within(agentSection).findByRole('button', {
      name: 'View instruction revision',
    });
    await user.click(revisionButton);

    expect(
      await within(agentSection).findByText('Fallback revision instructions'),
    ).toBeInTheDocument();
  });

  it('hides the revision link without organization.agents.read', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({
            mode: 'Network',
            actor: 'viewer',
            kind: 'user',
            scopes: ['read'],
            permissions: ['project.read'],
          }),
        );
      }
      if (url === '/api/runs/run_1') {
        return Promise.resolve(reply(agentRun));
      }
      if (url.endsWith('/steps')) {
        return Promise.resolve(reply({ runId: 'run_1', steps: [] }));
      }
      if (url.endsWith('/artifacts')) {
        return Promise.resolve(reply([]));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    renderRun();

    const agentSection = await screen.findByRole('region', {
      name: 'Executing agent',
    });
    expect(within(agentSection).getByText('CEO')).toBeInTheDocument();
    expect(
      within(agentSection).queryByRole('button', {
        name: 'View instruction revision',
      }),
    ).not.toBeInTheDocument();
    expect(
      fetchMock.mock.calls.some(
        ([input]) => String(input) === '/api/projects/proj_1',
      ),
    ).toBe(false);
  });
});
