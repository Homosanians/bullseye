import { Cctv, Download, Film, LayoutGrid, List, LoaderCircle, Trash2, X } from 'lucide-react';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import { CASES_FEATURE, useFeatureAccess } from '../../api/featureAccess';
import { usePermissions } from '../../api/permissions';
import type {
  Case,
  CaseClip,
  Device,
  DeviceStream,
  ShareLinkModel,
  StreamRole,
} from '../../api/types';
import { ActionLinks, StatusText } from '../../components/ActionLinks';
import { Badge } from '../../components/Badge';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { Collapsible } from '../../components/Collapsible';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { EmptyState } from '../../components/EmptyState';
import { Icon } from '../../components/Icon';
import { InfoTip } from '../../components/InfoTip';
import { SegmentedControl } from '../../components/SegmentedControl';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { Status } from '../../components/Status';
import { navigate } from '../../navigation';
import { StillImage } from '../../search/StillImage';
import { useEventStill } from '../../search/useStill';
import { formatClock } from '../../time/boxTime';
import { AREAS, areaHref } from '../areas';
import { describeError } from '../errors';
import { LoadFailure } from '../../components/LoadFailure';
import { ErrorAlert } from '../ErrorAlert';
import { downloadNote, MAX_CLIP_MS, useClipDownload } from '../search/clipDownload';
import { ClipPlayer } from '../search/QuickPlayer';
import { CLOSED_LINE, formatMoment, formatSpan, KEPT_LINE } from './caseText';
import {
  chooseQuality,
  qualityWords,
  useClipKept,
  type Kept,
  type QualityChoice,
} from './clipQualities';
import addToCaseStyles from './addToCase.module.css';
import styles from './cases.module.css';
import { SavedText } from './SavedText';
import { SharePanel } from './SharePanel';

const NO_STREAMS: readonly DeviceStream[] = [];

/** The camera's streams the recorder still has footage of for a clip: the player offers no other. */
function keptStreams(streams: readonly DeviceStream[], kept: Kept | null): readonly DeviceStream[] {
  if (kept === null) return streams;
  // Nothing kept at all: no HQ is offered either.
  const offered: StreamRole[] =
    kept.main === 0 && kept.sub === 0
      ? ['sub']
      : (['main', 'sub'] as const).filter((role) => kept[role] > 0);
  const left = streams.filter((stream) => offered.includes(stream.role));
  return left.length === 0 ? streams : left;
}

/** Over 30 minutes, a clip is downloaded with the case. */
function clipTooLong(clip: CaseClip): boolean {
  return Date.parse(clip.end) - Date.parse(clip.start) > MAX_CLIP_MS;
}

/** How a case's clips are shown: a line of rows, or a grid of cards. */
export type ClipsView = 'list' | 'grid';

const VIEW_KEY = 'bullseye.cases.view';

/** The view this browser chose last, the list at first. Storage may be missing or full. */
function readView(): ClipsView {
  try {
    return window.localStorage.getItem(VIEW_KEY) === 'grid' ? 'grid' : 'list';
  } catch {
    return 'list';
  }
}

function writeView(view: ClipsView): void {
  try {
    window.localStorage.setItem(VIEW_KEY, view);
  } catch {
    // Not remembered; it still holds for this visit.
  }
}

/**
 * The clip's picture, as Events shows an event's: the box's still of the clip, with its time chip.
 * A click plays the clip; the row's Play button is the same action for the keyboard and a screen
 * reader, so the picture is not a second stop.
 */
function ClipPicture({ clip, onPlay }: { clip: CaseClip; onPlay: (clip: CaseClip) => void }) {
  const still = useEventStill({ cameraId: clip.cameraId, start: clip.start, end: clip.end });
  return (
    <button
      type="button"
      className={styles.clipPicture}
      tabIndex={-1}
      aria-hidden="true"
      data-clip-picture=""
      // A click takes no focus: the player hands it back to the row's Play, never to this hidden button.
      onMouseDown={(event) => {
        event.preventDefault();
      }}
      onClick={() => {
        onPlay(clip);
      }}
    >
      <StillImage
        cameraName={clip.cameraName}
        time={formatClock(Date.parse(clip.start), { seconds: true })}
        still={still}
      />
    </button>
  );
}

