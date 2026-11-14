/*
 * Follow on Live (1k D12): the camera shown large follows the person or vehicle clicked, driven by the box. This is the
 * follow's side of the page: the follow read when the view opens, its socket (the target's box at every detector step,
 * and the end), the click that starts one, Stop, and the end said once.
 *
 * The pick mode itself (Follow on, which turns Click to move off) is the PTZ control's (usePtz): a click of the picture
 * goes here while it is on.
 */
import { useCallback, useContext, useEffect, useRef, useState } from 'react';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import { isPtzFollowMessage } from '../../api/shapes';
import {
  PROBLEM_AUTOTRACK_NOTHING_THERE,
  type PtzFollowBox,
  type PtzFollowState,
} from '../../api/types';
import { LiveSocketContext } from '../../video/context';
import type { WebSocketLike } from '../../video/liveStream';
import { describeError } from '../errors';
import { followWordOf, noteFollowRead, useFollowWordsVersion } from './followWords';
import type { PtzControl } from './usePtz';

/** How long the end of a follow is said on the picture. */
export const FOLLOW_END_MS = 6000;
/**
 * How long a take-over's end waits for the events socket's word of who took the camera (the follow socket's end has the
 * reason only), before it is said without a name.
 */
export const TAKEN_OVER_WAIT_MS = 1500;
/** The box's close code of a socket whose session ended: connecting again would be refused. */
const CLOSE_SESSION_ENDED = 4401;
const FIRST_DELAY_MS = 500;
const MAX_DELAY_MS = 5000;

/** The followed target where the box last saw it (or predicts it, `matched` false), in shares of the picture. */
export interface FollowTarget {
  box: PtzFollowBox;
  matched: boolean;
}

/**
 * How a follow ended, for the line said once: the reason, the label of what was followed, and who did it where the box
 * named someone (`mine`: the signed-in person, whose own Stop or take-over is no news).
 */
export interface FollowEnd {
  /** A `FollowEndReason`, or one of a newer box that this app does not know (said as an end). */
  reason: string;
  label: string;
  by: string | null;
  mine: boolean;
  id: number;
}

export interface FollowControl {
  /** True while the camera follows (or holds, its target lost for a moment). */
  following: boolean;
  /** The label of what is followed (`person`, `vehicle` or a sub-label); null while nothing is. */
  label: string | null;
  /** Where the target is now; null until the box has said. */
  target: FollowTarget | null;
  /** True while a click's start is on its way. */
  starting: boolean;
  /** True while Stop is on its way: the button is busy. */
  stopping: boolean;
  /** Starts following what is at the point (0 to 1 of the picture); `client` is where on the screen, for the ring. */
  start: (point: { x: number; y: number }, client?: { x: number; y: number }) => void;
  stop: () => void;
  /** The end to say now; null when there is none (or it was said for long enough). */
  ended: FollowEnd | null;
}

const IDLE: Pick<FollowControl, 'following' | 'label' | 'target'> = {
  following: false,
  label: null,
  target: null,
};

/**
 * The follow of the camera shown large, for a user who may move it (`enabled`; the socket and the routes need the Ptz
 * permission). Nothing is read or opened otherwise.
 */
