import { useEffect, useState } from 'react';
import { api, type ArtifactVersionDetail } from '../api/client';
import { ErrorNotice, LoadingState, errorState, type ErrorState } from './Feedback';

export function ArtifactPreview({ detail }: { detail: ArtifactVersionDetail }) {
  const [preview, setPreview] = useState<string | null>(null);
  const [previewError, setPreviewError] = useState<ErrorState | null>(null);
  const [previewBusy, setPreviewBusy] = useState(false);
  const link = detail.contentLink;
  const previewable = Boolean(
    link &&
      (detail.mediaType.startsWith('application/json') ||
        detail.mediaType.startsWith('text/')),
  );

  useEffect(() => {
    if (!previewable || !link) {
      setPreview(null);
      setPreviewError(null);
      setPreviewBusy(false);
      return;
    }

    const contentLink = link;
    let active = true;
    const loadPreview = async () => {
      setPreview(null);
      setPreviewError(null);
      setPreviewBusy(true);
      try {
        const text = await api.artifactContent(contentLink);
        if (active) {
          setPreview(text);
        }
      } catch (cause) {
        if (active) {
          setPreviewError(errorState(cause, () => void loadPreview()));
        }
      } finally {
        if (active) {
          setPreviewBusy(false);
        }
      }
    };
    void loadPreview();
    return () => {
      active = false;
    };
  }, [link, previewable]);

  if (!previewable) {
    return null;
  }

  return (
    <>
      {previewBusy && <LoadingState label="Loading preview…" />}
      {preview !== null && <pre className="artifact-preview">{preview}</pre>}
      {previewError !== null && <ErrorNotice error={previewError} />}
    </>
  );
}
