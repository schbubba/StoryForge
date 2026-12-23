import type { Dispatch, RefObject, SetStateAction } from 'react';
import {
  ApiError,
  type WorkflowDetail,
  type WorkflowSummary,
} from '../../api/client';
import {
  workflowBuilderApi,
  type BuilderDraft,
  type BuilderDraftSummary,
  type BuilderValidationResponse,
} from '../../api/workflowBuilderApi';
import type { ErrorState } from '../../components/Feedback';
import { workflowErrorState } from '../../lib/workflowErrors';
import {
  apiDiagnosticsToBuilder,
  downloadExport,
  fileToBase64,
  initialTestInputText,
} from '../../lib/workflowBuilder';
import type { AliveRef, Notice, TestRunState } from './types';

export interface BuilderDraftActionsOptions {
  alive: AliveRef;
  canWrite: boolean;
  draft: BuilderDraft | null;
  templateId: string;
  copyKey: string;
  importFile: File | null;
  importInputRef: RefObject<HTMLInputElement | null>;
  persistDraft: (draft: BuilderDraft) => Promise<BuilderDraft | null>;
  reloadDrafts: () => Promise<void>;
  loadVersions: (id: string) => Promise<void>;
  setDraft: Dispatch<SetStateAction<BuilderDraft | null>>;
  rememberEtag: (etag: string | null) => void;
  markSaved: (draft: BuilderDraft | null) => void;
  setDrafts: Dispatch<SetStateAction<BuilderDraftSummary[]>>;
  setValidation: Dispatch<SetStateAction<BuilderValidationResponse | null>>;
  setError: Dispatch<SetStateAction<ErrorState | null>>;
  setNotice: Dispatch<SetStateAction<Notice | null>>;
  setPending: Dispatch<SetStateAction<string | null>>;
  setConfirmDelete: Dispatch<SetStateAction<boolean>>;
  setImportFile: Dispatch<SetStateAction<File | null>>;
  setVersions: Dispatch<SetStateAction<WorkflowSummary[]>>;
  setVersionDetail: Dispatch<SetStateAction<WorkflowDetail | null>>;
  setTestInputs: Dispatch<SetStateAction<Record<string, string>>>;
  setTestErrors: Dispatch<SetStateAction<Record<string, string>>>;
  setTestRun: Dispatch<SetStateAction<TestRunState | null>>;
}

