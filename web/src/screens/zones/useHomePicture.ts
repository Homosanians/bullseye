import { useCallback, useEffect, useRef, useState } from 'react';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import { PROBLEM_CAMERA_UNREACHABLE } from '../../api/types';
import type { StillResult } from '../../search/stills';
import { formatClock } from '../../time/boxTime';
import { describeError } from '../errors';
import { busyNotice, busyOf } from '../ptz/usePtz';

/** How often the picture is asked again while a picture recorded at home is awaited. */
export const HOME_POLL_MS = 3_000;

/**
 * Past one segment length, how long the wait can take: the segment open at the move may close with
 * its last keyframe from just before it, and the box then closes and indexes the next one.
 */
const HOME_MARGIN_S = 30;

export const HOME_NOT_YET = 'No picture recorded at home yet. Refresh in a minute.';
export const HOME_NONE = 'This camera has no home position, so the picture cannot be taken there.';
/** The same, for such a camera whose Return home after idle is 0: nothing counts it home after a move. */
export const HOME_OWN_NO_IDLE_TIME =
  'This camera goes home by itself, as set up in its own app, so Bullseye can’t take it there for the picture. Its Return home after idle is 0: set it to the camera’s own return time. Until then Bullseye counts it home only after 5 minutes with no move, and its zones stay paused until then.';
export const HOME_OWN =
  'This camera goes home by itself, as set up in its own app, so Bullseye can’t take it there for the picture. Its zones pause while it is moved and resume once it has been left alone for its Return home after idle time.';
const HOME_REFUSED = 'The camera did not go home.';
const HOME_UNANSWERED = 'The camera did not answer the move.';

/** The line that ends a wait that worked: the picture's own time, on the box's clock. */
export function homeTaken(keyframeAt: number): string {
  return `Picture taken at home at ${formatClock(keyframeAt, { seconds: true })}.`;
}

/**
 * Newer than the move: on the box's clock, a keyframe at or after the box's time once the camera
 * was home; when the box's time could not be read, a keyframe newer than the picture shown then.
 */
type After = { boxAt: number } | { newerThan: number | null };

type State =
  | { phase: 'idle'; message: string | null; taken?: boolean }
  | { phase: 'moving' }
  /** Asked again until `until` (this browser's clock: only a duration is measured with it). */
  | { phase: 'waiting'; after: After; until: number; note: string | null };

export interface HomePicture {
  /**
   * True from the press until a picture recorded at home is shown, or the wait ends: the go home
   * button's spinner, never a line of words (README rule 24).
   */
  busy: boolean;
  /** How it ended: the picture's time, or why there is none. */
  message: string | null;
  go: () => void;
  /** True once a picture recorded at home is shown (the last wait ended with one). */
  taken: boolean;
  /** The longest the wait can take, in seconds: said on the go home button's tooltip and name. */
  waitSeconds: number;
}

/**
 * "Go home and take the picture" on a PTZ camera: sends the camera home through its PTZ lease,
 * as any move of a person does (the box answers once the camera is still), reads the box's time,
 * then asks for the picture again until its keyframe is from then or later. The picture is the
 * last keyframe of the newest closed segment (the open one is never read), so the wait can take
 * a segment length and a little more; it always ends with words.
 */
export function useHomePicture({
  deviceId,
  segmentSeconds,
  still,
  refresh,
}: {
  deviceId: string;
  /** The box's segment length (`recording.segment_length`). */
  segmentSeconds: number;
  /** The picture shown now: null while it is asked for. */
  still: StillResult | null;
  /** Asks for the picture again. */
  refresh: () => void;
}): HomePicture {
  const api = useApi();
  const [state, setState] = useState<State>({ phase: 'idle', message: null });
  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  // The answer is read as plain values: the picture object is new on every render, and a render
  // of the panel must not put the next ask off.
  const answered = still !== null;
  const keyframeAt = still?.kind === 'picture' ? still.keyframeAt : null;
  const shownAt = useRef<number | null>(null);
  useEffect(() => {
    shownAt.current = keyframeAt;
  }, [keyframeAt]);

  // True from the press until the wait ends: a second press does nothing.
  const going = useRef(false);
  useEffect(() => {
    going.current = state.phase !== 'idle';
  }, [state.phase]);

  const waitSeconds = segmentSeconds + HOME_MARGIN_S;

  const go = useCallback(() => {
    if (going.current) return;
    going.current = true;
    setState({ phase: 'moving' });
    const fail = (error: unknown) => {
      if (!mounted.current) return;
      const busy = busyOf(error);
      if (busy !== null) {
        setState({ phase: 'idle', message: busyNotice(busy.heldBy, busy.sameUser) });
        return;
      }
      if (error instanceof ApiError && error.problem.type === PROBLEM_CAMERA_UNREACHABLE) {
        setState({ phase: 'idle', message: HOME_UNANSWERED });
        return;
      }
      const said = describeError(error);
      setState({
        phase: 'idle',
        message: said.detail ? `${said.title}. ${said.detail}` : said.title,
      });
    };
    api.goPtzHome(deviceId).then((result) => {
      if (!mounted.current) return;
      if (!result.ok) {
        setState({ phase: 'idle', message: result.note || HOME_REFUSED });
        return;
      }
      // The camera is home and still: the box's time now is the moment the picture must be from.
      const shown = shownAt.current;
      const wait = (after: After) => {
        if (!mounted.current) return;
        setState({
          phase: 'waiting',
          after,
          until: Date.now() + waitSeconds * 1000,
          // Went, but the camera does not say it is at home: said with the picture.
          note: result.verified ? null : result.note || null,
        });
        refresh();
      };
      api.getBoxTime().then(
        (time) => {
          const boxAt = Date.parse(time.now);
          wait(Number.isNaN(boxAt) ? { newerThan: shown } : { boxAt });
        },
        () => {
          wait({ newerThan: shown });
        },
      );
    }, fail);
  }, [api, deviceId, waitSeconds, refresh]);

  // While waiting: each answer that is older than the move asks again a little later.
  useEffect(() => {
    if (state.phase !== 'waiting' || !answered) return;
    const { after } = state;
    const atHome =
      keyframeAt !== null &&
      ('boxAt' in after
        ? keyframeAt >= after.boxAt
        : after.newerThan === null || keyframeAt > after.newerThan);
    if (atHome || Date.now() >= state.until) {
      const message = atHome
        ? [homeTaken(keyframeAt), state.note].filter(Boolean).join(' ')
        : HOME_NOT_YET;
      const timer = setTimeout(() => {
        setState({ phase: 'idle', message, taken: atHome });
      }, 0);
      return () => {
        clearTimeout(timer);
      };
    }
    const timer = setTimeout(refresh, HOME_POLL_MS);
    return () => {
      clearTimeout(timer);
    };
  }, [state, answered, keyframeAt, refresh]);

  return {
    busy: state.phase !== 'idle',
    message: state.phase === 'idle' ? state.message : null,
    taken: state.phase === 'idle' && state.taken === true,
    waitSeconds,
    go,
  };
}
