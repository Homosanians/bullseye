/*
 * Playback in the one-camera view: the recorded player (video/recordedPlayer.ts) driven by the
 * address (`?at=<UTC ms>`), and what the scroller and the control bar need of it. The view is in
 * Playback while the address has a moment; the player's own work (which file plays when, gaps,
 * the segment being written, retention) is the same as ever.
 */
import {
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useRef,
  useState,
  useSyncExternalStore,
  type RefObject,
} from 'react';
import { useApi } from '../api/context';
import { sessionLost } from '../api/sessionLost';
import type { Device, StreamRole } from '../api/types';
import { FetchBytesContext } from '../video/context';
import { RecordedPlayer, type PlaybackNote, type PlaybackState } from '../video/recordedPlayer';
import { nextFootageOf, type LoadedCoverage } from './nextFootage';
import { hasFootageAt, qualitiesOf } from './scrollerTrack';
import { causesIn, QUALITY_WORDS } from './timelineWords';
import type { ZoneClock } from './zoneClock';

/** A hidden tab keeps its recording this long before it lets go of it. */
export const HIDDEN_RELEASE_MS = 2000;
/** A skip back or forward. */
export const SKIP_MS = 10_000;
/** The speeds of the control bar. */
export const SPEEDS = [1, 2, 4] as const;
export type PlaybackSpeed = (typeof SPEEDS)[number];

/** A moment that changes and is read by whoever draws it: the picture's time, a few times a second. */
export class TimeCell {
  private current: number | null = null;
  private readonly listeners = new Set<() => void>();

  get value(): number | null {
    return this.current;
  }

  set(value: number | null): void {
    if (value === this.current) return;
    this.current = value;
    for (const listener of this.listeners) listener();
  }

  readonly subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };
}

const NO_CELL = new TimeCell();

/** The cell's moment, or null; the reader draws again at each change. */
export function useTime(cell: TimeCell | null | undefined): number | null {
  const used = cell ?? NO_CELL;
  return useSyncExternalStore(used.subscribe, () => used.value);
}

/** What the tile, the scroller and the control bar share of the playback. */
export interface PlaybackView {
  /** The wall-clock time of the picture, ticking while it plays. */
  time: TimeCell;
  state: PlaybackState;
  detail?: string;
  /** The stream that plays. */
  role: StreamRole;
  paused: boolean;
  speed: PlaybackSpeed;
  /** Something the player did that was not asked for, in words. */
  note: string | null;
  /** Plays from a moment; the address says so too. */
  seek: (timeMs: number) => void;
  togglePause: () => void;
  skip: (deltaMs: number) => void;
  setSpeed: (speed: PlaybackSpeed) => void;
  /** Plays the stream, from where the picture is. */
  changeRole: (role: StreamRole) => void;
}

export interface UsePlaybackOptions {
  /** The camera shown large, or null. */
  device: Device | null;
  /** The moment the address asks for, or null for live. */
  at: number | null;
  /** The stream the viewer wants: main is HQ. */
  wanted: StreamRole;
  /** The coverage the scroller holds, for the player's jumps and the choice of stream. */
  coverage: () => LoadedCoverage | null;
  clock: ZoneClock;
  /** A moment was picked: the address is to say it. */
  onAddress: (timeMs: number) => void;
}

const OTHER: Record<StreamRole, StreamRole> = { sub: 'main', main: 'sub' };

