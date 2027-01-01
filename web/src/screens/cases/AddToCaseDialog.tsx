import { FolderPlus } from 'lucide-react';
import { useEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { CASES_FEATURE, useFeatureAccess } from '../../api/featureAccess';
import { usePermissions } from '../../api/permissions';
import type { CaseSummary, StreamRole } from '../../api/types';
import { Button } from '../../components/Button';
import { Icon } from '../../components/Icon';
import { Modal, ModalActions } from '../../components/Modal';
import { SavingFields } from '../../components/SavingFields';
import { Select } from '../../components/Select';
import { Toast, ToastRow } from '../../components/Toast';
import { TextInput } from '../../components/TextInput';
import { describeError } from '../errors';
import { ErrorAlert } from '../ErrorAlert';
import { fromZoneInput, KEPT_LINE, refusalOf, toZoneInput, type FieldName } from './caseText';
import { useZoneClock } from '../useZoneClock';
import { browserZone } from '../zoneClock';
import { AROUND_MS, type ClipRange } from '../timeline/rangeSelect';
import addToCaseStyles from './addToCase.module.css';
import { chooseQuality, qualityWords, readKept, type Kept } from './clipQualities';

const NEW_CASE = 'new';

/** How long an edit of the times waits before the recorder is asked what it kept of them. */
const COVERAGE_WAIT_MS = 400;

/** What the recorder kept of one span; `found` null when it did not say. */
interface KeptSpan {
  fromMs: number;
  toMs: number;
  found: Kept | null;
}
const TOAST_MS = 8000;

export interface AddToCaseDialogProps {
  cameraId: string;
  cameraName: string;
  /** The playhead, in UTC ms. */
  playheadMs: number;
  /** The clip range chosen on the time scale; without it, 30 s each side of the playhead. */
  range?: ClipRange;
  /** The stream the view plays: `main` is HQ, `sub` LQ. */
  stream: StreamRole;
  /** The event the clip is of (an event's player): the case keeps it, so its player can open it. */
  eventId?: string;
  onClose: () => void;
  /** The clip is in the case. */
  onAdded: (added: { caseId: string; title: string }) => void;
}

/**
 * Adds a clip of the one-camera view to a case: the span around the playhead (editable), the
 * stream in view, an open case or a new one, and a note. A refusal of the server is said under
 * the field it is about. If the case was made and the clip then refused, the case is kept and
 * chosen, so that a second try does not make another.
 */
export function AddToCaseDialog({
  cameraId,
  cameraName,
  playheadMs,
  range,
  stream,
  eventId,
  onClose,
  onAdded,
}: AddToCaseDialogProps) {
  const api = useApi();
  const { t } = useTranslation();
  const [open, setOpen] = useState<CaseSummary[] | null>(null);
  const [loadFailure, setLoadFailure] = useState<string | null>(null);
  const [caseId, setCaseId] = useState<string>(NEW_CASE);
  const [title, setTitle] = useState('');
  // The times are on the server's clock, as the scale and the commit bar write them. The clock is
  // kept as the dialog opened: the fields mean what they meant when they were filled.
  const zoneClock = useZoneClock();
  const [clock] = useState(() => zoneClock);
  const [start, setStart] = useState(() =>
    toZoneInput(range?.startMs ?? playheadMs - AROUND_MS, clock),
  );
  const [end, setEnd] = useState(() => toZoneInput(range?.endMs ?? playheadMs + AROUND_MS, clock));
  const [note, setNote] = useState('');
  const [errors, setErrors] = useState<Partial<Record<FieldName, string>>>({});
  const [failure, setFailure] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  // The qualities the recorder still has of the span in the fields: retention by space keeps HQ
  // fewer days than LQ, so a span seen in HQ may have only LQ left, and the clip takes that.
  const spanFromMs = fromZoneInput(start, clock);
  const spanToMs = fromZoneInput(end, clock);
  const [kept, setKept] = useState<KeptSpan | null>(null);
  // The span as the dialog opened is asked at once; an edit waits until the typing stops.
  const edited = useRef(false);
  useEffect(() => {
    if (Number.isNaN(spanFromMs) || Number.isNaN(spanToMs) || spanToMs <= spanFromMs) return;
    const controller = new AbortController();
    const ask = () => {
      void readKept(api, cameraId, spanFromMs, spanToMs, controller.signal).then((found) => {
        if (!controller.signal.aborted) setKept({ fromMs: spanFromMs, toMs: spanToMs, found });
      });
    };
    const timer = edited.current ? setTimeout(ask, COVERAGE_WAIT_MS) : undefined;
    if (!edited.current) ask();
    edited.current = true;
    return () => {
      clearTimeout(timer);
      controller.abort();
    };
  }, [api, cameraId, spanFromMs, spanToMs]);
  const keptNow =
    kept !== null && kept.fromMs === spanFromMs && kept.toMs === spanToMs ? kept.found : null;
  const shown = chooseQuality(stream, keptNow);
  const shownStream = shown.stream ?? stream;

  useEffect(() => {
    let alive = true;
    api.listCases().then(
      (all) => {
        if (!alive) return;
        const mine = all.filter((each) => each.status === 'open');
        setOpen(mine);
        const first = mine[0];
        if (first) setCaseId(first.id);
      },
      (error: unknown) => {
        if (!alive) return;
        setLoadFailure(describeError(error).title);
        setOpen([]);
      },
    );
    return () => {
      alive = false;
    };
  }, [api]);

  async function add() {
    const startMs = fromZoneInput(start, clock);
    const endMs = fromZoneInput(end, clock);
    const found: Partial<Record<FieldName, string>> = {};
    if (Number.isNaN(startMs)) found.start = 'Enter the start of the clip.';
    if (Number.isNaN(endMs)) found.end = 'Enter the end of the clip.';
    if (!Number.isNaN(startMs) && !Number.isNaN(endMs) && endMs <= startMs) {
      found.end = 'The end must be after the start.';
    }
    if (caseId === NEW_CASE && title.trim() === '') found.title = 'Name the new case.';
    setErrors(found);
    setFailure(null);
    if (Object.keys(found).length > 0) return;

    setBusy(true);
    let target = caseId;
    let targetTitle = open?.find((each) => each.id === caseId)?.title ?? '';
    try {
      if (caseId === NEW_CASE) {
        const made = await api.createCase(title.trim());
        target = made.id;
        targetTitle = made.title;
        // Kept from here on: a refused clip must not make a second case on the next try.
        setOpen((was) => [
          ...(was ?? []),
          {
            id: made.id,
            title: made.title,
            status: 'open',
            clipCount: 0,
            cameraIds: [],
            ownerName: made.ownerName,
            updatedAt: made.updatedAt,
          },
        ]);
        setCaseId(made.id);
      }
      // The quality kept of the very span added; asked again if the fields moved since.
      const found = keptNow ?? (await readKept(api, cameraId, startMs, endMs));
      await api.addClip(target, {
        cameraId,
        stream: chooseQuality(stream, found).stream ?? stream,
        start: new Date(startMs).toISOString(),
        end: new Date(endMs).toISOString(),
        ...(note.trim() === '' ? {} : { note: note.trim() }),
        ...(eventId === undefined ? {} : { eventId }),
      });
      onAdded({ caseId: target, title: targetTitle });
    } catch (error) {
      const refusal = refusalOf(error);
      setErrors(refusal.fields);
      setFailure(refusal.other === null ? null : describeError(refusal.other).title);
      setBusy(false);
    }
  }

  const options = [
    ...(open ?? []).map((each) => ({ value: each.id, label: each.title })),
    { value: NEW_CASE, label: 'New case…' },
  ];

  return (
    <Modal title="Add to case" onClose={onClose}>
      <form
        className={addToCaseStyles.addForm}
        aria-label="Add to case"
        onSubmit={(event) => {
          event.preventDefault();
          void add();
        }}
      >
        <p className={addToCaseStyles.hint}>
          {cameraName}, {shownStream === 'main' ? 'HQ' : 'LQ'}.{' '}
          {shown.reason !== 'own' &&
            `${qualityWords(t, shownStream, shown.reason === 'partial' ? 'spanWhole' : 'spanOnly')} `}
          {KEPT_LINE}
        </p>
        <SavingFields busy={busy}>
          <div className={addToCaseStyles.timesRow}>
            <TextInput
              label="Start"
              type="datetime-local"
              step={1}
              value={start}
              error={errors.start}
              onChange={(event) => {
                setStart(event.target.value);
              }}
            />
            <TextInput
              label="End"
              type="datetime-local"
              step={1}
              value={end}
              error={errors.end}
              onChange={(event) => {
                setEnd(event.target.value);
              }}
            />
          </div>
          {/* Said only where it is not this browser's own zone, which needs no saying. */}
          {clock.timeZone !== browserZone() && (
            <p className={addToCaseStyles.hint} data-testid="clip-zone">
              {`Times are the server’s: ${clock.timeZone} (${clock.zoneName(range?.startMs ?? playheadMs)}).`}
            </p>
          )}
          <div className={addToCaseStyles.field}>
            <Select
              label="Case"
              options={options}
              value={caseId}
              disabled={open === null}
              invalid={errors.case !== undefined}
              onChange={(event) => {
                setCaseId(event.target.value);
              }}
            />
            {errors.case && <p className={addToCaseStyles.fieldError}>{errors.case}</p>}
          </div>
          {caseId === NEW_CASE && (
            <TextInput
              label="Title of the new case"
              value={title}
              maxLength={200}
              error={errors.title}
              onChange={(event) => {
                setTitle(event.target.value);
              }}
            />
          )}
          <TextInput
            label="Note"
            value={note}
            placeholder="Describe what this clip shows"
            error={errors.note}
            onChange={(event) => {
              setNote(event.target.value);
            }}
          />
        </SavingFields>
        {loadFailure && <p className={addToCaseStyles.fieldError}>{loadFailure}</p>}
        <ErrorAlert className={addToCaseStyles.alert}>{failure}</ErrorAlert>
        <ModalActions>
          <Button block onClick={onClose}>
            Cancel
          </Button>
          <Button block variant="primary" type="submit" disabled={open === null} busy={busy}>
            Add
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}

export interface AddToCaseButtonProps {
  cameraId: string;
  cameraName: string;
  /** The playhead in UTC ms, or null while the picture has no time. */
  playheadMs: number | null;
  stream: StreamRole;
  /** The bar's own button class, so that the button is one of its slots. */
  className?: string;
  /**
   * The view selects clip ranges on its time scale: the button begins one (and its commit bar
   * opens the dialog), instead of opening the dialog around the playhead.
   */
  onSelect?: () => void;
  /** A span already chosen (an event's clip in the Events player): the dialog opens on it. */
  range?: ClipRange;
  /** The event the clip is of, kept with it in the case. */
  eventId?: string;
}

/** The toast after a clip was added, with a link to its case; in the page's corner. */
export function AddedToast({
  added,
  onDismiss,
}: {
  added: { caseId: string; title: string } | null;
  onDismiss: () => void;
}) {
  return createPortal(
    // Not a ToastRegion: that is role "status", and the page already has its one status region.
    <div aria-live="polite" data-toasts="" className={addToCaseStyles.toastCorner}>
      {added && (
        <Toast title={`Added to ${added.title}`} dismissAfterMs={TOAST_MS} onDismiss={onDismiss}>
          <ToastRow done>
            <a href={`#/cases/${encodeURIComponent(added.caseId)}`}>Open the case</a>
          </ToastRow>
        </Toast>
      )}
    </div>,
    document.body,
  );
}

/**
 * The "Add to case" button of the playback bar, with its dialog and the toast that follows. Shown
 * only to a user who may play back (the server refuses anyone else all the same). The button
 * always takes its place when shown, so the bar's other buttons never move.
 *
 * Playback stands in for `ManageCases` here: the web has no permission of that name. The server
 * enforces the real rule, including the per-camera one (a clip needs `ViewRecordings` on its camera).
 */
export function AddToCaseButton({
  cameraId,
  cameraName,
  playheadMs,
  stream,
  className,
  onSelect,
  range,
  eventId,
}: AddToCaseButtonProps) {
  const { has } = usePermissions();
  const cases = useFeatureAccess(CASES_FEATURE);
  const [asking, setAsking] = useState<number | null>(null);
  const [added, setAdded] = useState<{ caseId: string; title: string } | null>(null);
  // Adding a clip goes to one of the user's cases: the cases feature at view (permissions layer 1).
  if (!has('playback') || !cases.canView) return null;
  return (
    <>
      <button
        type="button"
        className={className}
        aria-label="Add to case"
        title="Add to case"
        disabled={playheadMs === null}
        onClick={() => {
          if (playheadMs === null) return;
          if (onSelect) onSelect();
          else setAsking(Math.round(playheadMs));
        }}
      >
        <Icon icon={FolderPlus} />
      </button>
      {asking !== null && (
        <AddToCaseDialog
          cameraId={cameraId}
          cameraName={cameraName}
          playheadMs={asking}
          {...(range === undefined ? {} : { range })}
          {...(eventId === undefined ? {} : { eventId })}
          stream={stream}
          onClose={() => {
            setAsking(null);
          }}
          onAdded={(result) => {
            setAsking(null);
            setAdded(result);
          }}
        />
      )}
      {!onSelect && (
        <AddedToast
          added={added}
          onDismiss={() => {
            setAdded(null);
          }}
        />
      )}
    </>
  );
}
