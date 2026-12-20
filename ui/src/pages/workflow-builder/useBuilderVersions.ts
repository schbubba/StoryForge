import { useState, type Dispatch, type SetStateAction } from 'react';
import {
  api,
  type WorkflowDetail,
  type WorkflowSummary,
} from '../../api/client';
import { workflowBuilderApi } from '../../api/workflowBuilderApi';
import type { ErrorState } from '../../components/Feedback';
import { workflowErrorState } from '../../lib/workflowErrors';
import { downloadExport } from '../../lib/workflowBuilder';
import type { AliveRef, Notice } from './types';

export function useBuilderVersions(
  alive: AliveRef,
  setNotice: Dispatch<SetStateAction<Notice | null>>,
) {
  const [versions, setVersions] = useState<WorkflowSummary[]>([]);
  const [versionsLoading, setVersionsLoading] = useState(false);
  const [versionDetail, setVersionDetail] = useState<WorkflowDetail | null>(
    null,
  );
  const [versionBusy, setVersionBusy] = useState<string | null>(null);
  const [versionError, setVersionError] = useState<ErrorState | null>(null);

  const loadVersions = async (id: string) => {
    if (!id.trim()) {
      setVersions([]);
      return;
    }
    setVersionsLoading(true);
    setVersionError(null);
    try {
      const list = await workflowBuilderApi.listVersions(id.trim());
      if (alive.current) {
        setVersions(list);
      }
    } catch (cause) {
      if (alive.current) {
        setVersions([]);
        setVersionError(
          workflowErrorState(cause, () => void loadVersions(id.trim())),
        );
      }
    } finally {
      if (alive.current) {
        setVersionsLoading(false);
      }
    }
  };

  const exportVersion = async (summary: WorkflowSummary) => {
    setVersionBusy(`export-${summary.id}@${summary.version}`);
    setVersionError(null);
    try {
      const exported = await workflowBuilderApi.exportPublished(
        summary.id,
        summary.version,
      );
      if (!alive.current) {
        return;
      }
      downloadExport(exported);
      setNotice({
        tone: 'success',
        text: `Exported published version ${summary.id}@${summary.version} as ${exported.fileName}.`,
      });
    } catch (cause) {
      if (alive.current) {
        setVersionError(workflowErrorState(cause));
      }
    } finally {
      if (alive.current) {
        setVersionBusy(null);
      }
    }
  };

  const viewVersion = async (summary: WorkflowSummary) => {
    setVersionBusy(`view-${summary.id}@${summary.version}`);
    setVersionError(null);
    try {
      const detail = await api.getWorkflow(summary.id, summary.version);
      if (alive.current) {
        setVersionDetail(detail);
      }
    } catch (cause) {
      if (alive.current) {
        setVersionError(workflowErrorState(cause));
      }
    } finally {
      if (alive.current) {
        setVersionBusy(null);
      }
    }
  };

  return {
    versions,
    setVersions,
    versionsLoading,
    versionDetail,
    setVersionDetail,
    versionBusy,
    versionError,
    loadVersions,
    exportVersion,
    viewVersion,
  };
}
