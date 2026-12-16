import { useEffect, useState } from 'react';
import { api, type ArtifactVersionDetail } from '../api/client';
import {
  PREVIEW_CHAR_LIMIT,
  TEXT_PREVIEW_LIMIT_BYTES,
  artifactDownloadName,
  artifactPreviewKind,
  formatArtifactText,
} from '../lib/artifacts';
import { formatBytes } from '../lib/format';
import { ErrorNotice, LoadingState, errorState, type ErrorState } from './Feedback';

interface ArtifactPreviewProps {
  detail: ArtifactVersionDetail;
  loadContent?: (link: string) => Promise<string>;
}

export function ArtifactPreview({ detail, loadContent }: ArtifactPreviewProps) {
  const [preview, setPreview] = useState<string | null>(null);
  const [previewNote, setPreviewNote] = useState<string | null>(null);
  const [invalidJson, setInvalidJson] = useState(false);
  const [previewError, setPreviewError] = useState<ErrorState | null>(null);
  const [previewBusy, setPreviewBusy] = useState(false);
  const link = detail.contentLink;
  const kind = artifactPreviewKind(detail.mediaType);
  const safeName = artifactDownloadName(detail);
  const textLike = kind === 'json' || kind === 'text';
  const tooLarge = textLike && detail.byteLength > TEXT_PREVIEW_LIMIT_BYTES;
  const previewable = Boolean(link && textLike && !tooLarge);

  useEffect(() => {
    if (!previewable || !link) {
      setPreview(null);
      setPreviewNote(null);
      setInvalidJson(false);
      setPreviewError(null);
      setPreviewBusy(false);
      return;
    }

    const contentLink = link;
    let active = true;
    const loadPreview = async () => {
      setPreview(null);
      setPreviewNote(null);
      setInvalidJson(false);
      setPreviewError(null);
      setPreviewBusy(true);
      try {
        const readContent = loadContent ?? api.artifactContent;
        const text = await readContent(contentLink);
        if (!active) {
          return;
        }
        if (text.length > PREVIEW_CHAR_LIMIT) {
          if (kind === 'json') {
            const fullJson = formatArtifactText(text, 'json');
            if (!fullJson.invalidJson) {
              setPreview(fullJson.text.slice(0, PREVIEW_CHAR_LIMIT));
              setInvalidJson(false);
              setPreviewNote(
                `Preview is limited to the first ${PREVIEW_CHAR_LIMIT.toLocaleString()} formatted characters. Download the file to read all of it.`,
              );
              return;
            }
          }
          const limited = text.slice(0, PREVIEW_CHAR_LIMIT);
          const formatted = formatArtifactText(limited, kind);
          setPreview(formatted.text);
          setInvalidJson(formatted.invalidJson);
          setPreviewNote(
            `Preview is limited to the first ${PREVIEW_CHAR_LIMIT.toLocaleString()} characters. Download the file to read all of it.`,
          );
          return;
        }
        const formatted = formatArtifactText(text, kind);
        setPreview(formatted.text);
        setInvalidJson(formatted.invalidJson);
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
  }, [link, previewable, kind, loadContent]);

  if (!link) {
    return (
      <p className="artifact-message">
        Content is not available for this version.
      </p>
    );
  }

  if (kind === 'image') {
    return (
      <figure className="artifact-media">
        <img src={link} alt={`Preview of ${safeName}`} />
        <figcaption className="muted small">{safeName}</figcaption>
      </figure>
    );
  }

  if (kind === 'audio') {
    return (
      <div className="artifact-media">
        <audio
          controls
          preload="metadata"
          src={link}
          aria-label={`Preview of ${safeName}`}
        >
          Your browser cannot play this audio file.
        </audio>
        <p className="muted small">
          Playback uses the artifact content endpoint. Seeking works when byte
          range requests are supported.
        </p>
      </div>
    );
  }

  if (kind === 'video') {
    return (
      <div className="artifact-media">
        <video
          controls
          preload="metadata"
          src={link}
          aria-label={`Preview of ${safeName}`}
        >
          Your browser cannot play this video file.
        </video>
        <p className="muted small">
          Playback uses the artifact content endpoint. Seeking works when byte
          range requests are supported.
        </p>
      </div>
    );
  }

  if (!textLike) {
    return (
      <p className="artifact-message">
        This file type ({detail.mediaType || 'unknown'}) cannot be previewed
        here. Use Download to get the file and open it in a suitable app.
      </p>
    );
  }

  if (tooLarge) {
    return (
      <p className="artifact-message">
        This file is too large to preview here (
        {formatBytes(detail.byteLength)}). Use Download to get the full file.
      </p>
    );
  }

  return (
    <>
      {previewBusy && <LoadingState label="Loading preview…" />}
      {invalidJson && (
        <p className="notice notice-warning" role="status">
          This JSON could not be formatted. Showing the raw text.
        </p>
      )}
      {previewNote && <p className="muted small">{previewNote}</p>}
      {preview !== null && <pre className="artifact-preview">{preview}</pre>}
      {previewError !== null && <ErrorNotice error={previewError} />}
    </>
  );
}
