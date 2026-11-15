import { useEffect, useRef } from 'react';
import { ScanSearch } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { PHONE_QUERY } from '../../breakpoints';
import { Icon } from '../../components/Icon';
import { useMediaQuery } from '../../components/useMediaQuery';
import { CASES_FEATURE, useFeatureAccess } from '../../api/featureAccess';
import { usePermissions } from '../../api/permissions';
import type { StreamRole } from '../../api/types';
import { Button } from '../../components/Button';
import { AddToCaseDialog } from '../cases/AddToCaseDialog';
import { formatLength } from '../cases/caseText';
import { downloadNote, MAX_CLIP_MS, useClipDownload } from '../search/clipDownload';
import { aMenuIsOpen } from '../stageKeys';
import { overCap, useReplayEntry } from '../replay/replayEntry';
import { useNow } from '../useNow';
import type { ZoneClock } from '../zoneClock';
import type { ClipRange } from './rangeSelect';
import type { RangeSession } from './useRangeSelect';
import styles from './clipBar.module.css';

/** Keys that a focused field keeps for itself. */
const FIELDS = 'input, textarea, select, [contenteditable]:not([contenteditable="false"])';
/** A panel docked beside the view: its Escape and Enter are its own. */
const OWN_KEYS = '[data-own-keys]';
/** What Enter presses by itself: a button, a link, an option or an item of a menu. */
const PRESSED_BY_ENTER =
  'button, a[href], summary, [role="button"], [role="option"], [role="menuitem"], ' +
  '[role="menuitemradio"], [role="menuitemcheckbox"], [role="tab"], [role="switch"]';
/** A menu, a list or a panel open over the view: its Escape and Enter are its own. */
const POPUPS =
  '[role="menu"], [role="listbox"], [role="dialog"], [data-stage-menu]:not([data-hover])';

/** True when a menu, a list or a panel is open, or the key was pressed in one. */
function aPopupIsOpen(target: Element | null): boolean {
  if (target?.closest(POPUPS)) return true;
  if (aMenuIsOpen()) return true;
  return document.querySelector(POPUPS) !== null;
}

/**
 * The range's ends in words, on the server's clock: the times alone on today, the date before the
 * start on another day, and the date at both ends when the clip runs past midnight.
 */
