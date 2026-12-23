import { describe, expect, it, vi } from 'vitest';
import { act, renderHook, waitFor } from '@testing-library/react';
import type { Dispatch, SetStateAction } from 'react';
import type { WorkflowSummary } from '../../api/client';
import {
  workflowBuilderApi,
  type BuilderDraft,
  type BuilderValidationResponse,
} from '../../api/workflowBuilderApi';
import type { ErrorState } from '../../components/Feedback';
import { createStartDraftTest } from './useBuilderTestRun';
import { useBuilderVersions } from './useBuilderVersions';
import type { Notice, TestRunState } from './types';

function spyDispatch<T>() {
  return vi.fn() as unknown as Dispatch<SetStateAction<T>>;
}

function baseDraft(overrides: Partial<BuilderDraft> = {}): BuilderDraft {
  return {
    draftId: 'draft-1',
    schema: 'storyforge.workflow/v2',
    id: 'text-workflow',
    name: 'Text workflow',
    version: '1.0.0',
    description: 'Demo draft',
    category: null,
    subcategory: null,
    metadata: {},
    requiredCapabilities: [],
    inputs: [],
    outputs: [],
    models: [],
    steps: [],
    createdAt: '2026-12-19T00:00:00Z',
    updatedAt: '2026-12-19T00:00:00Z',
    publishedVersions: [],
    ...overrides,
  } as BuilderDraft;
}

const summary = {
  id: 'text-workflow',
  name: 'Text workflow',
  version: '1.0.0',
  description: 'Generates a text response.',
  category: 'general',
  subcategory: null,
  path: 'text-workflow-v1.0.0',
  metadata: {},
  scope: 'organization',
} as unknown as WorkflowSummary;

describe('useBuilderVersions', () => {
  it('loads trimmed ids and ignores blank ids', async () => {
    const listVersions = vi
      .spyOn(workflowBuilderApi, 'listVersions')
      .mockResolvedValue([summary]);
    const setNotice = spyDispatch<Notice | null>();
    const { result } = renderHook(() =>
      useBuilderVersions({ current: true }, setNotice),
    );

    await act(async () => {
      await result.current.loadVersions('   ');
    });
    expect(listVersions).not.toHaveBeenCalled();
    expect(result.current.versions).toEqual([]);

    await act(async () => {
      await result.current.loadVersions('  text-workflow  ');
    });
    expect(listVersions).toHaveBeenCalledWith('text-workflow');
    await waitFor(() =>
      expect(result.current.versions).toEqual([summary]),
    );
    expect(result.current.versionsLoading).toBe(false);

    await act(async () => {
      await result.current.loadVersions('  ');
    });
    expect(result.current.versions).toEqual([]);
    listVersions.mockRestore();
  });

  it('ignores a stale version response after a newer draft loads', async () => {
    let resolveFirst: ((versions: WorkflowSummary[]) => void) | undefined;
    const first = new Promise<WorkflowSummary[]>((resolve) => {
      resolveFirst = resolve;
    });
    const newer = {
      ...summary,
      id: 'newer-workflow',
      version: '2.0.0',
      path: 'newer-workflow-v2.0.0',
    } as unknown as WorkflowSummary;
    const listVersions = vi
      .spyOn(workflowBuilderApi, 'listVersions')
      .mockImplementation((id) =>
        id === 'first-workflow' ? first : Promise.resolve([newer]),
      );
    const setNotice = spyDispatch<Notice | null>();
    const { result } = renderHook(() =>
      useBuilderVersions({ current: true }, setNotice),
    );

    act(() => {
      void result.current.loadVersions('first-workflow');
    });
    await act(async () => {
      await result.current.loadVersions('newer-workflow');
    });
    expect(result.current.versions).toEqual([newer]);
    expect(result.current.versionsLoading).toBe(false);

    await act(async () => {
      resolveFirst?.([summary]);
      await first;
    });

    expect(result.current.versions).toEqual([newer]);
    expect(result.current.versionsLoading).toBe(false);
    listVersions.mockRestore();
  });
});

