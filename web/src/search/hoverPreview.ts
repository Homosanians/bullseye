import type { ApiClient } from '../api/client';
import type { RecordedSegment, StreamRole } from '../api/types';
import {
  MAX_DECODED_RATE,
  RecordedPlayer,
  type FetchBytes,
  type RecordedPlayerOptions,
} from '../video/recordedPlayer';

/*
 * Hovering an event's picture plays its action. After a short dwell
 * the grown picture loops the event from its start to its end, muted, from the camera's low
 * quality stream where it has footage there, a long event faster so that a loop takes about ten
 * seconds. It stays light: one preview in the whole app at a time, freed the moment it stops, and
 * nothing is fetched for a picture that is not previewed.
 */

/** How long the pointer or the focus rests on a picture before its preview starts. */
export const PREVIEW_DWELL_MS = 400;

/** About how long one loop of a preview takes; an event still open loops this much up to now. */
export const PREVIEW_LOOP_MS = 10_000;

/** The rates a preview plays at: the player's own speeds from 1× up to what the video decodes. */
const PREVIEW_RATES = [1, 2, 4, 8, 16].filter((rate) => rate <= MAX_DECODED_RATE);

/**
 * How fast an event of `durationMs` plays: the slowest of the player's rates that fits it in about
 * `PREVIEW_LOOP_MS` (duration / loop, rounded up to a rate), 1× for a short one and at most the
 * fastest the video decodes.
 */
export function previewRate(durationMs: number): number {
  const wanted = durationMs / PREVIEW_LOOP_MS;
  return PREVIEW_RATES.find((rate) => rate >= wanted) ?? MAX_DECODED_RATE;
}

/** What a preview plays: a camera's footage from `fromMs` to `toMs`, at `rate`. */
export interface PreviewClip {
  cameraId: string;
  fromMs: number;
  toMs: number;
  rate: number;
}

/**
 * The clip of an event: exactly its start to its end, with no pre-roll and no post-roll. An event
 * still open loops its last `PREVIEW_LOOP_MS` up to `nowMs`, at 1×. None for an event of no camera.
 */
export function previewClipOf(
  event: { cameraId: string | null; start: string; end: string | null },
  nowMs: number,
): PreviewClip | null {
  if (event.cameraId === null) return null;
  const startMs = Date.parse(event.start);
  if (event.end === null) {
    const toMs = Math.max(startMs, nowMs);
    return {
      cameraId: event.cameraId,
      fromMs: Math.max(startMs, toMs - PREVIEW_LOOP_MS),
      toMs,
      rate: 1,
    };
  }
  const endMs = Math.max(startMs, Date.parse(event.end));
  return {
    cameraId: event.cameraId,
    fromMs: startMs,
    toMs: endMs,
    rate: previewRate(endMs - startMs),
  };
}

// ---------- One preview at a time ----------

let active: { id: string; stop: () => void } | null = null;

/** The picture whose preview plays now, or null. */
export function activePreview(): string | null {
  return active?.id ?? null;
}

/** `id` previews now: the one that did stops first (`stop` is how this one is stopped in turn). */
export function claimPreview(id: string, stop: () => void): void {
  const last = active;
  active = { id, stop };
  if (last && last.id !== id) last.stop();
}

/** `id` stops previewing; nothing changes when another one previews now. */
export function releasePreview(id: string): void {
  if (active?.id !== id) return;
  const last = active;
  active = null;
  last.stop();
}

/** For tests: no preview plays. */
export function resetPreviewForTests(): void {
  active = null;
}

// ---------- The player of a preview ----------

/** The part of a recorded player a preview uses. */
export interface PreviewPlayer {
  seek(timeMs: number): Promise<void>;
  setRate(rate: number): void;
  stop(): void;
}

export type PreviewPlayerFactory = (options: RecordedPlayerOptions) => PreviewPlayer;

const recordedPlayer: PreviewPlayerFactory = (options) => new RecordedPlayer(options);