export function useFollow(control: PtzControl, enabled: boolean): FollowControl {
  const api = useApi();
  const createSocket = useContext(LiveSocketContext);
  const myName = usePermissions().me?.name ?? null;
  const { deviceId, setNotice, fail, showTarget } = control;
  const [now, setNow] = useState<Pick<FollowControl, 'following' | 'label' | 'target'>>(IDLE);
  const [starting, setStarting] = useState(false);
  const [stopping, setStopping] = useState(false);
  /** The end the follow socket said, waiting for its words (and who) and its time on screen. */
  const [end, setEnd] = useState<{
    reason: string;
    label: string;
    atMs: number;
    id: number;
  } | null>(null);
  const endId = useRef(0);
  const labelRef = useRef<string | null>(null);
  /** True from this tab's Stop until the follow's end: that end is no news here. */
  const stoppedHere = useRef(false);
  const [, setTick] = useState(0);
  useFollowWordsVersion();

  // The follow as the box has it when the view opens (a follow a filter or another person started shows at once), and
  // again each time the socket comes back.
  const [reads, setReads] = useState(0);
  useEffect(() => {
    if (!enabled) return;
    let current = true;
    api.getPtzFollow(deviceId).then(
      (state: PtzFollowState) => {
        if (!current) return;
        if (state.state === 'idle' || state.trackId === null) {
          setNow(IDLE);
          noteFollowRead(deviceId, null);
          return;
        }
        labelRef.current = state.label;
        setNow({
          following: true,
          label: state.label,
          target: state.box === null ? null : { box: state.box, matched: state.state !== 'lost' },
        });
        noteFollowRead(deviceId, {
          cameraId: deviceId,
          state: 'started',
          trackId: state.trackId,
          label: state.label ?? '',
          startedBy: state.startedBy ?? 'person',
          ...(state.userName === null ? {} : { by: state.userName }),
          at: state.startedAt ?? new Date().toISOString(),
        });
      },
      () => {
        // Not readable now (an older box, or none): the socket says the next follow.
      },
    );
    return () => {
      current = false;
    };
  }, [api, deviceId, enabled, reads]);

  // The follow socket, open for as long as the view is: nothing comes while nothing is followed.
  useEffect(() => {
    if (!enabled) return;
    const create = createSocket ?? ((address: string) => new WebSocket(address) as WebSocketLike);
    const url = api.ptzFollowSocketUrl(deviceId);
    let stopped = false;
    let socket: WebSocketLike | null = null;
    let timer: ReturnType<typeof setTimeout> | null = null;
    let failures = 0;
    let dropped = false;
    const connect = () => {
      const opened = create(url);
      socket = opened;
      opened.onopen = () => {
        failures = 0;
        if (dropped) {
          dropped = false;
          setReads((count) => count + 1);
        }
      };
      opened.onmessage = (message) => {
        if (typeof message.data !== 'string') return;
        let parsed: unknown;
        try {
          parsed = JSON.parse(message.data);
        } catch {
          return;
        }
        if (!isPtzFollowMessage(parsed)) return;
        if (parsed.type === 'box') {
          labelRef.current = parsed.label;
          setNow({
            following: true,
            label: parsed.label,
            target: { box: parsed.box, matched: parsed.matched },
          });
          return;
        }
        const quiet = stoppedHere.current && parsed.reason === 'stopped';
        stoppedHere.current = false;
        if (quiet) {
          labelRef.current = null;
          setNow(IDLE);
          return;
        }
        endId.current += 1;
        setEnd({
          reason: parsed.reason,
          label: labelRef.current ?? '',
          atMs: Date.now(),
          id: endId.current,
        });
        labelRef.current = null;
        setNow(IDLE);
      };
      opened.onclose = ({ code }) => {
        if (stopped) return;
        socket = null;
        // The session ended (the sign-in check says what the user sees), or the socket is not there (an older box).
        if (code === CLOSE_SESSION_ENDED) return;
        dropped = true;
        const delay = Math.min(FIRST_DELAY_MS * 2 ** failures, MAX_DELAY_MS);
        failures += 1;
        timer = setTimeout(connect, delay);
      };
    };
    connect();
    return () => {
      stopped = true;
      if (timer !== null) clearTimeout(timer);
      socket?.close();
    };
  }, [api, createSocket, deviceId, enabled]);

  // Another camera, or the view closing: nothing of the last follow stays.
  useEffect(
    () => () => {
      setNow(IDLE);
      setEnd(null);
      setStarting(false);
      setStopping(false);
      labelRef.current = null;
    },
    [deviceId, enabled],
  );

  // The end is said for FOLLOW_END_MS; a take-over waits a moment for the word of who took the camera.
  useEffect(() => {
    if (end === null) return;
    const waits = [TAKEN_OVER_WAIT_MS, FOLLOW_END_MS].map((ms) =>
      setTimeout(
        () => {
          setTick((count) => count + 1);
        },
        Math.max(0, end.atMs + ms - Date.now()),
      ),
    );
    return () => {
      for (const wait of waits) clearTimeout(wait);
    };
  }, [end]);

  const start = useCallback(
    (point: { x: number; y: number }, client?: { x: number; y: number }) => {
      if (starting) return;
      if (client) showTarget(client);
      stoppedHere.current = false;
      setStarting(true);
      api.followPtz(deviceId, point.x, point.y).then(
        (followed) => {
          setStarting(false);
          setNotice(null);
          setEnd(null);
          labelRef.current = followed.label;
          setNow((was) => ({
            following: true,
            label: followed.label,
            // A new target: the old one's box is not where it is.
            target: was.label === followed.label && was.following ? was.target : null,
          }));
        },
        (error: unknown) => {
          setStarting(false);
          // Nothing there: the box's plain words on the controls' line, and Follow stays on for the next click.
          if (error instanceof ApiError && error.problem.type === PROBLEM_AUTOTRACK_NOTHING_THERE) {
            setNotice(describeError(error).title);
            return;
          }
          fail(error);
        },
      );
    },
    [api, deviceId, fail, setNotice, showTarget, starting],
  );

  const stop = useCallback(() => {
    if (stopping) return;
    setStopping(true);
    stoppedHere.current = true;
    api.stopPtzFollow(deviceId).then(
      () => {
        setStopping(false);
        labelRef.current = null;
        setNow(IDLE);
      },
      (error: unknown) => {
        setStopping(false);
        stoppedHere.current = false;
        fail(error);
      },
    );
  }, [api, deviceId, fail, stopping]);

  return {
    ...now,
    starting,
    stopping,
    start,
    stop,
    ended: end === null ? null : endOf(deviceId, end, myName),
  };
}

/** The end to say now, with who did it where the events socket named someone; null once said for long enough, or while a take-over waits for its name. */
function endOf(
  deviceId: string,
  end: { reason: string; label: string; atMs: number; id: number },
  myName: string | null,
): FollowEnd | null {
  const age = Date.now() - end.atMs;
  if (age >= FOLLOW_END_MS) return null;
  // The events socket's word of the same end, heard about now: who stopped it or took the camera.
  const word = followWordOf(deviceId);
  const named =
    word !== undefined &&
    word.change.state === 'ended' &&
    word.change.reason === end.reason &&
    Math.abs(word.receivedMs - end.atMs) < FOLLOW_END_MS
      ? (word.change.by ?? null)
      : null;
  if (end.reason === 'taken_over' && named === null && age < TAKEN_OVER_WAIT_MS) return null;
  return {
    reason: end.reason,
    label: end.label,
    by: named,
    mine: named !== null && named === myName,
    id: end.id,
  };
}
