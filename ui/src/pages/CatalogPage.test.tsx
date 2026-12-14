import { afterEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { reply } from '../test/reply';
import { CatalogPage } from './CatalogPage';

const summary = {
  id: 'short-drama-episode',
  name: 'Short-drama episode',
  version: '1.0.0',
  description: 'Draft and review one episode.',
  path: 'short-drama-episode',
  metadata: { domain: 'short-drama' },
};

const detail = {
  ...summary,
  schema: 'storyforge.workflow/v2',
  runtimeContract: 'storyforge.workflow-runtime/v1',
  requiredCapabilities: ['text-generation@1.0.0'],
  inputs: [
    {
      name: 'brief',
      model: 'models/episode-brief.yaml',
      required: true,
      description: 'The episode brief.',
    },
  ],
  outputs: [
    {
      name: 'draft',
      model: 'models/episode-draft.yaml',
      from: 'draft.text',
    },
  ],
  models: [],
  steps: [
    {
      id: 'draft',
      type: 'text.generate',
      version: '1.0.0',
      description: 'Write the draft.',
      metadata: {},
      configuration: {},
      inputs: [],
      outputs: [],
      dependsOn: [],
    },
  ],
};

afterEach(() => vi.unstubAllGlobals());

describe('CatalogPage', () => {
  it('opens a package and starts a run with typed inputs', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/workflows') {
        return Promise.resolve(reply({ packages: [summary], diagnostics: [] }));
      }
      if (url === '/api/workflows/short-drama-episode/1.0.0') {
        return Promise.resolve(reply(detail));
      }
      if (url === '/api/projects?includeArchived=false&limit=200') {
        return Promise.resolve(
          reply([
            {
              projectId: 'project_1',
              name: 'First project',
              description: null,
              status: 'active',
              runCount: 0,
              createdAt: '2026-12-13T00:00:00Z',
              updatedAt: '2026-12-13T00:00:00Z',
            },
          ]),
        );
      }
      if (url === '/api/runs') {
        return Promise.resolve(reply({ runId: 'run_9', status: 'queued' }, 202));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/']}>
        <Routes>
          <Route path="/" element={<CatalogPage />} />
          <Route path="/runs/:runId" element={<p>run started</p>} />
        </Routes>
      </MemoryRouter>,
    );

    await userEvent.click(
      await screen.findByRole('button', { name: /short-drama episode/i }),
    );
    await userEvent.selectOptions(
      await screen.findByLabelText(/^project$/i),
      'project_1',
    );
    expect(
      await screen.findByText(/models\/episode-draft\.yaml · from draft\.text/),
    ).toBeInTheDocument();
    const brief = await screen.findByLabelText(/brief/i);
    fireEvent.change(brief, { target: { value: '{"title":"The Quiet Part"}' } });
    await userEvent.click(screen.getByRole('button', { name: /start run/i }));

    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/runs',
        expect.objectContaining({
          method: 'POST',
          body: expect.stringContaining('"workflowId":"short-drama-episode"'),
        }),
      ),
    );
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/runs',
      expect.objectContaining({
        body: expect.stringContaining('"projectId":"project_1"'),
      }),
    );
    expect(await screen.findByText('run started')).toBeInTheDocument();
  });
});
