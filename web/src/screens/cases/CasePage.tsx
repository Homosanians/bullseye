import { Cctv, Info, Trash2, X } from 'lucide-react';
import { useEffect, useState } from 'react';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import type { Case, CaseClip, ShareLinkModel } from '../../api/types';
import { ActionLinks, StatusText } from '../../components/ActionLinks';
import { Badge } from '../../components/Badge';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { Collapsible } from '../../components/Collapsible';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { Icon } from '../../components/Icon';
import { Status } from '../../components/Status';
import { navigate } from '../../navigation';
import { describeError } from '../errors';
import { ErrorAlert } from '../ErrorAlert';
import { liveHref } from '../liveAddress';
import { formatMoment, formatSpan, KEPT_LINE } from './caseText';
import styles from './cases.module.css';
import { SavedText } from './SavedText';
import { SharePanel } from './SharePanel';

function ClipRow({
  clip,
  onNote,
  onRemove,
}: {
  clip: CaseClip;
  onNote: (clip: CaseClip, note: string) => Promise<void>;
  onRemove: (clip: CaseClip) => void;
}) {
  return (
    <li className={styles.clip}>
      <span className={styles.clipDot} aria-hidden="true" />
      <div className={styles.clipBody}>
        <div className={styles.clipHead}>
          <div className={styles.clipTime}>
            <time dateTime={clip.start}>{formatMoment(clip.start)}</time>
            <span className={styles.clipSpan}>{formatSpan(clip.start, clip.end)}</span>
          </div>
          <span className={styles.clipCamera}>
            <Icon icon={Cctv} size="sm" />
            {clip.cameraName}
            <Badge variant="subtle">{clip.stream === 'main' ? 'HQ' : 'LQ'}</Badge>
          </span>
          <a
            className={styles.clipPlay}
            href={liveHref(clip.cameraId, Date.parse(clip.start))}
            aria-label={`Play the clip from ${clip.cameraName} at ${formatMoment(clip.start)}`}
          >
            Play
          </a>
          <button
            type="button"
            className={styles.iconButton}
            aria-label={`Remove the clip from ${clip.cameraName} at ${formatMoment(clip.start)}`}
            title="Remove from the case"
            onClick={() => {
              onRemove(clip);
            }}
          >
            <Icon icon={X} />
          </button>
        </div>
        <SavedText
          label={`Note for the clip from ${clip.cameraName} at ${formatMoment(clip.start)}`}
          placeholder="Describe what this clip shows"
          value={clip.note}
          onSave={(note) => onNote(clip, note)}
        />
      </div>
    </li>
  );
}

/**
 * `#/cases/<caseId>`: the title (edited in place), the clips on a line oldest first, each with a
 * note saved on blur, and a column with the summary, the actions and the share links. Download
 * and sharing are offered only where `canShare` says the user may export every camera; the box
 * refuses the rest anyway.
 */