/** Whether a segment holds any of `fromMs`..`toMs`; one being written runs on to now. */
function overlaps(segment: RecordedSegment, fromMs: number, toMs: number): boolean {
  const startMs = Date.parse(segment.start);
  const endMs = segment.open ? Infinity : startMs + segment.durationMs;
  return startMs < toMs && endMs > fromMs;
}

/** States after which a preview cannot play: it ends, and the still stays. */
const DEAD_STATES = new Set(['failed', 'unsupported', 'nothing']);

/**
 * Plays `clip` in `video` in a loop, through the recorded player's own clip path: the low quality
 * stream (sub) where it has footage in the clip, otherwise the main one; muted, no sound asked
 * for, and no footage outside the clip ever listed or fetched. `onShown` once the video has its
 * first frame (the still stays under it until then); `onGone` when the clip cannot play (no
 * recording, no access, a failure), the still then staying. `stop` frees the player at once.
 */
export function playPreview({
  api,
  video,
  clip,
  fetchBytes,
  onShown,
  onGone,
  createPlayer = recordedPlayer,
}: {
  api: Pick<ApiClient, 'listSegments' | 'segmentUrl'>;
  video: HTMLVideoElement;
  clip: PreviewClip;
  fetchBytes?: FetchBytes;
  onShown: () => void;
  onGone: () => void;
  createPlayer?: PreviewPlayerFactory;
}): { stop: () => void } {
  // An object, so that a check after an await reads it again (a stop may come meanwhile).
  const run = { over: false };
  let player: PreviewPlayer | null = null;
  video.muted = true;
  video.playsInline = true;

  const list = async (role: StreamRole, fromMs: number, toMs: number) => {
    const from = Math.max(fromMs, clip.fromMs);
    const to = Math.min(toMs, clip.toMs);
    if (from >= to) return [];
    const found = await api.listSegments(clip.cameraId, {
      stream: role,
      from: new Date(from).toISOString(),
      to: new Date(to).toISOString(),
    });
    return found.filter((segment) => overlaps(segment, from, to));
  };

  const stop = () => {
    run.over = true;
    player?.stop();
    player = null;
  };
  const gone = () => {
    if (run.over) return;
    stop();
    onGone();
  };

  void (async () => {
    let role: StreamRole = 'sub';
    try {
      if ((await list('sub', clip.fromMs, clip.toMs)).length === 0) {
        role = 'main';
        if (run.over) return;
        if ((await list('main', clip.fromMs, clip.toMs)).length === 0) {
          gone();
          return;
        }
      }
    } catch {
      gone();
      return;
    }
    if (run.over) return;
    let restarting = false;
    const loop = () => {
      if (restarting || !player) return;
      restarting = true;
      void player.seek(clip.fromMs).finally(() => {
        restarting = false;
      });
    };
    const made = createPlayer({
      video,
      // The still is the held picture: the player lets it go with the video's first frame.
      holdingPicture: true,
      holdPicture: (on) => {
        if (!on && !run.over) onShown();
      },
      segments: (fromMs, toMs) => list(role, fromMs, toMs),
      url: (segment) => api.segmentUrl(clip.cameraId, role, segment.start),
      fetchBytes,
      // The whole clip stays in the buffer (the byte budget still caps it): a loop seeks within
      // it and fetches nothing again.
      limits: { keepBehindSeconds: Math.ceil((clip.toMs - clip.fromMs) / 1000) + 1 },
      onState: (state) => {
        if (run.over) return;
        if (DEAD_STATES.has(state)) gone();
        else if (state === 'ended' || state === 'caughtUp') loop();
      },
      onTime: (timeMs) => {
        if (!run.over && timeMs >= clip.toMs) loop();
      },
    });
    player = made;
    made.setRate(clip.rate);
    restarting = true;
    void made.seek(clip.fromMs).finally(() => {
      restarting = false;
    });
  })();

  return { stop };
}