describe('createStartDraftTest', () => {
  it('reports a missing project before it calls the API', async () => {
    const setTestErrors = spyDispatch<Record<string, string>>();
    const setTestRun = spyDispatch<TestRunState | null>();
    const setValidation = spyDispatch<BuilderValidationResponse | null>();
    const setError = spyDispatch<ErrorState | null>();
    const setNotice = spyDispatch<Notice | null>();
    const setPending = spyDispatch<string | null>();
    const persistDraft = vi.fn(async () => null);
    const start = createStartDraftTest({
      alive: { current: true },
      canWrite: true,
      draft: baseDraft(),
      projectId: '',
      testInputs: {},
      persistDraft,
      setTestErrors,
      setTestRun,
      setValidation,
      setError,
      setNotice,
      setPending,
    });

    await start();

    expect(setError).toHaveBeenLastCalledWith({
      message: 'Select a project before you start a draft test run.',
      requestId: null,
    });
    expect(setPending).not.toHaveBeenCalled();
    expect(persistDraft).not.toHaveBeenCalled();
  });

  it('returns input errors without starting a run', async () => {
    const setTestErrors = spyDispatch<Record<string, string>>();
    const setTestRun = spyDispatch<TestRunState | null>();
    const setValidation = spyDispatch<BuilderValidationResponse | null>();
    const setError = spyDispatch<ErrorState | null>();
    const setNotice = spyDispatch<Notice | null>();
    const setPending = spyDispatch<string | null>();
    const draft = baseDraft({
      inputs: [
        {
          name: 'brief',
          model: 'models/request.yaml',
          required: true,
          description: '',
        },
      ],
    });
    const start = createStartDraftTest({
      alive: { current: true },
      canWrite: true,
      draft,
      projectId: 'project_1',
      testInputs: {},
      persistDraft: vi.fn(async () => null),
      setTestErrors,
      setTestRun,
      setValidation,
      setError,
      setNotice,
      setPending,
    });

    await start();

    expect(setTestErrors).toHaveBeenCalledWith({
      brief: 'Input "brief" is required.',
    });
    expect(setPending).not.toHaveBeenCalled();
  });

  it('starts a draft test run and reports the run', async () => {
    const draft = baseDraft({
      inputs: [
        {
          name: 'brief',
          model: 'models/request.yaml',
          required: true,
          description: '',
        },
      ],
      models: [
        {
          id: 'request',
          name: 'Request',
          version: '1.0.0',
          kind: 'object',
          description: '',
          path: 'models/request.yaml',
          fields: [
            {
              name: 'topic',
              type: 'string',
              required: true,
              description: '',
              constraints: {},
            },
          ],
        },
      ],
    });
    const testDraft = vi
      .spyOn(workflowBuilderApi, 'testDraft')
      .mockResolvedValue({ runId: 'run_test', status: 'queued' });
    const setTestErrors = spyDispatch<Record<string, string>>();
    const setTestRun = spyDispatch<TestRunState | null>();
    const setValidation = spyDispatch<BuilderValidationResponse | null>();
    const setError = spyDispatch<ErrorState | null>();
    const setNotice = spyDispatch<Notice | null>();
    const setPending = spyDispatch<string | null>();
    const persistDraft = vi.fn(async () => null);
    const start = createStartDraftTest({
      alive: { current: true },
      canWrite: false,
      draft,
      projectId: 'project_1',
      testInputs: { brief: '{"topic":"Tides"}' },
      persistDraft,
      setTestErrors,
      setTestRun,
      setValidation,
      setError,
      setNotice,
      setPending,
    });

    await start();

    expect(persistDraft).not.toHaveBeenCalled();
    expect(testDraft).toHaveBeenCalledWith(draft.draftId, {
      projectId: 'project_1',
      inputs: { brief: { topic: 'Tides' } },
    });
    expect(setTestRun).toHaveBeenCalledWith({
      runId: 'run_test',
      status: 'queued',
    });
    expect(setNotice).toHaveBeenCalledWith({
      tone: 'success',
      text: 'Draft test run started for 1.0.0 with a draft test version.',
    });
    expect(setPending).toHaveBeenNthCalledWith(1, 'Starting draft test run…');
    expect(setPending).toHaveBeenLastCalledWith(null);
    testDraft.mockRestore();
  });
});