export function CasePage({ caseId }: { caseId: string }) {
  const api = useApi();
  const [data, setData] = useState<Case | null>(null);
  const [missing, setMissing] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [infoShown, setInfoShown] = useState(true);
  const [deleting, setDeleting] = useState(false);
  const [removing, setRemoving] = useState<CaseClip | null>(null);

  useEffect(() => {
    let alive = true;
    api.getCase(caseId).then(
      (found) => {
        if (alive) setData(found);
      },
      (error: unknown) => {
        if (!alive) return;
        if (error instanceof ApiError && error.status === 404) setMissing(true);
        else setFailure(describeError(error).title);
      },
    );
    return () => {
      alive = false;
    };
  }, [api, caseId]);

  if (missing) {
    return (
      <div className={styles.page}>
        <p className={styles.message}>
          This case was not found. <a href="#/cases">Back to the cases</a>
        </p>
      </div>
    );
  }
  if (failure !== null) {
    return (
      <div className={styles.page}>
        <p role="alert" className={`${styles.message} ${styles.messageError}`}>
          The case could not be opened. {failure}.
        </p>
      </div>
    );
  }
  if (data === null) {
    return (
      <div className={styles.page}>
        <Status className={styles.message}>Loading the case…</Status>
      </div>
    );
  }

  const open = data.status === 'open';

  const change = async (patch: { title?: string; summary?: string }) => {
    const updated = await api.updateCase(caseId, patch);
    setData((was) =>
      was === null
        ? was
        : { ...was, title: updated.title, summary: updated.summary, updatedAt: updated.updatedAt },
    );
  };

  async function toggleStatus() {
    setProblem(null);
    try {
      const updated = await api.updateCase(caseId, { status: open ? 'closed' : 'open' });
      setData((was) =>
        was === null ? was : { ...was, status: updated.status, updatedAt: updated.updatedAt },
      );
    } catch (error) {
      setProblem(describeError(error).title);
    }
  }

  async function removeClip(clip: CaseClip) {
    setProblem(null);
    try {
      await api.removeClip(caseId, clip.id);
      setData((was) =>
        was === null ? was : { ...was, clips: was.clips.filter((each) => each.id !== clip.id) },
      );
    } catch (error) {
      setProblem(describeError(error).title);
    }
  }

  async function deleteCase() {
    setDeleting(false);
    setProblem(null);
    try {
      await api.deleteCase(caseId);
      navigate('#/cases');
    } catch (error) {
      setProblem(describeError(error).title);
    }
  }

  const setShares = (next: (was: ShareLinkModel[]) => ShareLinkModel[]) => {
    setData((was) => (was === null ? was : { ...was, shares: next(was.shares) }));
  };

  return (
    <div className={styles.page}>
      <p className={styles.back}>
        <a href="#/cases">Cases</a>
      </p>
      <div className={styles.titleRow}>
        <SavedText
          label="Case title"
          kind="line"
          required
          maxLength={200}
          className={styles.titleInput}
          value={data.title}
          onSave={(title) => change({ title })}
        />
        <StatusText tone={open ? 'success' : 'muted'}>{open ? 'Open' : 'Closed'}</StatusText>
      </div>
      {infoShown && (
        <div className={styles.info}>
          <Callout tone="info">{KEPT_LINE}</Callout>
          <button
            type="button"
            className={styles.iconButton}
            aria-label="Dismiss this note"
            onClick={() => {
              setInfoShown(false);
            }}
          >
            <Icon icon={X} />
          </button>
        </div>
      )}
      <ErrorAlert className={styles.alert}>{problem}</ErrorAlert>
      <div className={styles.columns}>
        <section className={styles.clips} aria-label="Clips">
          {data.clips.length === 0 ? (
            <p className={styles.empty}>
              <Icon icon={Info} size="sm" /> No clips yet. Open a camera in Recordings and use
              &ldquo;Add to case&rdquo;.
            </p>
          ) : (
            <ol className={styles.clipList}>
              {data.clips.map((clip) => (
                <ClipRow
                  key={clip.id}
                  clip={clip}
                  onNote={async (each, note) => {
                    const updated = await api.updateClip(caseId, each.id, { note });
                    setData((was) =>
                      was === null
                        ? was
                        : {
                            ...was,
                            clips: was.clips.map((item) =>
                              item.id === updated.id ? { ...item, note: updated.note } : item,
                            ),
                          },
                    );
                  }}
                  onRemove={(each) => {
                    setRemoving(each);
                  }}
                />
              ))}
            </ol>
          )}
        </section>
        <aside className={styles.side} aria-label="About the case">
          <div className={styles.sideLabel}>
            <span className={styles.sideHeading}>Summary</span>
            <SavedText
              label="Summary"
              kind="area"
              placeholder="What happened, in a few sentences"
              value={data.summary}
              onSave={(summary) => change({ summary })}
            />
          </div>
          <ActionLinks label="Case actions">
            <Button variant="link" className={styles.touchLink} onClick={() => void toggleStatus()}>
              {open ? 'Mark as closed' : 'Reopen'}
            </Button>
            {data.canShare && (
              <a className={styles.textAction} href={api.caseDownloadUrl(caseId)} download>
                Download
              </a>
            )}
            <Button
              variant="linkDanger"
              className={styles.touchLink}
              onClick={() => {
                setDeleting(true);
              }}
            >
              <Icon icon={Trash2} size="sm" /> Delete case
            </Button>
          </ActionLinks>
          <Collapsible title="Share link" defaultOpen={data.shares.length > 0}>
            <SharePanel
              caseId={caseId}
              shares={data.shares}
              canShare={data.canShare}
              onShares={setShares}
            />
          </Collapsible>
        </aside>
      </div>
      {removing && (
        <ConfirmDialog
          title="Remove this clip?"
          confirmLabel="Remove clip"
          destructive
          onCancel={() => {
            setRemoving(null);
          }}
          onConfirm={() => {
            const clip = removing;
            setRemoving(null);
            void removeClip(clip);
          }}
        >
          The footage is no longer kept for this case, and the clip's note is dropped.
        </ConfirmDialog>
      )}
      {deleting && (
        <ConfirmDialog
          title="Delete this case?"
          confirmLabel="Delete case"
          destructive
          onCancel={() => {
            setDeleting(false);
          }}
          onConfirm={() => void deleteCase()}
        >
          The case, its notes and its share links are deleted, and the footage it kept is no longer
          kept.
        </ConfirmDialog>
      )}
    </div>
  );
}