export function usePlayback({
  device,
  at,
  wanted,
  coverage,
  clock,
  onAddress,
}: UsePlaybackOptions): {
  view: PlaybackView;
  /** The recording's video element, which the tile draws; kept apart from the view. */
  videoRef: RefObject<HTMLVideoElement | null>;
} {
  const api = useApi();
  const fetchBytes = useContext(FetchBytesContext);
  const videoRef = useRef<HTMLVideoElement>(null);
  const time = useMemo(() => new TimeCell(), []);
  const deviceId = device?.id ?? null;
  const streams = device?.streams;
  const roles = useMemo(() => streams?.map((stream) => stream.role) ?? [], [streams]);

  const [shown, setShown] = useState<{ state: PlaybackState; detail?: string; paused: boolean }>({
    state: 'idle',
    paused: false,
  });
  const [role, setRole] = useState<StreamRole>(wanted);
  const [note, setNote] = useState<string | null>(null);
  const [speed, setSpeedState] = useState<PlaybackSpeed>(1);

  const player = useRef<{ role: StreamRole; player: RecordedPlayer } | null>(null);
  /** The moment this hook last wrote into the address: a change to it is its own. */
  const written = useRef<number | null>(null);
  const speedRef = useRef<PlaybackSpeed>(1);
  const latest = useRef({ wanted, coverage, clock, onAddress, roles });
  useEffect(() => {
    latest.current = { wanted, coverage, clock, onAddress, roles };
  });

  const stopPlayer = useCallback(() => {
    player.current?.player.stop();
    player.current = null;
  }, []);

  const noteText = useCallback((made: PlaybackNote, forRole: StreamRole): string => {
    const { clock: zone, coverage: held } = latest.current;
    if (made.kind === 'removed') {
      return `The recording from ${zone.clock(made.fromMs)} to ${zone.clock(made.toMs)} was removed by retention after the timeline was drawn: skipped to the next footage.`;
    }
    if (made.kind === 'later') {
      return `No footage at ${zone.clock(made.askedMs)}: playing from ${zone.clock(made.atMs)}.`;
    }
    const drops = (held()?.value.drops ?? []).filter((drop) => drop.role === forRole);
    const causes = causesIn(drops, made.fromMs, made.toMs);
    const why =
      causes.length > 0 ? `footage was lost: ${causes.join('; ')}` : 'nothing was recorded';
    return `Skipped ${zone.clock(made.fromMs)} to ${zone.clock(made.toMs)}: ${why}.`;
  }, []);

  // The player of one stream, made when something is played; another stream is a new one.
  const start = useRef<(timeMs: number, forRole: StreamRole, said?: string) => void>(
    () => undefined,
  );
  const begin = useCallback(
    (timeMs: number, forRole: StreamRole, said?: string) => {
      const element = videoRef.current;
      if (!element || deviceId === null) return;
      setNote(said ?? null);
      setRole(forRole);
      time.set(timeMs);
      let made: RecordedPlayer;
      if (player.current?.role === forRole) {
        made = player.current.player;
      } else {
        stopPlayer();
        const created: RecordedPlayer = new RecordedPlayer({
          video: element,
          segments: (fromMs, toMs) =>
            api.listSegments(deviceId, {
              stream: forRole,
              from: new Date(fromMs).toISOString(),
              to: new Date(toMs).toISOString(),
            }),
          nextFootage: nextFootageOf(api, deviceId, forRole, () => latest.current.coverage()),
          url: (segment) => api.segmentUrl(deviceId, forRole, segment.start),
          fetchBytes,
          onState: (state, detail) => {
            if (player.current?.player !== created) return;
            setShown({ state, detail, paused: state === 'paused' });
          },
          onTime: (timeMs) => {
            if (player.current?.player === created) time.set(timeMs);
          },
          onNote: (told) => {
            if (player.current?.player !== created) return;
            if (told.kind === 'later') {
              // The footage asked for may be of the other quality, which the coverage knows now.
              const loaded = latest.current.coverage();
              const other = OTHER[forRole];
              if (loaded && latest.current.roles.includes(other)) {
                const q = qualitiesOf(loaded.value, latest.current.roles);
                if (
                  !hasFootageAt(q, forRole, told.askedMs) &&
                  hasFootageAt(q, other, told.askedMs)
                ) {
                  start.current(
                    told.askedMs,
                    other,
                    `Only ${QUALITY_WORDS[other]} quality is kept for this moment.`,
                  );
                  return;
                }
              }
            }
            setNote(noteText(told, forRole));
          },
          onSessionLost: () => {
            sessionLost.raise();
          },
        });
        player.current = { role: forRole, player: created };
        made = created;
      }
      made.setRate(speedRef.current);
      void made.seek(timeMs);
    },
    [api, deviceId, fetchBytes, noteText, stopPlayer, time],
  );
  useEffect(() => {
    start.current = begin;
  }, [begin]);

  /** The stream to play at a moment: the wanted one, or the other where only it has footage. */
  const choose = useCallback((timeMs: number): { role: StreamRole; said?: string } => {
    const { wanted: want, coverage: held, roles: have } = latest.current;
    const forRole: StreamRole = have.includes(want) ? want : (have[0] ?? want);
    const loaded = held();
    const other = OTHER[forRole];
    if (loaded && have.includes(other) && timeMs >= loaded.fromMs && timeMs < loaded.toMs) {
      const q = qualitiesOf(loaded.value, have);
      if (!hasFootageAt(q, forRole, timeMs) && hasFootageAt(q, other, timeMs)) {
        return {
          role: other,
          said: `Only ${QUALITY_WORDS[other]} quality is kept for this moment.`,
        };
      }
    }
    return { role: forRole };
  }, []);

  // Another camera, or leaving the view: what was playing or said was about the one before.
  useEffect(() => {
    return () => {
      stopPlayer();
      written.current = null;
      time.set(null);
      setShown({ state: 'idle', paused: false });
      setNote(null);
    };
  }, [deviceId, stopPlayer, time]);

  // The address asks for a moment (a reload, Back, a link) or for live.
  useEffect(() => {
    if (deviceId === null) return;
    if (at === null) {
      if (written.current !== null || player.current !== null) {
        stopPlayer();
        time.set(null);
        setShown({ state: 'idle', paused: false });
        setNote(null);
      }
      written.current = null;
      return;
    }
    if (written.current === at) return;
    written.current = at;
    const choice = choose(at);
    begin(at, choice.role, choice.said);
  }, [deviceId, at, begin, choose, stopPlayer, time]);

  // A tab that is hidden lets go of the recording, and plays on when it is shown again.
  useEffect(() => {
    let timer: ReturnType<typeof setTimeout> | null = null;
    const onChange = () => {
      if (timer !== null) clearTimeout(timer);
      timer = null;
      if (document.visibilityState === 'hidden') {
        timer = setTimeout(() => {
          player.current?.player.suspend();
        }, HIDDEN_RELEASE_MS);
      } else {
        player.current?.player.wake();
      }
    };
    document.addEventListener('visibilitychange', onChange);
    return () => {
      document.removeEventListener('visibilitychange', onChange);
      if (timer !== null) clearTimeout(timer);
    };
  }, []);

  const seek = useCallback(
    (timeMs: number) => {
      const target = Math.round(timeMs);
      written.current = target;
      latest.current.onAddress(target);
      const choice = choose(target);
      begin(target, choice.role, choice.said);
    },
    [begin, choose],
  );

  const view: PlaybackView = {
    time,
    state: shown.state,
    detail: shown.detail,
    role,
    paused: shown.paused,
    speed,
    note,
    seek,
    togglePause: () => {
      const current = player.current?.player;
      if (!current) return;
      if (current.paused) current.resume();
      else current.pause();
    },
    skip: (deltaMs) => {
      const from = time.value ?? at;
      if (from === null) return;
      seek(Math.min(from + deltaMs, Date.now()));
    },
    setSpeed: (next) => {
      speedRef.current = next;
      setSpeedState(next);
      player.current?.player.setRate(next);
    },
    changeRole: (next) => {
      const from = time.value ?? at;
      if (from === null) return;
      begin(from, next);
    },
  };
  return { view, videoRef };
}
