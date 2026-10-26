import { useEffect, useRef, useState } from 'react';
import type { StreamRole } from '../../api/types';
import { Button } from '../../components/Button';
import { AddToCaseDialog } from '../cases/AddToCaseDialog';
import type { ZoneClock } from '../zoneClock';
import { durationText } from './rangeSelect';
import type { RangeSession } from './useRangeSelect';
import styles from './clipBar.module.css';

/** Keys that a focused field, or a button for Enter, keeps for itself. */
const FIELDS = 'input, textarea, select, [contenteditable]:not([contenteditable="false"])';

export interface ClipBarProps {
  session: RangeSession;
  clock: ZoneClock;
  cameraId: string;
  cameraName: string;
  stream: StreamRole;
  /** The picture's time, for I and O. */
  playheadMs: () => number | null;
  /** The clip is in a case: the toast says so (the bar is gone by then). */
  onAdded: (added: { caseId: string; title: string }) => void;
}

/**
 * The commit bar of a clip range: the start, the end and the length of the clip, a note when a
 * handle stopped at a limit, and Add to case (the dialog, with the range filled in) or Cancel.
 * It lies over the picture, above the control bar, so that nothing moves when it appears. While
 * it is shown, I and O set the start and the end at the playhead, Enter adds the clip to a case,
 * and Escape cancels.
 *
 * There is no export of a single clip on the server yet, so there is no Download: a clip is
 * downloaded from its case.
 */
export function ClipBar({
  session,
  clock,
  cameraId,
  cameraName,
  stream,
  playheadMs,
  onAdded,
}: ClipBarProps) {
  const [asking, setAsking] = useState(false);
  const range = session.range;
  const latest = useRef({ session, playheadMs, asking });
  useEffect(() => {
    latest.current = { session, playheadMs, asking };
  });

  // The keys of the range: before the view's own (the capture phase), whose Escape would close it.
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      const here = latest.current;
      if (event.defaultPrevented || event.isComposing) return;
      if (event.ctrlKey || event.altKey || event.metaKey) return;
      // The dialog has its own Escape and Enter.
      if (here.asking || document.querySelector('[aria-modal="true"]')) return;
      const target = event.target instanceof Element ? event.target : null;
      if (target?.closest(FIELDS)) return;
      const key = event.key;
      if (key === 'Escape') {
        event.preventDefault();
        event.stopPropagation();
        here.session.cancel();
        return;
      }
      if (key === 'Enter') {
        if (target?.closest('button, a[href], [role="button"], [role="option"]')) return;
        event.preventDefault();
        setAsking(true);
        return;
      }
      if (event.shiftKey) return;
      const at = here.playheadMs();
      if (at === null) return;
      if (key === 'i' || key === 'I') {
        event.preventDefault();
        here.session.startHere(at);
      } else if (key === 'o' || key === 'O') {
        event.preventDefault();
        here.session.endHere(at);
      }
    };
    document.addEventListener('keydown', onKey, true);
    return () => {
      document.removeEventListener('keydown', onKey, true);
    };
  }, []);

  if (range === null) return null;
  const length = durationText(range.endMs - range.startMs);
  return (
    <>
      <div
        className={styles.bar}
        role="group"
        aria-label="Clip"
        data-testid="clip-bar"
        data-overlay=""
        // A press on the bar is not a tap on the picture behind it.
        onPointerDown={(event) => {
          event.stopPropagation();
        }}
      >
        <p
          className={styles.times}
          title={`${clock.full(range.startMs)} to ${clock.full(range.endMs)}`}
        >
          <time dateTime={new Date(range.startMs).toISOString()}>{clock.clock(range.startMs)}</time>
          <span aria-hidden="true"> – </span>
          <span className="sr-only"> to </span>
          <time dateTime={new Date(range.endMs).toISOString()}>{clock.clock(range.endMs)}</time>
          <span className={styles.length} data-testid="clip-length">
            {length}
          </span>
        </p>
        <span className={styles.note} aria-live="polite" data-testid="clip-note">
          {session.note}
        </span>
        <span className={styles.actions}>
          <Button className={styles.action} onClick={session.cancel}>
            Cancel
          </Button>
          <Button
            className={styles.action}
            variant="primary"
            onClick={() => {
              setAsking(true);
            }}
          >
            Add to case
          </Button>
        </span>
      </div>
      {asking && (
        <AddToCaseDialog
          cameraId={cameraId}
          cameraName={cameraName}
          playheadMs={range.startMs}
          range={range}
          stream={stream}
          onClose={() => {
            setAsking(false);
          }}
          onAdded={(added) => {
            setAsking(false);
            onAdded(added);
            session.done();
          }}
        />
      )}
    </>
  );
}
