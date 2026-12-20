import {
  useEffect,
  useRef,
  useState,
  type Dispatch,
  type SetStateAction,
} from 'react';
import {
  api,
  type ProjectSummary,
  type WorkflowDetail,
  type WorkflowSummary,
} from '../../api/client';
import {
  workflowBuilderApi,
  type BuilderDraft,
  type BuilderDraftSummary,
  type BuilderTemplate,
  type BuilderValidationResponse,
} from '../../api/workflowBuilderApi';
import type { ErrorState } from '../../components/Feedback';
import { workflowErrorState } from '../../lib/workflowErrors';
import {
  draftContent,
  initialTestInputText,
  type WorkflowContracts,
} from '../../lib/workflowBuilder';
import { summaryOf } from './draftOperations';
import type { AliveRef, Notice, TestRunState } from './types';

export interface BuilderWorkspaceOptions {
  alive: AliveRef;
  initialDraftId: string | null;
  initialCopy: string | null;
  setNotice: Dispatch<SetStateAction<Notice | null>>;
  setProjectId: Dispatch<SetStateAction<string>>;
  setTestInputs: Dispatch<SetStateAction<Record<string, string>>>;
  setTestErrors: Dispatch<SetStateAction<Record<string, string>>>;
  setTestRun: Dispatch<SetStateAction<TestRunState | null>>;
  setVersionDetail: Dispatch<SetStateAction<WorkflowDetail | null>>;
  loadVersions: (id: string) => Promise<void>;
}

export function useBuilderWorkspace(options: BuilderWorkspaceOptions) {
  const {
    alive,
    initialDraftId,
    initialCopy,
    setNotice,
    setProjectId,
    setTestInputs,
    setTestErrors,
    setTestRun,
    setVersionDetail,
    loadVersions,
  } = options;

  const [templates, setTemplates] = useState<BuilderTemplate[]>([]);
  const [drafts, setDrafts] = useState<BuilderDraftSummary[]>([]);
  const [packages, setPackages] = useState<WorkflowSummary[]>([]);
  const [contracts, setContracts] = useState<WorkflowContracts | null>(null);
  const [projects, setProjects] = useState<ProjectSummary[]>([]);
  const [draft, setDraft] = useState<BuilderDraft | null>(null);
  const [validation, setValidation] =
    useState<BuilderValidationResponse | null>(null);

  const [templateId, setTemplateId] = useState('text-generation');
  const [copyKey, setCopyKey] = useState('');
  const [importFile, setImportFile] = useState<File | null>(null);

  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState<ErrorState | null>(null);
  const [error, setError] = useState<ErrorState | null>(null);
  const [pending, setPending] = useState<string | null>(null);
  const [confirmDelete, setConfirmDelete] = useState(false);

  const importInputRef = useRef<HTMLInputElement>(null);

  const loadInitial = async () => {
    setLoading(true);
    setLoadError(null);
    try {
      const [
        templateList,
        draftList,
        workflowList,
        contractResponse,
        projectList,
      ] = await Promise.all([
        workflowBuilderApi.listTemplates(),
        workflowBuilderApi.listDrafts(),
        api.listWorkflows(),
        api.getWorkflowContracts(),
        api.listProjects(false, 200),
      ]);
      if (!alive.current) {
        return;
      }
      setTemplates(templateList);
      setDrafts(draftList);
      setPackages(workflowList.packages);
      setContracts(contractResponse);
      setProjects(projectList);
      setProjectId((current) => current || projectList[0]?.projectId || '');
      if (
        templateList[0] &&
        !templateList.some((item) => item.id === templateId)
      ) {
        setTemplateId(templateList[0].id);
      }
      if (initialCopy) {
        const matching = workflowList.packages.find(
          (item) => `${item.id}@${item.version}` === initialCopy,
        );
        if (matching) {
          setCopyKey(initialCopy);
        }
      }
      if (initialDraftId) {
        try {
          const loaded = await workflowBuilderApi.getDraft(initialDraftId);
          if (alive.current) {
            setDraft(loaded);
            setTestInputs(initialTestInputText(loaded));
            setValidation(null);
            void loadVersions(loaded.id);
          }
        } catch (cause) {
          if (alive.current) {
            setError(workflowErrorState(cause, undefined, 'draft'));
          }
        }
      }
    } catch (cause) {
      if (alive.current) {
        setLoadError(workflowErrorState(cause, () => void loadInitial()));
      }
    } finally {
      if (alive.current) {
        setLoading(false);
      }
    }
  };

  useEffect(() => {
    alive.current = true;
    void loadInitial();
    return () => {
      alive.current = false;
    };
    // Initial load runs once for the page mount.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const reloadDrafts = async () => {
    try {
      const list = await workflowBuilderApi.listDrafts();
      if (alive.current) {
        setDrafts(list);
      }
    } catch {
      // The current action already reported its result; keep the old list.
    }
  };

  const openDraft = async (draftId: string) => {
    if (pending !== null) {
      return;
    }
    setPending('Opening draft…');
    setError(null);
    setNotice(null);
    setVersionDetail(null);
    setTestRun(null);
    setTestErrors({});
    try {
      const loaded = await workflowBuilderApi.getDraft(draftId);
      if (!alive.current) {
        return;
      }
      setDraft(loaded);
      setValidation(null);
      setTestInputs(initialTestInputText(loaded));
      void loadVersions(loaded.id);
    } catch (cause) {
      if (alive.current) {
        setError(
          workflowErrorState(cause, () => void openDraft(draftId), 'draft'),
        );
      }
    } finally {
      if (alive.current) {
        setPending(null);
      }
    }
  };

  const applyDraft = (next: BuilderDraft) => {
    setDraft(next);
    setValidation(null);
    setError(null);
    setNotice(null);
  };

  const persistDraft = async (
    draftToSave: BuilderDraft,
  ): Promise<BuilderDraft | null> => {
    try {
      const saved = await workflowBuilderApi.updateDraft(
        draftToSave.draftId,
        draftContent(draftToSave),
      );
      if (!alive.current) {
        return saved;
      }
      setDraft(saved);
      setDrafts((current) => {
        const summary = summaryOf(saved);
        const exists = current.some((item) => item.draftId === saved.draftId);
        return exists
          ? current.map((item) =>
              item.draftId === saved.draftId ? summary : item,
            )
          : [summary, ...current];
      });
      return saved;
    } catch (cause) {
      if (alive.current) {
        setError(workflowErrorState(cause, undefined, 'draft'));
      }
      return null;
    }
  };

  return {
    templates,
    drafts,
    setDrafts,
    packages,
    contracts,
    projects,
    draft,
    setDraft,
    validation,
    setValidation,
    templateId,
    setTemplateId,
    copyKey,
    setCopyKey,
    importFile,
    setImportFile,
    importInputRef,
    loading,
    loadError,
    error,
    setError,
    pending,
    setPending,
    confirmDelete,
    setConfirmDelete,
    reloadDrafts,
    openDraft,
    applyDraft,
    persistDraft,
  };
}
