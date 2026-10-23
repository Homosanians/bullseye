/*
 * One tile of the grid in Playback (Task 68): the recorded player of its camera, kept on the
 * grid's shared clock (gridClock.ts). The hook is the tile's side of the clock: it starts the
 * player at the moment picked, joins when the camera's footage starts and stops where it has
 * none, follows the clock's pause and speed, and seeks to the clock when the picture falls
 * behind. It reads the clock a few times a second; nothing is written to the address.
 */
import { useEffect, useMemo, useRef, useState, type RefObject } from 'react';
import type { Device, StreamRole } from '../api/types';
import type { PlaybackState } from '../video/recordedPlayer';
import {
  CorrectionBackoff,
  DRIFT_MS,
  TICK_MS,
  driftTarget,
  footageAction,
  reconcile,
  type SharedClock,
} from './gridClock';
import { usePlayback, type PlaybackView, type TimeCell } from './playback';
import { ZoneClock } from './zoneClock';

/** What the grid in Playback gives one of its tiles. */
export interface GridTilePlayback {
  /** The camera, for its id and its streams. */
  device: Pick<Device, 'id' | 'streams'>;
  /** The grid is in Playback (and this tile is not the one shown large). */
  active: boolean;
  /** The moment last picked: a tile starts over at the clock when it changes. */
  at: number | null;
  clock: SharedClock;
  /** The clock's time to the second, for the tile's label: every tile says the same. */
  labelTime: TimeCell;
  /** Whether the camera has footage at a moment; null where the coverage does not say. */
  footage: (deviceId: string, atMs: number) => boolean | null;
  /** The stream the grid plays: the low quality one unless the live quality setting says otherwise. */
  wanted: StreamRole;
}

/** The states in which the player can be paused (the control bar's own set: a loading one stays paused). */
const PAUSABLE = new Set<PlaybackState>(['playing', 'paused', 'caughtUp', 'loading', 'ended']);

const noCoverage = () => null;
const noAddress = () => undefined;
/** A picture counts as the grid's first when it is this near the moment the clock stands at. */
const ANCHOR_WITHIN_MS = 2000;
/** A start that took longer than this was not one: the picture came up for some other reason. */
const STALE_START_MS = 10_000;

export interface GridTile {
  view: PlaybackView;
  videoRef: RefObject<HTMLVideoElement | null>;
  /** The camera has no footage at the clock's time: the tile says so and plays nothing. */
  noRecording: boolean;
}

export function useGridTile(grid: GridTilePlayback | undefined, running: boolean): GridTile {
  const zone = useMemo(() => new ZoneClock(), []);
  /** Where the recorded player is asked to play from; null while it should not play. */
  const [playAt, setPlayAt] = useState<number | null>(null);
  const [noRecording, setNoRecording] = useState(false);
  const { view, videoRef } = usePlayback({
    device: grid?.device ?? null,
    at: playAt,
    wanted: grid?.wanted ?? 'sub',
    coverage: noCoverage,
    clock: zone,
    onAddress: noAddress,
  });

  const latest = useRef({ grid, running, view, playAt });
  useEffect(() => {
    latest.current = { grid, running, view, playAt };
  });
  /** When this tile last asked for a start or a seek, and whether its picture has come since. */
  const seekedAt = useRef<number | null>(null);
  const waiting = useRef(false);
  /** What the last start cost in real time. */
  const latency = useRef(0);
  /** The wait between this tile's corrections grows while it keeps falling behind. */
  const backoff = useMemo(() => new CorrectionBackoff(), []);

  const startAt = (positionMs: number) => {
    const rate = latest.current.grid?.clock.rate ?? 1;
    seekedAt.current = Date.now();
    waiting.current = true;
    setPlayAt(Math.round(positionMs + latency.current * rate));
  };

  /**
   * The first picture of the grid anchors the clock, at the picture's own time. A picture still
   * from before the pick (the player has not answered it yet) is more than a moment from where
   * the clock stands and does not count.
   */
  const anchor = () => {
    const { grid: current, view: shown } = latest.current;
    if (!current || shown.state !== 'playing' || current.clock.status !== 'pending') return;
    const position = current.clock.position();
    const picture = shown.time.value ?? position;
    if (Math.abs(picture - position) <= ANCHOR_WITHIN_MS) current.clock.anchor(picture);
  };

  /** A start that has come up is timed: what it cost is added to the next seek. */
  const timeStart = () => {
    const { view: shown } = latest.current;
    if (shown.state !== 'playing' || !waiting.current || seekedAt.current === null) return;
    waiting.current = false;
    const cost = Date.now() - seekedAt.current;
    if (cost < STALE_START_MS) latency.current = cost;
  };

  // A moment was picked, or the tile came on screen or left it: start over at the clock.
  const startOver = () => {
    const { grid: current, running: on } = latest.current;
    if (!current || !on) {
      setPlayAt(null);
      setNoRecording(false);
      waiting.current = false;
      return;
    }
    const position = current.clock.position();
    if (current.footage(current.device.id, position) === false) {
      setPlayAt(null);
      setNoRecording(true);
      return;
    }
    setNoRecording(false);
    startAt(position);
  };
  useEffect(() => {
    startOver();
    // `startOver` reads the latest values from the ref.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [running, grid?.at, grid?.clock, grid?.device.id]);

  useEffect(() => {
    timeStart();
    anchor();
    // The functions read the latest values from the ref.
  }, [view.state]);

  // The clock is read a few times a second, and at once when it is paused, resumed or re-rated.
  useEffect(() => {
    if (!grid || !running) return;
    const tick = () => {
      const { grid: current, view: shown, playAt: playing } = latest.current;
      if (!current) return;
      const clock = current.clock;
      const position = clock.position();
      const footage = current.footage(current.device.id, position);
      const action = footageAction(footage, playing !== null);
      if (action === 'leave') {
        setNoRecording(true);
        setPlayAt(null);
        return;
      }
      setNoRecording(footage === false);
      if (action === 'join') {
        startAt(position);
        return;
      }
      if (playing === null) return;
      anchor();
      const follow = reconcile(
        { paused: clock.paused, rate: clock.rate },
        { paused: shown.paused, speed: shown.speed, canPause: PAUSABLE.has(shown.state) },
      );
      if (follow.pause) shown.pause();
      if (follow.resume) shown.togglePause();
      if (follow.speed !== null) shown.setSpeed(clock.rate);
      if (clock.paused || clock.status !== 'running') return;
      const nowMs = Date.now();
      const picture = shown.time.value;
      if (shown.state === 'playing' && picture !== null) {
        if (Math.abs(position - picture) <= DRIFT_MS * Math.max(1, clock.rate)) {
          backoff.within(nowMs);
        } else {
          backoff.off();
        }
      }
      const target = driftTarget({
        clockMs: position,
        pictureMs: picture,
        playing: shown.state === 'playing',
        lastSeekAt: seekedAt.current,
        cooldownMs: backoff.cooldownMs,
        nowMs,
        rate: clock.rate,
        latencyMs: latency.current,
      });
      // The whole grid makes at most two corrections a tick; a tile that is refused asks again
      // at the next one.
      if (target !== null && clock.corrections.claim()) {
        seekedAt.current = nowMs;
        waiting.current = true;
        backoff.corrected();
        shown.seek(target);
      }
    };
    const timer = setInterval(tick, TICK_MS);
    const unsubscribe = grid.clock.subscribe(tick);
    return () => {
      clearInterval(timer);
      unsubscribe();
    };
    // `startAt` and `anchor` read the latest values from the ref.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [grid?.clock, grid?.device.id, running]);

  return { view, videoRef, noRecording };
}
