import { useCallback, useEffect, useRef, useState } from 'react';
import { useApi } from '../../api/context';
import type { StillResult } from '../../search/stills';
import { describeError } from '../errors';
import { busyNotice, busyOf } from '../ptz/usePtz';

/** How often the picture is asked again while a picture recorded at home is awaited. */
export const HOME_POLL_MS = 3_000;

/** Past the two segments the wait can take: the time for the box to close and index one. */
const HOME_MARGIN_MS = 15_000;

export const HOME_TAKING = 'Taking the picture at home…';
export const HOME_NOT_YET = 'No picture recorded at home yet. Refresh in a minute.';
export const HOME_NONE = 'This camera has no home position, so the picture cannot be taken there.';
const HOME_REFUSED = 'The camera did not go home.';

type State =
  | { phase: 'idle'; message: string | null }
  | { phase: 'moving' }
  /** At home since `since` (this browser's clock); asked again until `until`. */
  | { phase: 'waiting'; since: number; until: number; note: string | null };

export interface HomePicture {
  /** True from the press until a picture recorded at home is shown, or the wait ends. */
  busy: boolean;
  /** "Taking the picture at home…" while it waits, else null. */
  progress: string | null;
  /** Why there is no picture from home: the move was refused, or none came in time. */
  message: string | null;
  go: () => void;
}

/**
 * "Go home and take the picture" on a PTZ camera: sends the camera home through its PTZ lease,
 * as any move of a person does (the box answers once the camera is still), then asks for the
 * picture again until it is newer than the move. The picture is the last keyframe of the newest
 * closed segment, so one recorded at home can take up to two segment lengths to come.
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

  // True from the press until the wait ends: a second press does nothing.
  const going = useRef(false);
  useEffect(() => {
    going.current = state.phase !== 'idle';
  }, [state.phase]);

  const go = useCallback(() => {
    if (going.current) return;
    going.current = true;
    setState({ phase: 'moving' });
    api.goPtzHome(deviceId).then(
      (result) => {
        if (!mounted.current) return;
        if (!result.ok) {
          setState({ phase: 'idle', message: result.note || HOME_REFUSED });
          return;
        }
        const since = Date.now();
        setState({
          phase: 'waiting',
          since,
          until: since + 2 * segmentSeconds * 1000 + HOME_MARGIN_MS,
          // Went, but the camera does not say it is at home: said once the picture is in.
          note: result.verified ? null : result.note || null,
        });
        refresh();
      },
      (error: unknown) => {
        if (!mounted.current) return;
        const busy = busyOf(error);
        if (busy !== null) {
          setState({ phase: 'idle', message: busyNotice(busy.heldBy, busy.sameUser) });
          return;
        }
        const said = describeError(error);
        setState({
          phase: 'idle',
          message: said.detail ? `${said.title}. ${said.detail}` : said.title,
        });
      },
    );
  }, [api, deviceId, segmentSeconds, refresh]);

  // While waiting: each answer that is older than the move asks again a little later. The answer
  // is read as plain values: the picture object is new on every render, and a render of the panel
  // must not put the next ask off.
  const answered = still !== null;
  const keyframeAt = still?.kind === 'picture' ? still.keyframeAt : null;
  useEffect(() => {
    if (state.phase !== 'waiting' || !answered) return;
    const atHome = keyframeAt !== null && keyframeAt >= state.since;
    if (atHome || Date.now() >= state.until) {
      const message = atHome ? state.note : HOME_NOT_YET;
      const timer = setTimeout(() => {
        setState({ phase: 'idle', message });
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
    progress: state.phase === 'idle' ? null : HOME_TAKING,
    message: state.phase === 'idle' ? state.message : null,
    go,
  };
}
