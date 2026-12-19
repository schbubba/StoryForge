import { useEffect, useRef, useState, type FormEvent } from 'react';
import { api, type ArtifactRatingList } from '../api/client';
import { when } from '../lib/format';
import { useSessionPermissions } from '../lib/sessionPermissions';
import {
  canUsePermission,
  permissionMessage,
  reviewFailure,
  type ReviewFailure,
} from '../lib/reviewErrors';
import {
  BusyButton,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from './Feedback';

interface ArtifactRatingPanelProps {
  projectId: string;
  artifactId: string;
  version: number;
}

export function ArtifactRatingPanel({
  projectId,
  artifactId,
  version,
}: ArtifactRatingPanelProps) {
  const { actor, scopes, permissions } = useSessionPermissions();
  const [ratingList, setRatingList] = useState<ArtifactRatingList | null>(null);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState<ErrorState | null>(null);
  const [reloadToken, setReloadToken] = useState(0);
  const [score, setScore] = useState('');
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<ReviewFailure | null>(null);
  const [success, setSuccess] = useState<string | null>(null);
  const alive = useRef(true);
  const submitting = useRef(false);
  const canRate = canUsePermission(
    permissions,
    scopes,
    actor,
    'artifact.write',
    'run',
  );
  const permission = permissionMessage(
    'Adding a rating',
    'run',
    scopes,
    actor,
    'artifact.write',
    permissions,
  );

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  useEffect(() => {
    let active = true;
    setLoading(true);
    setLoadError(null);
    api
      .getArtifactRatings(projectId, artifactId, version)
      .then((list) => {
        if (active) {
          setRatingList(list);
        }
      })
      .catch((cause: unknown) => {
        if (active) {
          setLoadError(
            errorState(cause, () =>
              setReloadToken((value) => value + 1),
            ),
          );
        }
      })
      .finally(() => {
        if (active) {
          setLoading(false);
        }
      });
    return () => {
      active = false;
    };
  }, [projectId, artifactId, version, reloadToken]);

  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (submitting.current || busy || !score || !actor?.trim()) {
      return;
    }
    submitting.current = true;
    setBusy(true);
    setFailure(null);
    setSuccess(null);
    try {
      const created = await api.rateArtifact(projectId, artifactId, version, {
        score: Number(score),
        note: note.trim() || undefined,
        actor: actor.trim(),
      });
      if (!alive.current) {
        return;
      }
      setLoadError(null);
      if (ratingList === null || loadError !== null) {
        setReloadToken((value) => value + 1);
      } else {
        setRatingList((current) => {
          const ratings = [...(current?.ratings ?? []), created];
          const average =
            ratings.reduce((sum, item) => sum + item.score, 0) /
            ratings.length;
          return {
            ratings,
            count: ratings.length,
            average: Math.round(average * 100) / 100,
          };
        });
      }
      setScore('');
      setNote('');
      setSuccess('Rating added.');
    } catch (cause) {
      if (!alive.current) {
        return;
      }
      setFailure(
        reviewFailure(cause, {
          fallback: 'Rating not added',
          conflict: 'Rating conflict',
          missing: 'Artifact version not found',
        }),
      );
    } finally {
      submitting.current = false;
      if (alive.current) {
        setBusy(false);
      }
    }
  };

  return (
    <section
      className="artifact-review-block"
      aria-labelledby="artifact-rating-heading"
    >
      <h5 id="artifact-rating-heading">Human ratings</h5>
      <p className="muted small">
        Ratings are reviewer feedback. They do not release a run or change the
        QA gate.
      </p>
      {loading && ratingList === null && loadError === null && (
        <LoadingState label="Loading ratings…" />
      )}
      {loadError !== null && <ErrorNotice error={loadError} />}
      {ratingList !== null && (
        <>
          {ratingList.count > 0 ? (
            <p>
              <strong>{ratingList.average ?? '—'}</strong> average from{' '}
              {ratingList.count} rating{ratingList.count === 1 ? '' : 's'}.
            </p>
          ) : (
            <p className="muted">No ratings yet.</p>
          )}
          {ratingList.ratings.length > 0 && (
            <ul className="artifact-rating-list">
              {ratingList.ratings.map((rating) => (
                <li key={rating.ratingId}>
                  <p>
                    <strong>{rating.score}/5</strong> by {rating.actor} ·{' '}
                    {when(rating.createdAt)}
                  </p>
                  {rating.note && (
                    <p className="muted small">{rating.note}</p>
                  )}
                </li>
              ))}
            </ul>
          )}
        </>
      )}
      {success !== null && (
        <p className="notice notice-success" role="status">
          {success}
        </p>
      )}
      {failure !== null && (
        <ErrorNotice title={failure.title} error={failure.error} />
      )}
      {canRate ? (
        <form
          className="artifact-rating-form"
          onSubmit={(event) => void submit(event)}
          aria-busy={busy}
        >
          <label className="field">
            <span>Score</span>
            <select
              value={score}
              disabled={busy}
              onChange={(event) => setScore(event.target.value)}
            >
              <option value="">Choose a score</option>
              {[1, 2, 3, 4, 5].map((value) => (
                <option key={value} value={value}>
                  {value}
                </option>
              ))}
            </select>
          </label>
          <label className="field">
            <span>Rating note (optional)</span>
            <textarea
              rows={2}
              maxLength={1000}
              value={note}
              disabled={busy}
              onChange={(event) => setNote(event.target.value)}
            />
          </label>
          <div className="actions">
            <BusyButton
              type="submit"
              busy={busy}
              busyLabel="Adding rating…"
              disabled={!score}
            >
              Add rating
            </BusyButton>
          </div>
        </form>
      ) : (
        <PermissionDenied>{permission}</PermissionDenied>
      )}
    </section>
  );
}
