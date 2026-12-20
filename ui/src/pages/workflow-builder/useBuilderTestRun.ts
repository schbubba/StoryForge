import { useState, type Dispatch, type SetStateAction } from 'react';
import { ApiError } from '../../api/client';
import {
  workflowBuilderApi,
  type BuilderDraft,
  type BuilderValidationResponse,
} from '../../api/workflowBuilderApi';
import type { ErrorState } from '../../components/Feedback';
import { workflowErrorState } from '../../lib/workflowErrors';
import { buildTestInputs, testRequest } from '../../lib/workflowBuilder';
import type { AliveRef, Notice, TestRunState } from './types';

export function useBuilderTestRunState() {
  const [projectId, setProjectId] = useState('');
  const [testInputs, setTestInputs] = useState<Record<string, string>>({});
  const [testErrors, setTestErrors] = useState<Record<string, string>>({});
  const [testRun, setTestRun] = useState<TestRunState | null>(null);

  return {
    projectId,
    setProjectId,
    testInputs,
    setTestInputs,
    testErrors,
    setTestErrors,
    testRun,
    setTestRun,
  };
}

export interface BuilderTestRunOptions {
  alive: AliveRef;
  canWrite: boolean;
  draft: BuilderDraft | null;
  projectId: string;
  testInputs: Record<string, string>;
  persistDraft: (draft: BuilderDraft) => Promise<BuilderDraft | null>;
  setTestErrors: Dispatch<SetStateAction<Record<string, string>>>;
  setTestRun: Dispatch<SetStateAction<TestRunState | null>>;
  setValidation: Dispatch<SetStateAction<BuilderValidationResponse | null>>;
  setError: Dispatch<SetStateAction<ErrorState | null>>;
  setNotice: Dispatch<SetStateAction<Notice | null>>;
  setPending: Dispatch<SetStateAction<string | null>>;
}

export function createStartDraftTest(options: BuilderTestRunOptions) {
  const {
    alive,
    canWrite,
    draft,
    projectId,
    testInputs,
    persistDraft,
    setTestErrors,
    setTestRun,
    setValidation,
    setError,
    setNotice,
    setPending,
  } = options;

  const startDraftTest = async () => {
    if (!draft) {
      return;
    }
    setError(null);
    setNotice(null);
    setTestErrors({});
    setTestRun(null);
    if (!projectId) {
      setError({
        message: 'Select a project before you start a draft test run.',
        requestId: null,
      });
      return;
    }
    const built = buildTestInputs(draft, testInputs);
    if (Object.keys(built.errors).length > 0) {
      setTestErrors(built.errors);
      return;
    }
    setPending(canWrite ? 'Saving…' : 'Starting draft test run…');
    try {
      const saved = canWrite ? await persistDraft(draft) : draft;
      if (!saved) {
        return;
      }
      setPending('Starting draft test run…');
      const response = await workflowBuilderApi.testDraft(
        saved.draftId,
        testRequest(projectId, built.inputs ?? {}),
      );
      if (!alive.current) {
        return;
      }
      setTestRun(response);
      setNotice({
        tone: 'success',
        text: `Draft test run started for ${saved.version} with a draft test version.`,
      });
    } catch (cause) {
      if (alive.current) {
        if (cause instanceof ApiError && cause.diagnostics.length > 0) {
          try {
            const result = await workflowBuilderApi.validateDraft(
              draft.draftId,
            );
            if (alive.current) {
              setValidation(result);
            }
          } catch {
            // Keep the original error visible below.
          }
        }
        setError(workflowErrorState(cause, undefined, 'draft'));
      }
    } finally {
      if (alive.current) {
        setPending(null);
      }
    }
  };

  return startDraftTest;
}
