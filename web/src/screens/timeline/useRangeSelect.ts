/*
 * The clip range as a session of the one-camera view in Playback: entered by the Clip button,
 * "Add to case" or the I and O keys; shared by the time scroller (its layer) and the control
 * bar (its commit bar). Leaving it without a clip puts back what was: the playhead, the zoom,
 * and play or pause.
 */
import { useCallback, useEffect, useRef, useState } from 'react';
import type { Span } from '../../video/playbackSchedule';
import type { PlaybackView } from '../playback';
import {
  defaultRange,
  endAt,
  limitWords,
  startAt,
  type ClipRange,
  type RangeMove,
  zoomFor,
} from './rangeSelect';

/** How long the note of a stopped handle stays. */
export const LIMIT_NOTE_MS = 2500;
/** A playhead that moved less than this since the range began is where it was. */
const SAME_PLACE_MS = 500;

export interface RangeSession {
  /** The range on the scale; null when the scale is not selecting one. */
  range: ClipRange | null;
  /** A handle stopped at a limit: what the limit is, for a moment. */
  note: string | null;
  /** The scale selects a range, around the playhead. */
  enter: (playheadMs: number) => void;
  /** A handle, the span or a key moved the range. */
  change: (move: RangeMove) => void;
  /** I: the start at the playhead (entering first, if need be). */
  startHere: (playheadMs: number) => void;
  /** O: the end at the playhead. */
  endHere: (playheadMs: number) => void;
  /** Leaves without a clip: the playhead, the zoom and the pause as they were. */
  cancel: () => void;
  /** The clip was made: leaves, with the zoom and the pause as they were. */
  done: () => void;
  /** The Add to case dialog is open for the range (the commit bar's, the toolbar's or Enter). */
  asking: boolean;
  /** Opens the dialog for the range; nothing without one. */
  ask: () => void;
  /** The dialog closed without a clip: the range stays. */
  stopAsking: () => void;
}

interface Before {
  at: number;
  /** The picture was paused by the viewer before the range began. */
  paused: boolean;
  /** The range paused a playing picture: leaving plays it again. */
  pausedHere: boolean;
  zoom: number;
}

export interface UseRangeSelectOptions {
  /** The camera's player; null outside Playback, where no range is selected. */
  playback: PlaybackView | null;
  /** The camera shown: another camera ends the range. */
  deviceId: string | null;
  zoom: number;
  setZoom: (zoom: number) => void;
  /** Where the camera has footage, as the scale holds it (for the range a selection starts with). */
  footage: () => readonly Span[];
}

export function useRangeSelect({
  playback,
  deviceId,
  zoom,
  setZoom,
  footage,
}: UseRangeSelectOptions): RangeSession {
  const [range, setRange] = useState<ClipRange | null>(null);
  const [note, setNote] = useState<string | null>(null);
  const [asking, setAsking] = useState(false);
  const before = useRef<Before | null>(null);
  const noteTimer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const latest = useRef({ playback, zoom, setZoom, footage, range });
  useEffect(() => {
    latest.current = { playback, zoom, setZoom, footage, range };
  });
  useEffect(
    () => () => {
      if (noteTimer.current !== null) clearTimeout(noteTimer.current);
    },
    [],
  );

  // Another camera, or out of Playback: the range is gone, and there is nothing to put back (the
  // next range keeps what is then).
  const active = playback !== null;
  const [shownFor, setShownFor] = useState({ deviceId, active });
  if (shownFor.deviceId !== deviceId || shownFor.active !== active) {
    setShownFor({ deviceId, active });
    if (range !== null) {
      setRange(null);
      setAsking(false);
      setNote(null);
    }
  }

  const say = useCallback((words: string | null) => {
    if (noteTimer.current !== null) clearTimeout(noteTimer.current);
    noteTimer.current = null;
    setNote(words);
    if (words !== null) {
      noteTimer.current = setTimeout(() => {
        setNote(null);
      }, LIMIT_NOTE_MS);
    }
  }, []);

  /** Begins a range (when there is none): what is now is kept, and the picture pauses. */
  const begin = useCallback((playheadMs: number): ClipRange | null => {
    const here = latest.current;
    if (here.playback === null) return null;
    if (here.range !== null) return here.range;
    // A picture that plays is paused, so that the playhead stays where the range is; one that
    // does not (paused, loading, nothing recorded) is left as it is.
    const playing = !here.playback.paused && here.playback.state === 'playing';
    before.current = {
      at: playheadMs,
      paused: here.playback.paused,
      pausedHere: playing,
      zoom: here.zoom,
    };
    if (playing) here.playback.pause();
    const made = defaultRange(playheadMs, { nowMs: Date.now() }, here.footage());
    latest.current.range = made;
    setRange(made);
    const zoom = zoomFor(made, here.zoom);
    if (zoom !== here.zoom) here.setZoom(zoom);
    return made;
  }, []);

  const enter = useCallback(
    (playheadMs: number) => {
      begin(playheadMs);
    },
    [begin],
  );

  const change = useCallback(
    (move: RangeMove) => {
      if (latest.current.range === null) return;
      latest.current.range = move.range;
      setRange(move.range);
      if (move.limited !== null) say(limitWords(move.limited));
    },
    [say],
  );

  const startHere = useCallback(
    (playheadMs: number) => {
      const was = latest.current.range;
      const now = begin(playheadMs);
      if (now === null) return;
      change(startAt(was ?? now, playheadMs, { nowMs: Date.now() }));
    },
    [begin, change],
  );

  const endHere = useCallback(
    (playheadMs: number) => {
      const was = latest.current.range;
      const now = begin(playheadMs);
      if (now === null) return;
      change(endAt(was ?? now, playheadMs, { nowMs: Date.now() }));
    },
    [begin, change],
  );

  /** Leaves the range; `back` also puts the playhead where it was. */
  const leave = useCallback(
    (back: boolean) => {
      const kept = before.current;
      before.current = null;
      latest.current.range = null;
      setRange(null);
      setAsking(false);
      say(null);
      const here = latest.current;
      if (kept === null || here.playback === null) return;
      here.setZoom(kept.zoom);
      const player = here.playback;
      const at = player.time.value;
      if (back && at !== null && Math.abs(at - kept.at) > SAME_PLACE_MS) {
        player.seek(kept.at);
        // Back where it was, and as it was: a picture the viewer had paused stays paused.
        if (kept.paused) player.pause();
      }
      if (kept.pausedHere && player.paused) player.togglePause();
    },
    [say],
  );

  const cancel = useCallback(() => {
    leave(true);
  }, [leave]);
  const done = useCallback(() => {
    leave(false);
  }, [leave]);

  const ask = useCallback(() => {
    if (latest.current.range !== null) setAsking(true);
  }, []);
  const stopAsking = useCallback(() => {
    setAsking(false);
  }, []);

  return {
    range,
    note,
    enter,
    change,
    startHere,
    endHere,
    cancel,
    done,
    asking: asking && range !== null,
    ask,
    stopAsking,
  };
}