export function ClipRow({
  clip,
  view,
  choice,
  mayDownload,
  editable,
  downloading,
  onPlay,
  onDownload,
  onNote,
  onRemove,
}: {
  clip: CaseClip;
  /** A row on the case's line, or a card of the grid. */
  view: ClipsView;
  /**
   * The quality kept of the clip's span: its own where it covers it, else the one that does; a
   * null stream when the recorder kept none of it.
   */
  choice: QualityChoice;
  /** The user may download footage (the Playback download permission). */
  mayDownload: boolean;
  /** The user manages cases: the note is edited and the clip can be removed (permissions layer 1). */
  editable: boolean;
  /** This clip's download is being prepared. */
  downloading: boolean;
  onPlay: (clip: CaseClip) => void;
  onDownload: (clip: CaseClip) => void;
  onNote: (clip: CaseClip, note: string) => Promise<void>;
  onRemove: (clip: CaseClip) => void;
}) {
  const { t } = useTranslation();
  const { stream, reason } = choice;
  const qualityBadge = stream === 'main' ? t('cases.qualityHigh') : t('cases.qualityStandard');
  const named = `the clip from ${clip.cameraName} at ${formatMoment(clip.start)}`;
  const tooLong = clipTooLong(clip);
  const downloadTitle = !mayDownload
    ? 'You may not download footage.'
    : tooLong
      ? 'A clip over 30 minutes is downloaded with the case: use Download beside the summary.'
      : 'Download this clip as MP4';
  return (
    <li className={view === 'grid' ? styles.clipCard : styles.clip}>
      {view === 'list' && <span className={styles.clipDot} aria-hidden="true" />}
      <ClipPicture clip={clip} onPlay={onPlay} />
      <div className={styles.clipBody}>
        <div className={styles.clipHead}>
          {/* When on the first line; how long, which camera and the quality kept on one muted line
              under it, so nothing floats between the date and the actions at any width
              (the header looked crooked). */}
          <div className={styles.clipTime}>
            <time dateTime={clip.start}>{formatMoment(clip.start)}</time>
            <span className={styles.clipMeta} data-clip-meta="">
              <span>{formatSpan(clip.start, clip.end)}</span>
              <span className={styles.clipCamera}>
                <Icon icon={Cctv} size="sm" />
                <span className={styles.clipCameraName} title={clip.cameraName}>
                  {clip.cameraName}
                </span>
              </span>
              {stream !== null && (
                <Badge variant="subtle" className={styles.qualityBadge}>
                  {qualityBadge}
                  {/* Retention took the clip's own quality: the badge itself says what is left, on
                      hover, focus or a tap, never a line of its own under the actions
                      (it repeated the badge and pushed the note down). */}
                  {reason !== 'own' && (
                    <InfoTip area about={t('cases.qualityAbout')} buttonLabel={qualityBadge}>
                      {qualityWords(t, stream, reason === 'partial' ? 'clipWhole' : 'clipOnly')}
                    </InfoTip>
                  )}
                </Badge>
              )}
            </span>
          </div>
          {/* One group: where the date and the actions do not fit on one row, the actions go under it together. */}
          <div className={styles.clipActions}>
            <button
              type="button"
              className={styles.clipPlay}
              aria-label={`Play ${named}`}
              title="Play the clip here"
              onClick={() => {
                onPlay(clip);
              }}
            >
              Play
            </button>
            {/* A disabled button gets no hover: the tooltip sits on its wrapper. */}
            <span className={styles.clipTip} title={downloadTitle}>
              <button
                type="button"
                className={styles.iconButton}
                aria-label={`Download ${named}`}
                aria-busy={downloading || undefined}
                disabled={!mayDownload || tooLong}
                onClick={() => {
                  onDownload(clip);
                }}
              >
                <Icon
                  icon={downloading ? LoaderCircle : Download}
                  className={downloading ? styles.spinning : undefined}
                />
              </button>
            </span>
            {editable && (
              <button
                type="button"
                className={styles.iconButton}
                aria-label={`Remove ${named}`}
                title="Remove from the case"
                onClick={() => {
                  onRemove(clip);
                }}
              >
                <Icon icon={X} />
              </button>
            )}
          </div>
        </div>
        {editable ? (
          <SavedText
            label={`Note for the clip from ${clip.cameraName} at ${formatMoment(clip.start)}`}
            placeholder="Describe what this clip shows"
            value={clip.note}
            onSave={(note) => onNote(clip, note)}
          />
        ) : (
          clip.note !== '' && <p className={styles.readText}>{clip.note}</p>
        )}
      </div>
    </li>
  );
}

const WHOLE_CASE = 'case';