export function rangeWords(
  range: ClipRange,
  clock: ZoneClock,
  nowMs: number,
): { from: string; to: string } {
  const startDay = clock.dateValue(range.startMs);
  const crosses = clock.dateValue(range.endMs) !== startDay;
  const today = startDay === clock.dateValue(nowMs);
  const dated = (ms: number) => `${clock.date(ms)}, ${clock.clock(ms)}`;
  // Across midnight both ends are dated; without the weekday, so that it fits a phone's row.
  const short = (ms: number) => `${clock.date(ms).replace(/^[^,]+, /, '')}, ${clock.clock(ms)}`;
  if (crosses) return { from: short(range.startMs), to: short(range.endMs) };
  return {
    from: today ? clock.clock(range.startMs) : dated(range.startMs),
    to: clock.clock(range.endMs),
  };
}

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
 * The commit bar of a clip range: the start, the end and the length of the clip, and Add to case
 * (the dialog, with the range filled in), Export video (the range as an MP4, at most 30 minutes:
 * HQ where it has footage, else LQ; Cancel abandons it) or Cancel. A handle stopped at a limit says so in a note
 * above it. On the desktop it lies over the picture above the control bar; stacked, in the
 * control bar's place: nothing moves when it appears. While it is shown, I and O set the start
 * and the end at the playhead, Enter adds the clip to a case, and Escape cancels; a menu or a
 * panel that is open keeps its own Escape and Enter.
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
  const range = session.range;
  const download = useClipDownload();
  const { has } = usePermissions();
  // Adding to a case needs the cases feature (permissions layer 1).
  const cases = useFeatureAccess(CASES_FEATURE);
  // Analysis replay: an administrator's, on this camera in Playback (`ReplayEntryContext`).
  const replay = useReplayEntry(cameraId);
  const { t } = useTranslation('core');
  const phone = useMediaQuery(PHONE_QUERY);
  /** Now, by the minute: whether the clip is today is all it is read for. */
  const now = useNow(60_000);
  const latest = useRef({ session, playheadMs });
  useEffect(() => {
    latest.current = { session, playheadMs };
  });

  // The keys of the range: before the view's own (the capture phase), whose Escape would close it.
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      const here = latest.current;
      if (event.defaultPrevented || event.isComposing) return;
      if (event.ctrlKey || event.altKey || event.metaKey) return;
      // The dialog has its own Escape and Enter.
      if (here.session.asking || document.querySelector('[aria-modal="true"]')) return;
      const target = event.target instanceof Element ? event.target : null;
      if (target?.closest(FIELDS)) return;
      // A panel docked beside the view (the camera's settings, an analysis replay) keeps its keys.
      if (target?.closest(OWN_KEYS)) return;
      const key = event.key;
      if (key === 'Escape') {
        // A menu or a panel open over the view closes first; the next Escape cancels the clip.
        if (aPopupIsOpen(target)) return;
        event.preventDefault();
        event.stopPropagation();
        here.session.cancel();
        return;
      }
      if (key === 'Enter') {
        if (target?.closest(PRESSED_BY_ENTER) || aPopupIsOpen(target)) return;
        event.preventDefault();
        here.session.ask();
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

  // The range is gone (Escape, or the clip was added): an export under way goes with it.
  const cancelExport = download.cancel;
  const gone = range === null;
  useEffect(() => {
    if (gone) cancelExport();
  }, [gone, cancelExport]);

  if (range === null) return null;
  const length = formatLength(range.endMs - range.startMs);
  const tooLong = range.endMs - range.startMs > MAX_CLIP_MS;
  const busy = download.state.kind === 'busy';
  const mayExport = has('playbackDownload') && !tooLong;
  const exportTitle = !has('playbackDownload')
    ? 'You may not download footage of this camera.'
    : tooLong
      ? 'An export is at most 30 minutes long. Add a longer clip to a case and download the case.'
      : 'Download the clip as MP4';
  const note = downloadNote(download.state) ?? session.note;
  const words = rangeWords(range, clock, now);
  const span = { fromMs: range.startMs, toMs: range.endMs };
  const replayTooLong = replay !== null && overCap(span, replay.maxSeconds);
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
          data-testid="clip-times"
          title={`${clock.full(range.startMs)} to ${clock.full(range.endMs)}`}
        >
          <time dateTime={new Date(range.startMs).toISOString()}>{words.from}</time>
          <span aria-hidden="true"> – </span>
          <span className="sr-only"> to </span>
          <time dateTime={new Date(range.endMs).toISOString()}>{words.to}</time>
        </p>
        <span className={styles.row}>
          <span className={styles.length} data-testid="clip-length">
            {length}
          </span>
          <span className={styles.actions}>
            <Button
              className={styles.action}
              onClick={() => {
                // Cancel abandons an export under way too.
                download.cancel();
                session.cancel();
              }}
            >
              Cancel
            </Button>
            {/* A disabled button gets no hover: the tooltip sits on its wrapper. */}
            <span className={styles.exportTip} title={exportTitle}>
              <Button
                className={styles.action}
                disabled={!mayExport}
                waiting={busy}
                onClick={() => {
                  download.start({ cameraId, fromMs: range.startMs, toMs: range.endMs });
                }}
              >
                Export video
              </Button>
            </span>
            {replay !== null && (
              // A disabled button gets no hover: the cap's words sit on its wrapper.
              <span
                className={styles.exportTip}
                title={
                  replayTooLong
                    ? t('analysisReplay.refusal.replayTooLong', { seconds: replay.maxSeconds })
                    : t('analysisReplay.entry.about')
                }
              >
                {/* On a phone the row has no room for its words: the icon, named by them. */}
                <Button
                  className={phone ? undefined : styles.action}
                  icon={phone}
                  aria-label={phone ? t('analysisReplay.entry.action') : undefined}
                  disabled={replayTooLong}
                  aria-description={
                    replayTooLong
                      ? t('analysisReplay.refusal.replayTooLong', { seconds: replay.maxSeconds })
                      : undefined
                  }
                  onClick={() => {
                    replay.open(span);
                  }}
                >
                  {phone ? <Icon icon={ScanSearch} /> : t('analysisReplay.entry.action')}
                </Button>
              </span>
            )}
            {cases.canView && (
              <Button className={styles.action} variant="primary" onClick={session.ask}>
                Add to case
              </Button>
            )}
          </span>
        </span>
        {/* Above the bar, so that the bar keeps its size whatever it says. */}
        <span
          className={styles.note}
          aria-live="polite"
          data-testid="clip-note"
          data-empty={note === null ? '' : undefined}
        >
          {note}
        </span>
      </div>
      {session.asking && (
        <AddToCaseDialog
          cameraId={cameraId}
          cameraName={cameraName}
          playheadMs={range.startMs}
          range={range}
          stream={stream}
          onClose={session.stopAsking}
          onAdded={(added) => {
            onAdded(added);
            session.done();
          }}
        />
      )}
    </>
  );
}
