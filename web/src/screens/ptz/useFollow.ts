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
import { followWordOf, noteFollowRead, subscribeFollowWords } from './followWords';
import type { PtzControl } from './usePtz';

/** How long the end of a follow is said on the picture. */
export const FOLLOW_END_MS = 6000;
/**
 * How long a take-over's or a Stop's end waits for the events socket's word of who did it, before it is said without a
 * name. The box sends the follow socket's end (the reason only) first and that word after it.
 */
export const TAKEN_OVER_WAIT_MS = 1500;
/** A word of the events socket heard this much before the follow socket's end still names it (the two sockets race). */
const WORD_SLACK_MS = 1000;
/** The ends that name who did them, and wait for the name. */
const NAMED_ENDS = new Set(['stopped', 'taken_over']);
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
  /** The end the follow socket said, while it waits for the events socket's word of who did it. */
  const [pending, setPending] = useState<PendingEnd | null>(null);
  /** The end as it is said: fixed once, so that a name heard later never says it again. */
  const [said, setSaid] = useState<FollowEnd | null>(null);
  const endId = useRef(0);
  const labelRef = useRef<string | null>(null);
  /** True from this tab's Stop until the follow's end or the next follow's box: that end is no news here. */
  const stoppedHere = useRef(false);
  /** Grows at every message of the follow socket: a read asked before one is older than what it said. */
  const heard = useRef(0);
  /** The signed-in person's name, read by the socket's handler when an end comes. */
  const me = useRef(myName);
  useEffect(() => {
    me.current = myName;
  }, [myName]);

  /** Fixes how an end is said, with who did it (null: nobody named); this person's own end says nothing. */
  const settle = useCallback((end: PendingEnd, by: string | null) => {
    setPending(null);
    const mine = by !== null && by === me.current;
    setSaid(mine ? null : { reason: end.reason, label: end.label, by, mine, id: end.id });
  }, []);

  // The follow as the box has it when the view opens (a follow a filter or another person started shows at once), and
  // again each time the socket comes back.
  const [reads, setReads] = useState(0);
  useEffect(() => {
    if (!enabled) return;
    let current = true;
    const asked = heard.current;
    api.getPtzFollow(deviceId).then(
      (state: PtzFollowState) => {
        // The socket said something since the read was asked: what it said is newer, either way.
        if (!current || heard.current !== asked) return;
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
          ...(state.filterId == null ? {} : { filterId: state.filterId }),
          ...(state.filterName == null ? {} : { filterName: state.filterName }),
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
        heard.current += 1;
        if (parsed.type === 'box') {
          // A follow under way: a Stop pressed before it (on one already over) is not this one's.
          stoppedHere.current = false;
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
        const end: PendingEnd = {
          reason: parsed.reason,
          label: labelRef.current ?? '',
          atMs: Date.now(),
          id: endId.current,
        };
        labelRef.current = null;
        setNow(IDLE);
        // Any other end is said at once; a Stop or a take-over waits for who did it, unless the word came first.
        const by = NAMED_ENDS.has(end.reason) ? nameOf(deviceId, end) : null;
        if (by === undefined) {
          setSaid(null);
          setPending(end);
        } else {
          settle(end, by);
        }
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
  }, [api, createSocket, deviceId, enabled, settle]);

  // Another camera, or the view closing: nothing of the last follow stays.
  useEffect(
    () => () => {
      setNow(IDLE);
      setPending(null);
      setSaid(null);
      setStarting(false);
      setStopping(false);
      labelRef.current = null;
    },
    [deviceId, enabled],
  );

  // A Stop or a take-over waits for the events socket's word of who did it, at most TAKEN_OVER_WAIT_MS.
  useEffect(() => {
    if (pending === null) return;
    const look = () => {
      const by = nameOf(deviceId, pending);
      if (by !== undefined) settle(pending, by);
    };
    const unsubscribe = subscribeFollowWords(look);
    // A word heard between the end and this listening (both sockets spoke at once) is looked at at once too.
    const now = setTimeout(look, 0);
    const wait = setTimeout(
      () => {
        settle(pending, null);
      },
      Math.max(0, pending.atMs + TAKEN_OVER_WAIT_MS - Date.now()),
    );
    return () => {
      unsubscribe();
      clearTimeout(now);
      clearTimeout(wait);
    };
  }, [deviceId, pending, settle]);

  // Said for FOLLOW_END_MS, then gone.
  useEffect(() => {
    if (said === null) return;
    const gone = setTimeout(() => {
      setSaid(null);
    }, FOLLOW_END_MS);
    return () => {
      clearTimeout(gone);
    };
  }, [said]);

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
          setPending(null);
          setSaid(null);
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
    ended: said,
  };
}

/** An end the follow socket said, waiting to be said. */
interface PendingEnd {
  reason: string;
  label: string;
  atMs: number;
  id: number;
}

/**
 * Who did the end, from the events socket's word of it: a name, null when the word names nobody, undefined while no word
 * of this end has come.
 */
function nameOf(deviceId: string, end: PendingEnd): string | null | undefined {
  const word = followWordOf(deviceId);
  if (
    word === undefined ||
    word.change.state !== 'ended' ||
    word.change.reason !== end.reason ||
    word.receivedMs < end.atMs - WORD_SLACK_MS
  ) {
    return undefined;
  }
  return word.change.by ?? null;
}