const keyOf = (asked: CaseClip | typeof WHOLE_CASE) => (asked === WHOLE_CASE ? asked : asked.id);

/** Why the server refused, for the question's button, and the whole sentence, for the page. */
interface Refusal {
  reason: string;
  words: string;
  /** Its mark is on the button; the mark ends by itself, the words stay. */
  marked: boolean;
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
  const [failure, setFailure] = useState<{ error: unknown } | null>(null);
  const [attempt, setAttempt] = useState(0);
  const [problem, setProblem] = useState<string | null>(null);
  const [infoShown, setInfoShown] = useState(true);
  /** The one question that is open: about a clip, by the clip it was asked for, or the whole case. */
  const [question, setQuestion] = useState<CaseClip | typeof WHOLE_CASE | null>(null);
  /** What was confirmed and is not answered yet: clips by id, and the case. Each has its own. */
  const [running, setRunning] = useState<ReadonlySet<string>>(new Set());
  /** What the server refused, until it is confirmed again. */
  const [refusals, setRefusals] = useState<Readonly<Record<string, Refusal>>>({});
  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);
  /** The clip played in place, by id; null: none. */
  const [playing, setPlaying] = useState<string | null>(null);
  const [downloadingId, setDownloadingId] = useState<string | null>(null);
  const [devices, setDevices] = useState<Device[]>([]);
  const download = useClipDownload();
  const { has } = usePermissions();
  const { t } = useTranslation();
  const cases = useFeatureAccess(CASES_FEATURE);
  const [chosenView, setChosenView] = useState<ClipsView>(readView);
  // A phone shows the list: the grid is a wider screen's, as on Events.
  const phone = useMediaQuery(PHONE_QUERY);
  const view: ClipsView = phone ? 'list' : chosenView;
  // The qualities the recorder still has of each clip's span (retention by space keeps HQ less).
  const keptOfClip = useClipKept(api, data?.clips ?? null);
  const choiceOf = (clip: CaseClip) => chooseQuality(clip.stream, keptOfClip(clip));

  // The cameras' streams, for the player's qualities and frame step; without them it plays what there is.
  useEffect(() => {
    let alive = true;
    api.listDevices().then(
      (found) => {
        if (alive) setDevices(found);
      },
      () => undefined,
    );
    return () => {
      alive = false;
    };
  }, [api]);

  useEffect(() => {
    let alive = true;
    api.getCase(caseId).then(
      (found) => {
        if (alive) setData(found);
      },
      (error: unknown) => {
        if (!alive) return;
        if (error instanceof ApiError && error.status === 404) setMissing(true);
        else setFailure({ error });
      },
    );
    return () => {
      alive = false;
    };
  }, [api, caseId, attempt]);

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
        <LoadFailure
          error={failure.error}
          onRetry={() => {
            setFailure(null);
            setAttempt((count) => count + 1);
          }}
        >
          <p role="alert" className={`${styles.message} ${styles.messageError}`}>
            The case could not be opened. {describeError(failure.error).title}.
          </p>
        </LoadFailure>
      </div>
    );
  }
  if (data === null) {
    return (
      // Nothing while the case is read (README rule 24).
      <div className={styles.page} aria-busy="true" />
    );
  }

  const open = data.status === 'open';
  const playedAt = data.clips.findIndex((clip) => clip.id === playing);
  const played = playedAt < 0 ? undefined : data.clips[playedAt];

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

  /**
   * Runs what a question confirmed. Its answer may come after the question was cancelled and another
   * one opened: it then leaves that one alone, and a refusal is said on the page once no question is
   * open.
   */
  async function run(
    asked: CaseClip | typeof WHOLE_CASE,
    action: () => Promise<void>,
    words: (reason: string) => string,
  ) {
    const key = keyOf(asked);
    const own = (now: CaseClip | typeof WHOLE_CASE | null) => now !== null && keyOf(now) === key;
    setProblem(null);
    setRefusals((was) => Object.fromEntries(Object.entries(was).filter(([each]) => each !== key)));
    setRunning((was) => new Set([...was, key]));
    try {
      await action();
      setQuestion((now) => (own(now) ? null : now));
    } catch (error) {
      const { title, detail } = describeError(error);
      const reason = detail ? `${title}. ${detail}` : title;
      setRefusals((was) => ({ ...was, [key]: { reason, words: words(reason), marked: true } }));
      // Cancelled while it ran: the question comes back with the reason, where no other is open.
      setQuestion((now) => now ?? asked);
    } finally {
      setRunning((was) => new Set([...was].filter((each) => each !== key)));
    }
  }

  const removeClip = (clip: CaseClip) =>
    run(
      clip,
      async () => {
        await api.removeClip(caseId, clip.id);
        setData((was) =>
          was === null ? was : { ...was, clips: was.clips.filter((each) => each.id !== clip.id) },
        );
      },
      (reason) =>
        t('cases.clipNotRemoved', {
          camera: clip.cameraName,
          time: formatMoment(clip.start),
          reason,
        }),
    );

  const deleteCase = () =>
    run(
      WHOLE_CASE,
      async () => {
        await api.deleteCase(caseId);
        // Only from the case itself: whoever went on to another page stays there.
        if (mounted.current) navigate('#/cases');
      },
      (reason) => t('cases.notDeleted', { reason }),
    );

  const asked = question === null ? null : keyOf(question);
  const refusal = asked === null ? undefined : refusals[asked];
  const busy = asked !== null && running.has(asked);
  const saveFailure =
    asked !== null && refusal?.marked === true
      ? {
          reason: refusal.reason,
          onEnd: () => {
            setRefusals((was) => ({ ...was, [asked]: { ...refusal, marked: false } }));
          },
        }
      : null;
  const cancel = () => {
    setQuestion(null);
  };
  const said = (
    <Status as="span" className="sr-only">
      {refusal?.words ?? null}
    </Status>
  );
  // Behind a question nobody reads it: a refusal is said on the page once the question is gone.
  const refused = question === null ? Object.values(refusals).map((each) => each.words) : [];

  const setShares = (next: (was: ShareLinkModel[]) => ShareLinkModel[]) => {
    setData((was) => (was === null ? was : { ...was, shares: next(was.shares) }));
  };

  // Permissions layer 1: a case a user reaches is theirs to change and delete (their own, or every
  // case at Manage). The box says so; read-only is for a case shared to view only (layer 2).
  const editable = data.canEdit ?? cases.canView;
  const deletable = data.canDelete ?? editable;

  return (
    <div className={styles.page}>
      <p className={styles.back}>
        <a href="#/cases">Cases</a>
      </p>
      <div className={styles.titleRow}>
        {editable ? (
          <SavedText
            label="Case title"
            kind="line"
            required
            maxLength={200}
            className={styles.titleInput}
            value={data.title}
            onSave={(title) => change({ title })}
          />
        ) : (
          <h2 className={styles.titleText}>{data.title}</h2>
        )}
        <StatusText tone={open ? 'success' : 'muted'}>{open ? 'Open' : 'Closed'}</StatusText>
      </div>
      {infoShown && (
        <div className={styles.info}>
          <Callout tone="info">{open ? KEPT_LINE : CLOSED_LINE}</Callout>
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
      <ErrorAlert className={addToCaseStyles.alert}>
        {problem ?? (refused.length === 0 ? null : refused.join(' '))}
      </ErrorAlert>
      <div className={styles.columns}>
        <section className={styles.clips} aria-label="Clips">
          {data.clips.length === 0 ? (
            // A clip is added from a camera in Recordings, with Add to case.
            <EmptyState
              icon={Film}
              action={{
                label: `Open ${AREAS.find((area) => area.id === 'timeline')?.label ?? 'Recordings'}`,
                onClick: () => {
                  navigate(areaHref('timeline'));
                },
              }}
            >
              No clips yet
            </EmptyState>
          ) : (
            <>
              {!phone && (
                <div className={styles.clipsHeader}>
                  <SegmentedControl
                    label={t('cases.viewLabel')}
                    options={[
                      {
                        value: 'grid',
                        label: <Icon icon={LayoutGrid} />,
                        ariaLabel: t('cases.viewGrid'),
                      },
                      {
                        value: 'list',
                        label: <Icon icon={List} />,
                        ariaLabel: t('cases.viewList'),
                      },
                    ]}
                    value={chosenView}
                    onChange={(next) => {
                      setChosenView(next);
                      writeView(next);
                    }}
                  />
                </div>
              )}
              <ol className={view === 'grid' ? styles.clipGrid : styles.clipList} data-view={view}>
                {data.clips.map((clip) => (
                  <ClipRow
                    key={clip.id}
                    clip={clip}
                    view={view}
                    choice={choiceOf(clip)}
                    mayDownload={has('playbackDownload')}
                    editable={editable}
                    downloading={download.state.kind === 'busy' && downloadingId === clip.id}
                    onPlay={(each) => {
                      setPlaying(each.id);
                    }}
                    onDownload={(each) => {
                      if (download.state.kind === 'busy') return;
                      setDownloadingId(each.id);
                      download.start({
                        cameraId: each.cameraId,
                        fromMs: Date.parse(each.start),
                        toMs: Date.parse(each.end),
                        stream: choiceOf(each).stream ?? each.stream,
                      });
                    }}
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
                      setQuestion(each);
                    }}
                  />
                ))}
              </ol>
            </>
          )}
          <Status className={styles.message}>{downloadNote(download.state)}</Status>
        </section>
        <aside className={styles.side} aria-label="About the case">
          {/* A reader sees the summary when there is one; there is nothing to write it with. */}
          {(editable || data.summary !== '') && (
            <div className={styles.sideLabel}>
              <span className={styles.sideHeading}>Summary</span>
              {editable ? (
                <SavedText
                  label="Summary"
                  kind="area"
                  placeholder="What happened, in a few sentences"
                  value={data.summary}
                  onSave={(summary) => change({ summary })}
                />
              ) : (
                <p className={styles.readText}>{data.summary}</p>
              )}
            </div>
          )}
          {(editable || data.canShare || deletable) && (
            <ActionLinks label="Case actions">
              {editable && (
                <Button
                  variant="link"
                  className={styles.touchLink}
                  onClick={() => void toggleStatus()}
                >
                  {open ? 'Mark as closed' : 'Reopen'}
                </Button>
              )}
              {data.canShare && (
                <a className={styles.textAction} href={api.caseDownloadUrl(caseId)} download>
                  Download
                </a>
              )}
              {deletable && (
                <Button
                  variant="linkDanger"
                  className={styles.touchLink}
                  onClick={() => {
                    setQuestion(WHOLE_CASE);
                  }}
                >
                  <Icon icon={Trash2} size="sm" /> Delete case
                </Button>
              )}
            </ActionLinks>
          )}
          {editable && (
            <Collapsible title="Share link" defaultOpen={data.shares.length > 0}>
              <SharePanel
                caseId={caseId}
                shares={data.shares}
                canShare={data.canShare}
                onShares={setShares}
              />
            </Collapsible>
          )}
        </aside>
      </div>
      {played !== undefined && (
        <ClipPlayer
          playerKey={played.id}
          title={played.cameraName}
          facts={<span>{formatSpan(played.start, played.end)}</span>}
          cameraId={played.cameraId}
          streams={keptStreams(
            devices.find((device) => device.id === played.cameraId)?.streams ?? NO_STREAMS,
            keptOfClip(played),
          )}
          window={{ fromMs: Date.parse(played.start), toMs: Date.parse(played.end), span: null }}
          access="play"
          downloadStream={choiceOf(played).stream ?? played.stream}
          eventId={played.eventId ?? null}
          opensEvent
          addsToCaseOnPhone={false}
          tooLongWords="A clip over 30 minutes is downloaded with the case: use the case's Download."
          neighbours={{
            noun: 'clip',
            onPrevious:
              playedAt > 0
                ? () => {
                    setPlaying(data.clips[playedAt - 1]?.id ?? null);
                  }
                : null,
            onNext:
              playedAt < data.clips.length - 1
                ? () => {
                    setPlaying(data.clips[playedAt + 1]?.id ?? null);
                  }
                : null,
          }}
          onClose={() => {
            setPlaying(null);
          }}
        />
      )}
      {question !== null && question !== WHOLE_CASE && (
        <ConfirmDialog
          title="Remove this clip?"
          confirmLabel="Remove clip"
          destructive
          busy={busy}
          saveFailure={saveFailure}
          onCancel={cancel}
          onConfirm={() => void removeClip(question)}
        >
          {open
            ? "The footage is no longer kept for this case, and the clip's note is dropped."
            : "The clip's note is dropped."}
          {said}
        </ConfirmDialog>
      )}
      {question === WHOLE_CASE && (
        <ConfirmDialog
          title="Delete this case?"
          confirmLabel="Delete case"
          destructive
          busy={busy}
          saveFailure={saveFailure}
          onCancel={cancel}
          onConfirm={() => void deleteCase()}
        >
          {open
            ? 'The case, its notes and its share links are deleted, and the footage it kept is no longer kept.'
            : 'The case, its notes and its share links are deleted.'}
          {said}
        </ConfirmDialog>
      )}
    </div>
  );
}