export function createBuilderDraftActions(options: BuilderDraftActionsOptions) {
  const {
    alive,
    canWrite,
    draft,
    templateId,
    copyKey,
    importFile,
    importInputRef,
    persistDraft,
    reloadDrafts,
    loadVersions,
    setDraft,
    rememberEtag,
    markSaved,
    setDrafts,
    setValidation,
    setError,
    setNotice,
    setPending,
    setConfirmDelete,
    setImportFile,
    setVersions,
    setVersionDetail,
    setTestInputs,
    setTestErrors,
    setTestRun,
  } = options;

  const saveDraft = async () => {
    if (!draft || !canWrite) {
      return;
    }
    setPending('Saving…');
    setError(null);
    try {
      const saved = await persistDraft(draft);
      if (saved && alive.current) {
        setNotice({ tone: 'success', text: 'Draft saved.' });
      }
    } finally {
      if (alive.current) {
        setPending(null);
      }
    }
  };

  const validateDraft = async () => {
    if (!draft) {
      return;
    }
    setPending(canWrite ? 'Saving…' : 'Validating…');
    setError(null);
    setNotice(null);
    try {
      const saved = canWrite ? await persistDraft(draft) : draft;
      if (!saved) {
        return;
      }
      setPending('Validating…');
      const result = await workflowBuilderApi.validateDraft(saved.draftId);
      if (!alive.current) {
        return;
      }
      setValidation(result);
      if (result.valid) {
        const warnings = result.diagnostics.filter(
          (item) => item.severity === 'warning',
        ).length;
        setNotice({
          tone: warnings > 0 ? 'warning' : 'success',
          text:
            warnings > 0
              ? `Validation passed with ${warnings} warning${warnings === 1 ? '' : 's'}. The draft can be published.`
              : 'Validation passed. The draft can be published.',
        });
      }
    } catch (cause) {
      if (alive.current) {
        setError(
          workflowErrorState(cause, () => void validateDraft(), 'draft'),
        );
      }
    } finally {
      if (alive.current) {
        setPending(null);
      }
    }
  };

  const publishDraft = async () => {
    if (!draft) {
      return;
    }
    setPending('Saving…');
    setError(null);
    setNotice(null);
    try {
      const saved = await persistDraft(draft);
      if (!saved) {
        return;
      }
      setPending('Publishing…');
      const published = await workflowBuilderApi.publishDraft(saved.draftId);
      if (!alive.current) {
        return;
      }
      const publishedVersions = [
        ...new Set([...saved.publishedVersions, published.version]),
      ];
      const updated: BuilderDraft = { ...saved, publishedVersions };
      setDraft(updated);
      setDrafts((current) =>
        current.map((item) =>
          item.draftId === saved.draftId
            ? { ...item, publishedVersions }
            : item,
        ),
      );
      setNotice({
        tone: 'success',
        text: `Published ${published.id}@${published.version} for this organization. Earlier published versions stay unchanged.`,
      });
      await loadVersions(published.id);
      await reloadDrafts();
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
            if (alive.current) {
              setValidation({
                valid: false,
                diagnostics: apiDiagnosticsToBuilder(cause.diagnostics),
              });
            }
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

  const createDraft = async () => {
    setPending('Creating draft…');
    setError(null);
    setNotice(null);
    setVersionDetail(null);
    try {
      let created: BuilderDraft;
      let etag: string | null = null;
      if (copyKey) {
        const separator = copyKey.lastIndexOf('@');
        const result = await workflowBuilderApi.createDraft({
          copyFromId: copyKey.slice(0, separator),
          copyFromVersion: copyKey.slice(separator + 1),
        });
        created = result.draft;
        etag = result.etag;
      } else {
        const result = await workflowBuilderApi.createDraft({ template: templateId });
        created = result.draft;
        etag = result.etag;
      }
      if (!alive.current) {
        return;
      }
      rememberEtag(etag);
      setDraft(created);
      markSaved(created);
      setValidation(null);
      setTestInputs(initialTestInputText(created));
      setTestRun(null);
      setTestErrors({});
      setVersions([]);
      await reloadDrafts();
      void loadVersions(created.id);
      setNotice({
        tone: 'success',
        text: 'New draft created for this organization. It is stored outside published workflow packages until you publish.',
      });
    } catch (cause) {
      if (alive.current) {
        setError(workflowErrorState(cause, () => void createDraft()));
      }
    } finally {
      if (alive.current) {
        setPending(null);
      }
    }
  };

  const importDraft = async () => {
    if (!importFile) {
      return;
    }
    setPending('Importing package…');
    setError(null);
    setNotice(null);
    try {
      const contentBase64 = await fileToBase64(importFile);
      const { draft: imported, etag } = await workflowBuilderApi.importDraft({
        fileName: importFile.name,
        contentBase64,
      });
      if (!alive.current) {
        return;
      }
      rememberEtag(etag);
      setDraft(imported);
      markSaved(imported);
      setValidation(null);
      setTestInputs(initialTestInputText(imported));
      setTestRun(null);
      setTestErrors({});
      setVersions([]);
      setVersionDetail(null);
      setImportFile(null);
      if (importInputRef.current) {
        importInputRef.current.value = '';
      }
      await reloadDrafts();
      void loadVersions(imported.id);
      setNotice({
        tone: 'success',
        text: `Imported ${importFile.name} as a draft for this organization. Review it and validate before you publish.`,
      });
    } catch (cause) {
      if (alive.current) {
        setError(workflowErrorState(cause, () => void importDraft(), 'draft'));
      }
    } finally {
      if (alive.current) {
        setPending(null);
      }
    }
  };

  const exportDraft = async () => {
    if (!draft) {
      return;
    }
    setPending('Preparing export…');
    setError(null);
    try {
      const saved = canWrite ? await persistDraft(draft) : draft;
      if (!saved) {
        return;
      }
      const exported = await workflowBuilderApi.exportDraft(saved.draftId);
      if (!alive.current) {
        return;
      }
      downloadExport(exported);
      setNotice({
        tone: 'success',
        text: `Exported ${exported.fileName}. The archive contains canonical workflow files.`,
      });
    } catch (cause) {
      if (alive.current) {
        setError(workflowErrorState(cause, () => void exportDraft(), 'draft'));
      }
    } finally {
      if (alive.current) {
        setPending(null);
      }
    }
  };

  const deleteDraft = async () => {
    if (!draft) {
      return;
    }
    setPending('Deleting draft…');
    setError(null);
    try {
      await workflowBuilderApi.deleteDraft(draft.draftId);
      if (!alive.current) {
        return;
      }
      setConfirmDelete(false);
      setDraft(null);
      rememberEtag(null);
      markSaved(null);
      setValidation(null);
      setVersions([]);
      setVersionDetail(null);
      setNotice({
        tone: 'success',
        text: 'Draft deleted. Published workflow versions are unchanged.',
      });
      await reloadDrafts();
    } catch (cause) {
      if (alive.current) {
        setConfirmDelete(false);
        setError(workflowErrorState(cause, undefined, 'draft'));
      }
    } finally {
      if (alive.current) {
        setPending(null);
      }
    }
  };

  return {
    saveDraft,
    validateDraft,
    publishDraft,
    createDraft,
    importDraft,
    exportDraft,
    deleteDraft,
  };
}
