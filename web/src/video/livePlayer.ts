/*
 * One live picture: a reconnecting stream (liveStream.ts) played through a media source
 * (mse.ts), and the hand-over (handOver.ts) whenever another connection takes over the
 * picture. This is everything a tile does that is not drawing, in plain TypeScript against
 * small interfaces, so it is tested with stand-ins for the socket, the media source and the
 * video element (livePlayer.test.ts).
 *
 * Every connection gets a new media source, because its MP4 timeline starts at zero again.
 * A new media source means a video element that shows nothing until its first frame is
 * decoded. So a tile has two stacked video elements: the next connection is prepared in the
 * one behind, and the two change places (`onFront`) when the hand-over says so. Two kinds of
 * next connection use the element behind:
 *
 * - a reconnect of the stream on screen (a camera restart, a viewer that was too slow);
 * - another stream of the same camera (`switchTo`, `prepare`): main for a tile that was on
 *   sub, or the other way. The stream on screen keeps playing until the other one is lined
 *   up with it; if the other one cannot be played, or is not there in time, the picture stays
 *   on the stream it was on and `onSwitchFailed` says why.
 *
 * When both connections say where their time zero is on the server's clock, the hand-over
 * lines the next picture up with the one on screen and changes places without a blank frame
 * and without a step back. Each stream's timeline is anchored apart on the server, so where
 * both connections also know the camera's clock (and the two agree within
 * CLOCK_AGREEMENT_MS, which a camera that keeps one clock does), they are lined up on that. A server that does not say it gets what Task 33 did: the two change
 * places when the next element has its first picture (`loadeddata`).
 *
 * With nothing on screen there is nothing to line up with, and the server's first burst starts
 * at a keyframe that may be a whole group of pictures old. So the first picture is the live
 * moment: where the burst ends (`backlogMs`), less the live edge, decoded out of sight from that
 * keyframe (`MsePlayer`'s `startAt`); never the old keyframe shown as live and then a jump
 * (Task 37). A big stream with a long group of pictures takes long to decode that far; a
 * `leadIn` (the camera's sub stream) is shown first then, and the stream asked for takes over
 * from it by the hand-over.
 */
import { openLiveAudio, type AudioFailure, type AudioFeed } from '../audio/liveAudio';
import { canPlay, mimeType } from './codecs';
import { DeliveryLead } from './deliveryLead';
import { HandOver, type FramedVideo, type TimeSegment } from './handOver';
import { LiveStream, type LiveInit, type LiveState, type WebSocketLike } from './liveStream';
import { LIVE_EDGE_SECONDS, MsePlayer, type MediaSourceClass, type TimeRangesLike } from './mse';
import type { NetworkTally } from './statsProbe';

/**
 * A switch to another stream without a decoded picture by then is said to be slow
 * (`onSwitchFailed` with `slow`): it goes on, and the picture on screen plays on meanwhile.
 */
export const SWITCH_START_MS = 3000;
/**
 * How long a switch may take in all, lining up included, before it is given up (`timeout`). A
 * long group of pictures decoded beside other cameras on a busy page takes seconds, and a view
 * asked for main is for main (owner ruling 2026-10-16): about 30 s.
 */
export const SWITCH_LIMIT_MS = 30_000;

/** `HTMLMediaElement.HAVE_METADATA`: the element knows its tracks and takes a seek. */
const HAVE_METADATA = 1;
/**
 * Two streams whose offsets from the camera's clock differ by more than this are not taken to
 * share one clock (a camera that sends no time, or a wrong one, in its sender reports): they
 * are lined up on the server's clock instead.
 */
export const CLOCK_AGREEMENT_MS = 1000;
/** A stream prepared and never asked for is let go after this long. */
export const PREPARE_IDLE_MS = 15_000;
/**
 * The picture that was in front is released this long after the change of places, not at
 * once: the change is a re-render of the tile, and an element emptied before the other one is
 * in front shows a blank frame (measured in Chrome 155: one frame at every change).
 */
export const RETIRE_MS = 250;
/**
 * A first picture is moved to the live moment when that skips at least this much of the burst
 * (see `LiveInit.backlogMs`); a burst shorter than the live edge plus this starts at its keyframe.
 */
export const FIRST_PICTURE_SKIP_SECONDS = 0.05;
/**
 * A lead-in without a picture after this long is given up and the stream asked for starts by
 * itself. Measured: a sub lead-in shows in 27-76 ms median, 156 ms at most (Task 37).
 */
export const LEAD_IN_LIMIT_MS = 1000;

/** Why a switch to another stream gave up. */
/**
 * Why a switch to another stream gave up, or (`slow`) why it has not happened yet: the stream
 * on screen was held as long as a picture may stand still and now plays on, while the other one
 * is still being decoded. A slow switch goes on, and takes over when it can.
 */
export type SwitchFailure =
  'unsupported' | 'unavailable' | 'unreachable' | 'failed' | 'timeout' | 'slow';

/** How many stretches with their own time zero a stream keeps: shifts are rare and the buffer is a few seconds. */
const MAX_SEGMENTS = 8;

/**
 * A tile's sound (D6): every connection the tile opens while it is set gets an audio socket of
 * its own beside the video's, into a second SourceBuffer of the connection's fresh MediaSource.
 * The player adds `from`, the start of the video backlog the connection asked for (D10), so that
 * the two buffers begin together; and opens the socket again with a new `from` after the video's
 * timeline is anchored again (`shift`), whose time zero the audio socket's timeline would no
 * longer share.
 */
export interface LiveAudio {
  /** The audio socket's address with its codec (`…/live/main/audio?codec=aac`), without `from`. */
  url: string;
  /**
   * The codec the socket will send, in MSE's spelling (`mp4a.40.2`, `opus`, …): the audio buffer
   * is added with it before the video's first append, as it can no longer be once the video has
   * its metadata.
   */
  expectedCodec: string;
  /** A feed gave up (once per connection); its buffer is out and the picture plays on. */
  onFailed?: (failure: AudioFailure) => void;
  /** Whether this browser plays a type; the browser's own answer by default. For tests. */
  support?: (mime: string) => boolean;
}

/** Where both of two buffers hold media, as the element sees it; empty while either is. */
function overlap(a: TimeRangesLike | null, b: TimeRangesLike | null): TimeRangesLike {
  const spans: [number, number][] = [];
  for (let i = 0; a !== null && b !== null && i < a.length; i++) {
    for (let j = 0; j < b.length; j++) {
      const start = Math.max(a.start(i), b.start(j));
      const end = Math.min(a.end(i), b.end(j));
      if (end > start) spans.push([start, end]);
    }
  }
  spans.sort((x, y) => x[0] - y[0]);
  return {
    length: spans.length,
    start: (index) => spans[index]?.[0] ?? 0,
    end: (index) => spans[index]?.[1] ?? 0,
  };
}

/** `url` with its `from`, in Unix milliseconds. */
function audioFrom(url: string, fromMs: number): string {
  return `${url}${url.includes('?') ? '&' : '?'}from=${String(Math.round(fromMs))}`;
}

export interface LivePlayerOptions {
  /** The WebSocket address of the stream to start with. */
  url: string;
  /** Counts what the streams receive, for the stats overlay. */
  tally?: NetworkTally;
  /** The tile's two video elements. Both muted, or a browser will not let them start. */
  videos: readonly [FramedVideo, FramedVideo];
  /** `MediaSource` or its like; null where the browser has none. */
  mediaSource: MediaSourceClass | null;
  /**
   * The stream's codec when it is known before connecting (the device list has it once the
   * stream was measured). A codec this device cannot decode then never opens a socket.
   */
  codec?: string | null;
  createSocket?: (url: string) => WebSocketLike;
  /** Say every catch-up by speed, not only one behind real time (`MsePlayerOptions.deliveryLead`). For tests that feed frames in one go. */
  sayEveryCatchUp?: boolean;
  /** See `LiveStreamOptions.checkSession`. */
  checkSession?: () => Promise<boolean>;
  /** See `LiveStreamOptions.waitForStreamMs`. */
  waitForStreamMs?: number;
  /** See `LiveStreamOptions.frameIntervalMs`. */
  frameIntervalMs?: number;
  /** The state of the stream whose picture is shown, when it changes. For `unsupported` the detail is the codec, if known. */
  onState: (state: LiveState, detail?: string) => void;
  /** Which of the two videos holds the picture to show. */
  onFront: (index: 0 | 1) => void;
  /** The address whose picture is shown, when it changes. */
  onShowing?: (url: string) => void;
  /** A switch to `url` gave up; the picture stays where it was. For `unsupported` the detail is the codec. */
  onSwitchFailed?: (url: string, reason: SwitchFailure, detail?: string) => void;
  /**
   * Another stream of the camera to show first, while `url` has nothing on screen to hand over
   * from: the sub stream of a camera opened large on main. Small, it is decoded to the live
   * moment at once; `url` then takes over from it by the hand-over, as from any picture on
   * screen. A lead-in that has no picture to show is given up, and `url` starts by itself.
   */
  leadIn?: { url: string; codec: string | null };
  /**
   * The element `index` is to be hidden (true) while its first picture is decoded up to the live
   * moment, and shown again (false). Without it the element stays as it is.
   */
  onHidden?: (index: 0 | 1, hidden: boolean) => void;
  /**
   * The tile's sound, for every connection opened from now on (`setAudio` changes it with a
   * hand-over). Without it the player opens no audio socket and appends exactly what it did
   * before there was audio. The elements stay as they are: unmuting the one in front is the tile's.
   */
  audio?: LiveAudio;
}

/**
 * Added to a stream's address when the camera is to be asked for a keyframe for this connection
 * (ONVIF SetSynchronizationPoint, sent by the control host where the camera takes it). The media
 * core then starts the connection at that keyframe if it comes within a second, instead of at the
 * cached one, which may be a whole group of pictures old and takes that long to decode. Asked for
 * every other stream a picture hands over to (a switch, a prepared stream, and that stream's own
 * reconnects): decoded out of sight while another picture plays, the wait costs nothing on
 * screen. Not asked for a start with nothing on screen: there the wait would be the first picture's.
 */
export const KEYFRAME_QUERY = 'keyframe=1';

/** `url` with KEYFRAME_QUERY. */
export function askingKeyframe(url: string): string {
  return url + (url.includes('?') ? '&' : '?') + KEYFRAME_QUERY;
}

/** One stream: its address and its connection, which reconnects by itself. */
interface Line {
  url: string;
  stream: LiveStream;
  /** The last state it said. */
  state: [LiveState, string | undefined] | null;
  /** Its sound, as it was set when the line was made: its reconnects keep it. */
  audio: LiveAudio | null;
}

/** The sound of the picture on screen, as `LivePlayer.soundReading` reads it. */
export interface LiveSoundReading {
  /** What the socket sent, in MSE's spelling; null before it said. */
  codec: string | null;
  /** The rate and channels its init segment says; null before it came. */
  sampleRate: number | null;
  channels: number | null;
  /** Where the audio's own buffer ends, and the video's, in seconds of the player's timeline. */
  audioEnd: number | null;
  videoEnd: number | null;
  playhead: number;
}

interface Attached {
  player: MsePlayer;
  index: 0 | 1;
  line: Line;
  startMs: number | null;
  /** Where its time zero has been on the server's clock, from which media second (the server's shifts); empty while `startMs` is null. */
  segments: TimeSegment[];
  /** How far the camera's clock is from `startMs`'s, for this connection; null while unknown. */
  cameraOffsetMs: number | null;
  handOver: HandOver | null;
  /** Removes a `loadeddata` listener of the hand-over without times. */
  forget: (() => void) | null;
  loaded: boolean;
  /** Removes the listeners that wait for a lead-in's first picture. */
  unwatch: (() => void) | null;
  /**
   * A first picture started at the live moment (`startAt`) that is not live yet: hidden while it
   * is decoded, then behind its edge until its player has caught up. Said as "catchingUp".
   */
  catchingUp: boolean;
  /** Its player has caught up (`MsePlayer.onCaughtUp`); its element may still be hidden. */
  caughtUp: boolean;
  /** Its element is hidden (`onHidden`). */
  hidden: boolean;
  /** Its audio feed, in its media source beside the video; null without sound. */
  audio: AudioFeed | null;
}

export class LivePlayer {
  /** The stream whose picture shows (or will, as the first one). */
  private shown: Line | null = null;
  /** A stream being switched to, or prepared. */
  private incoming: Line | null = null;
  private committed = false;
  /** True when the shown stream was stopped because a switch needed the element behind. */
  private shownHalted = false;
  /** The player whose picture shows. */
  private current: Attached | null = null;
  /** The player behind `current`: a reconnect of the shown stream, or the incoming stream. */
  private next: Attached | null = null;
  private timers: ReturnType<typeof setTimeout>[] = [];
  /** The player that was in front, until RETIRE_MS after the change of places. */
  private retired: { player: MsePlayer; timer: ReturnType<typeof setTimeout> } | null = null;
  /** Where the playhead was when a stream last asked whether the picture moves, by line. */
  private marks = new WeakMap<Line, number>();
  /** While a lead-in is shown first: the stream it leads to, switched to at its first picture. */
  private leadingTo: { url: string; codec: string | null } | null = null;
  private leadInTimer: ReturnType<typeof setTimeout> | null = null;
  /** The switch already said to be slow, so that it is said once. */
  private saidSlow: Line | null = null;

  /** Low latency (`setLowLatency`): every player of this tile follows it, the ones made later too. */
  private lowLatency = false;

  constructor(private readonly options: LivePlayerOptions) {}

  /**
   * Low latency on while a person steers the camera's PTZ from this tab, off otherwise (mse.ts, PTZ_EDGE_SECONDS): the
   * picture sits closer behind the newest frame. The player on screen, the one behind it and any made later.
   */
  setLowLatency(on: boolean): void {
    this.lowLatency = on;
    this.current?.player.setLowLatency(on);
    this.next?.player.setLowLatency(on);
  }

  /** The address whose picture shows, or that is starting. */
  get showing(): string | null {
    return this.shown?.url ?? null;
  }

  /** How far behind real time the picture on screen is, in seconds (Task 73's delivery lead); null while it is not known. For the stats overlay. */
  liveLatencySeconds(): number | null {
    return this.current?.player.liveLatencySeconds() ?? null;
  }

  /**
   * The sound of the picture on screen, for the stats overlay: the codec its socket sent (MSE's
   * spelling), where its own buffer and the video's end, and the playhead, in seconds of the
   * player's timeline; null without sound. Each buffer is read on its own: the element's
   * `buffered` is only where the two overlap.
   */
  soundReading(): LiveSoundReading | null {
    const current = this.current;
    const feed = current?.audio ?? null;
    if (current === null || feed === null) return null;
    const video = current.player.buffered;
    return {
      codec: feed.codec,
      sampleRate: feed.format?.sampleRate ?? null,
      channels: feed.format?.channels ?? null,
      audioEnd: feed.bufferedEnd,
      videoEnd: video && video.length > 0 ? video.end(video.length - 1) : null,
      playhead: this.options.videos[current.index].currentTime,
    };
  }

  start(): void {
    this.startWith(true);
  }

  /** `leadIn: false` starts on the stream asked for, this once: a lead-in was given up. */
  private startWith(leadIn: boolean): void {
    this.stop();
    const { mediaSource, codec, onState } = this.options;
    if (mediaSource === null) {
      onState('unsupported');
      return;
    }
    if (typeof codec === 'string' && !canPlay(codec, mediaSource)) {
      onState('unsupported', codec);
      return;
    }
    const lead = leadIn ? this.options.leadIn : undefined;
    const first =
      lead !== undefined &&
      lead.url !== this.options.url &&
      (lead.codec === null || canPlay(lead.codec, mediaSource))
        ? lead.url
        : this.options.url;
    if (first !== this.options.url) {
      this.leadingTo = { url: this.options.url, codec: codec ?? null };
      // A lead-in is for speed: one that has not even described its stream by then is given
      // up. One whose media flows is kept until its picture or its failure: it may be decoding
      // a long group of pictures out of sight, beside others, and main from nothing is slower.
      this.leadInTimer = setTimeout(() => {
        this.leadInTimer = null;
        if (this.leadingTo === null || this.current !== null) return;
        this.startWith(false);
      }, LEAD_IN_LIMIT_MS);
    }
    // Not asked for a keyframe: a cached group decodes to a first picture in about 0.1 s for one
    // tile, and a wait for the camera would take 0.3-0.5 s (Task 49).
    this.shown = this.line(first, false);
    this.options.onShowing?.(first);
    this.shown.stream.start();
  }

  /** Closes every socket and releases both video elements and every media source. */
  stop(): void {
    this.leadingTo = null;
    if (this.leadInTimer !== null) clearTimeout(this.leadInTimer);
    this.leadInTimer = null;
    // Nothing comes back: a stream stopped for a switch stays stopped.
    this.shownHalted = false;
    this.dropIncoming();
    this.shown?.stream.stop();
    this.shown = null;
    this.shownHalted = false;
    this.release();
  }

  /**
   * Shows another stream of the camera, with a hand-over: the picture on screen stays until
   * the other one is lined up with it. `codec`, where known, spares a socket for a stream
   * this device cannot play. The address on screen cancels a switch that has not happened.
   */
  switchTo(url: string, codec: string | null = null): void {
    if (this.leadingTo !== null) {
      // The lead-in is up, or coming: it hands over to that stream itself. Another one is
      // asked for directly, from the lead-in's picture if there is one.
      if (url === this.leadingTo.url) return;
      this.leadingTo = null;
    }
    if (this.shown === null || this.current === null) {
      // Nothing on screen to keep: start over on the other stream.
      this.options.url = url;
      this.options.codec = codec;
      this.start();
      return;
    }
    if (url === this.shown.url) {
      this.dropIncoming();
      return;
    }
    if (this.incoming?.url === url) {
      if (!this.committed) this.commit();
      return;
    }
    this.begin(url, codec, true);
  }

  /**
   * Opens another stream out of sight, so that a switch to it soon after is quick. It is let
   * go by `cancelPrepared`, by a switch elsewhere, or after PREPARE_IDLE_MS.
   */
  prepare(url: string, codec: string | null = null): void {
    if (this.shown === null || this.current === null || this.committed) return;
    if (url === this.shown.url || this.incoming?.url === url) return;
    this.begin(url, codec, false);
  }

  /** Lets go of a stream that was prepared and not switched to. */
  cancelPrepared(): void {
    if (this.incoming !== null && !this.committed) this.dropIncoming();
  }

  /**
   * Turns the tile's sound on (an audio feed beside every connection from now on) or off (null).
   * MSE takes no new SourceBuffer once the element has metadata, so the change is a new pair of
   * the stream on screen, or of the one being switched to, handed over to as a quality change is
   * (D6): the picture on screen plays on until the new pair is lined up with it. A hand-over that
   * fails says so by `onSwitchFailed` with that stream's address, and the picture stays as it was.
   *
   * True when it began such a hand-over; false when none is under way for it (nothing on screen,
   * the same sound, or a lead-in, whose hand-over to the stream asked for carries the sound), and
   * then a failed switch is not the sound's.
   */
  setAudio(audio: LiveAudio | null): boolean {
    this.options.audio = audio ?? undefined;
    if (this.shown === null) return false;
    if (this.current === null) {
      // Nothing on screen yet: start over with the sound as it is now.
      this.start();
      return false;
    }
    // A stream prepared and not asked for is let go: it was made with the sound as it was, and
    // the new pair takes the element behind (`begin` drops it).
    const target = this.incoming !== null && this.committed ? this.incoming : this.shown;
    // Compared by value: a tile may build the setting anew at every render.
    if (target.audio?.url === audio?.url && target.audio?.expectedCodec === audio?.expectedCodec) {
      return false;
    }
    // A lead-in hands over to the stream asked for, which is made with the sound as set now.
    if (this.leadingTo !== null) return false;
    const codec = target.url === this.options.url ? (this.options.codec ?? null) : null;
    this.begin(target.url, codec, true);
    return true;
  }

  /** A stream to connect to; `ask`: with the camera asked for a keyframe (`KEYFRAME_QUERY`). */
  private line(url: string, ask: boolean): Line {
    const line: Line = {
      url,
      state: null,
      audio: this.options.audio ?? null,
      stream: new LiveStream({
        url: ask ? askingKeyframe(url) : url,
        tally: this.options.tally,
        createSocket: this.options.createSocket,
        checkSession: this.options.checkSession,
        waitForStreamMs: this.options.waitForStreamMs,
        frameIntervalMs: this.options.frameIntervalMs,
        onInit: (init) => this.described(line, init),
        onData: (bytes) => {
          const fed = this.fed(line);
          fed?.player.append(bytes);
          fed?.handOver?.poke();
        },
        onClock: (cameraOffsetMs) => {
          const fed = this.fed(line);
          if (fed) fed.cameraOffsetMs = cameraOffsetMs;
        },
        onShift: (startMs) => {
          // Frames after the shift are at `startMs` + t, those before it keep the zero they had: the shift is noted
          // where the buffer will end once the frames before it are in (a hand-over reads the list as it grows).
          const fed = this.fed(line);
          if (!fed) return;
          const player = fed.player;
          player.whenAppended((edge) => {
            const before = fed.startMs;
            if (before !== null) player.rebaseDeliveryLead((startMs - before) / 1000);
            fed.startMs = startMs;
            if (before !== null) fed.segments.push({ from: edge, startMs });
            if (fed.segments.length > MAX_SEGMENTS) fed.segments.shift();
            // The audio socket's time zero was the old one: a new socket on the new one. It goes on
            // from where the audio's buffer ends, if that is short of the video's (what the old
            // socket sent and was not appended is dropped), so that it leaves no hole, which would
            // stall the picture. Its moment is taken on the new time zero, as every frame after the
            // shift is: on the old one the new socket would carry the old timeline on.
            const feed = fed.audio;
            if (before !== null && line.audio !== null && feed !== null) {
              // No audio yet: from the edge, as the video goes on (an empty buffer has no hole).
              const at = Math.min(feed.bufferedEnd ?? edge, edge);
              feed.reopen(audioFrom(line.audio.url, startMs + at * 1000), at);
            }
          });
        },
        isPlaying: () => this.moved(line),
        onState: (state, detail) => {
          line.state = [state, detail];
          this.stated(line, state, detail);
        },
      }),
    };
    return line;
  }

  private begin(url: string, codec: string | null, committed: boolean): void {
    this.dropIncoming();
    const Source = this.options.mediaSource;
    if (Source === null) return;
    if (codec !== null && !canPlay(codec, Source)) {
      if (committed) this.options.onSwitchFailed?.(url, 'unsupported', codec);
      return;
    }
    // A reconnect of the stream on screen that has no picture yet gives up its element, and
    // the stream on screen stops: its last picture stays until the other one takes over.
    if (this.next !== null && this.next.line === this.shown) {
      this.dropNext();
      this.haltShown();
    }
    this.incoming = this.line(url, true);
    this.committed = false;
    if (committed) this.commit();
    else {
      this.timers.push(
        setTimeout(() => {
          this.cancelPrepared();
        }, PREPARE_IDLE_MS),
      );
    }
    this.incoming.stream.start();
  }

  private commit(): void {
    const line = this.incoming;
    if (line === null) return;
    this.committed = true;
    this.clearTimers();
    this.timers.push(
      setTimeout(() => {
        if (this.incoming === line && !(this.next?.line === line && this.next.loaded)) {
          this.slow(line);
        }
      }, SWITCH_START_MS),
      setTimeout(() => {
        if (this.incoming === line) this.giveUp(line, 'timeout');
      }, SWITCH_LIMIT_MS),
    );
    const next = this.next?.line === line ? this.next : null;
    if (next?.handOver) next.handOver.commit();
    else if (next?.loaded) this.swap(next);
  }

  private stated(line: Line, state: LiveState, detail: string | undefined): void {
    if (line === this.incoming) {
      // Before its picture is shown, a stream that cannot be had is given up on.
      const reason: SwitchFailure | null =
        state === 'unsupported'
          ? 'unsupported'
          : state === 'waiting'
            ? 'unavailable'
            : state === 'reconnecting' || state === 'signedOut'
              ? 'unreachable'
              : state === 'failed'
                ? 'failed'
                : null;
      if (reason !== null) this.giveUp(line, reason, detail);
      return;
    }
    if (line !== this.shown) return;
    if (
      this.leadingTo !== null &&
      (state === 'waiting' ||
        state === 'reconnecting' ||
        state === 'failed' ||
        state === 'unsupported')
    ) {
      // A lead-in without a picture: the stream asked for starts by itself instead, this once.
      this.startWith(false);
      return;
    }
    // Final states: nothing will play here until the tile is started again.
    if (state === 'unsupported' || state === 'signedOut') {
      this.dropIncoming();
      this.release();
    }
    // A picture not live yet is not called live (see `Attached.catchingUp`).
    if (state === 'playing' && this.current?.line === line && this.current.catchingUp) {
      this.options.onState('catchingUp');
      return;
    }
    this.options.onState(state, detail);
  }

  /** A first picture that was catching up is live now: hidden no more, and at its edge. */
  private settleCatchUp(attached: Attached): void {
    if (!attached.catchingUp || !attached.caughtUp || attached.hidden) return;
    attached.catchingUp = false;
    const said = attached.line.state;
    if (this.current === attached && said?.[0] === 'playing') this.options.onState(...said);
  }

  /** A committed switch is slow: said once per switch, and it goes on. */
  private slow(line: Line): void {
    if (line !== this.incoming || !this.committed || this.saidSlow === line) return;
    this.saidSlow = line;
    this.options.onSwitchFailed?.(line.url, 'slow');
  }

  /** A switch failed: let the other stream go, and keep (or bring back) the one on screen. */
  private giveUp(line: Line, reason: SwitchFailure, detail?: string): void {
    if (line !== this.incoming) return;
    const told = this.committed;
    this.dropIncoming();
    if (told) this.options.onSwitchFailed?.(line.url, reason, detail);
  }

  /** A connection described its stream: give it a player of its own, behind the picture. */
  private described(line: Line, init: LiveInit): boolean {
    const Source = this.options.mediaSource;
    if (Source === null || !canPlay(init.codec, Source)) return false;
    if (line === this.shown && this.incoming !== null) {
      // The stream on screen reconnected while another one is coming: the element behind is
      // the other one's. The picture on screen stays as it is until the other one takes over.
      this.haltShown();
      return true;
    }
    if (line !== this.shown && line !== this.incoming) return false;
    // A connection that ended before its picture was shown: its player never showed anything.
    this.dropNext();

    const index = this.current ? (this.current.index === 0 ? 1 : 0) : 0;
    const video = this.options.videos[index];
    // The element behind may still hold the picture before the last change of places.
    this.stopRetired();
    // Nothing on screen: the first picture is the live moment, not the burst's keyframe, which
    // may be a group of pictures old. With something on screen the hand-over lines it up.
    const cold = this.current === null;
    const ahead = init.backlogMs === null ? 0 : init.backlogMs / 1000 - LIVE_EDGE_SECONDS;
    const startAt = cold && ahead >= FIRST_PICTURE_SKIP_SECONDS ? ahead : undefined;
    const player = new MsePlayer(video, Source, {
      live: true,
      steered: !cold,
      startAt,
      // A playhead behind frames that are current (a burst after a gap) catches up without saying so (Task 73).
      deliveryLead: this.options.sayEveryCatchUp === true ? undefined : new DeliveryLead(),
      // Called only once `attached`, below, exists: after its first frames are in.
      onCaughtUp: () => {
        attached.caughtUp = true;
        this.settleCatchUp(attached);
      },
      // A picture kept patient during a slow switch fell behind: not live until it caught up.
      onCatchingUp: () => {
        attached.catchingUp = true;
        attached.caughtUp = false;
        if (this.current === attached && attached.line.state?.[0] === 'playing') {
          this.options.onState('catchingUp');
        }
      },
      onFailed: (reason) => {
        attached.audio?.close();
        // Only the player being fed can fail the stream; an old picture left standing cannot.
        if (this.fed(line)?.player === player) line.stream.fail(reason);
      },
      // After every video append: audio that cannot keep up with the picture is given up before
      // a hole in its buffer stalls the picture.
      onAppended: (edge) => {
        attached.audio?.keepUp(edge, video.currentTime);
      },
    });
    player.setLowLatency(this.lowLatency);
    const attached: Attached = {
      player,
      index,
      line,
      startMs: init.startMs,
      segments: init.startMs === null ? [] : [{ from: 0, startMs: init.startMs }],
      cameraOffsetMs: init.cameraOffsetMs,
      handOver: null,
      forget: null,
      loaded: false,
      unwatch: null,
      catchingUp: startAt !== undefined,
      caughtUp: false,
      hidden: false,
      audio: this.openAudio(line.audio, init, player),
    };
    this.marks.set(line, 0);
    void player.start(mimeType(init.codec));

    const current = this.current;
    if (current === null) {
      this.current = attached;
      this.options.onFront(index);
      this.watchFirstPicture(attached, video, startAt !== undefined);
      return true;
    }
    this.next = attached;
    const onLoaded = () => {
      attached.loaded = true;
      if (attached.handOver === null && (line === this.shown || this.committed))
        this.swap(attached);
    };
    video.addEventListener('loadeddata', onLoaded);
    attached.forget = () => {
      video.removeEventListener('loadeddata', onLoaded);
      attached.forget = null;
    };
    const lineUp = (current: Attached) => {
      if (current.startMs === null || init.startMs === null) return;
      const audio = attached.audio;
      // On the camera's clock where both know it and agree; on the server's otherwise.
      const offsets =
        current.cameraOffsetMs !== null &&
        init.cameraOffsetMs !== null &&
        Math.abs(current.cameraOffsetMs - init.cameraOffsetMs) <= CLOCK_AGREEMENT_MS
          ? [current.cameraOffsetMs, init.cameraOffsetMs]
          : [0, 0];
      attached.handOver = new HandOver({
        front: {
          video: this.options.videos[current.index],
          player: current.player,
          startMs: current.startMs + (offsets[0] ?? 0),
          segments: current.segments,
          offsetMs: offsets[0] ?? 0,
        },
        next: {
          video,
          player,
          startMs: init.startMs + (offsets[1] ?? 0),
          segments: attached.segments,
          offsetMs: offsets[1] ?? 0,
          // With sound, only where both are buffered: the sound comes after the video's burst. A
          // sound that failed was taken out of the source: the hand-over ends as a picture alone.
          playable:
            audio === null
              ? undefined
              : () =>
                  audio.failed === null
                    ? overlap(player.buffered, audio.buffered)
                    : player.buffered,
        },
        committed: line === this.shown || this.committed,
        // A reconnect: the connection before it is over. A switch: the stream on screen plays on.
        frontFed: line !== this.shown && !this.shownHalted,
        onReady: () => {
          this.swap(attached);
        },
        onOverdue: () => {
          this.slow(line);
          // The picture on screen was held, and is behind: catching up until it is live again.
          const front = this.current;
          if (front?.player.catchingUp === true) {
            front.catchingUp = true;
            front.caughtUp = false;
            if (front.line.state?.[0] === 'playing') this.options.onState('catchingUp');
          }
        },
      });
    };
    // With sound the element has its metadata only once the sound's init is in too, which comes
    // after the video has buffered; Chrome drops a seek of an element without metadata and says
    // no `seeked`, and the hand-over would wait for ever. It starts once the element has it, and
    // sends it only where the sound is buffered too (`playable`): Chrome clamps a seek to that,
    // and drops one while the sound has nothing yet (the init is in a moment before the first
    // fragment, and `loadedmetadata` can come in between).
    if (attached.audio === null || video.readyState >= HAVE_METADATA) {
      lineUp(current);
    } else {
      const onMetadata = () => {
        video.removeEventListener('loadedmetadata', onMetadata);
        // Still the stream behind the picture on screen: line it up with that picture.
        const front = this.current;
        if (this.next === attached && front !== null && front !== attached) lineUp(front);
      };
      video.addEventListener('loadedmetadata', onMetadata);
      attached.forget = () => {
        video.removeEventListener('loadeddata', onLoaded);
        video.removeEventListener('loadedmetadata', onMetadata);
        attached.forget = null;
      };
    }
    return true;
  }

  /**
   * A connection's audio feed, attached to its player's media source before the player starts, so
   * that the audio buffer is there before the video's first append. Its socket starts at the
   * connection's time zero (`startMs`, where its video backlog starts), as its timeline does. A
   * server that does not say `startMs` cannot be lined up with: no feed, and the sound fails.
   */
  private openAudio(audio: LiveAudio | null, init: LiveInit, player: MsePlayer): AudioFeed | null {
    if (audio === null) return null;
    if (init.startMs === null) {
      audio.onFailed?.('unsupported');
      return null;
    }
    const feed = openLiveAudio(audioFrom(audio.url, init.startMs), this.options.createSocket, {
      expectedCodec: audio.expectedCodec,
      support: audio.support,
      onFailed: audio.onFailed,
    });
    feed.attach(player.mediaSource);
    return feed;
  }

  /**
   * Until the first picture is decoded at the live moment the element is hidden (`onHidden`):
   * Chrome now and then draws the burst's keyframe while it decodes towards that moment (seen
   * in 1 of 144 tiles of nine opening together at a 15 s GOP). Then a lead-in hands over to the
   * stream asked for.
   */
  private watchFirstPicture(attached: Attached, video: FramedVideo, hide: boolean): void {
    if (this.leadingTo === null && !hide) return;
    const { index } = attached;
    if (hide) {
      attached.hidden = true;
      this.options.onHidden?.(index, true);
    }
    const check = () => {
      if (video.readyState < 2 || video.seeking) return;
      attached.unwatch?.();
      if (this.current !== attached) return;
      const to = this.leadingTo;
      if (to !== null && attached.line === this.shown) {
        // The lead-in has its picture: the stream asked for takes over from it.
        this.leadingTo = null;
        this.switchTo(to.url, to.codec);
      }
    };
    video.addEventListener('loadeddata', check);
    video.addEventListener('seeked', check);
    attached.unwatch = () => {
      video.removeEventListener('loadeddata', check);
      video.removeEventListener('seeked', check);
      attached.unwatch = null;
      if (!hide) return;
      attached.hidden = false;
      this.options.onHidden?.(index, false);
      this.settleCatchUp(attached);
    };
  }

  /** The next picture takes the place of the one on screen. */
  private swap(attached: Attached): void {
    if (this.next !== attached) return;
    attached.forget?.();
    // A hand-over that held the front too long changed places without lining up: the new
    // picture is behind its edge, and is not called live until it has caught up.
    const overdue = attached.handOver?.isOverdue === true;
    attached.handOver?.cancel();
    attached.handOver = null;
    const old = this.current;
    old?.unwatch?.();
    this.current = attached;
    this.next = null;
    // Gently: it plays on from where it was lined up, and catches up with its edge by speed.
    // After an overdue hand-over patiently: it may be seconds behind, and is never to jump while
    // said to be live (see MsePlayer's PATIENT_RATE).
    attached.player.steer(false, true, overdue);
    if (overdue && attached.player.markCatchingUp()) {
      attached.catchingUp = true;
      attached.caughtUp = false;
    }
    this.options.onFront(attached.index);
    // The sound goes with the picture's change of places; the old picture lingers out of sight.
    old?.audio?.close();
    if (old) this.retire(old.player);
    if (attached.line === this.incoming) {
      this.clearTimers();
      this.shown?.stream.stop();
      this.shown = attached.line;
      this.incoming = null;
      this.committed = false;
      this.saidSlow = null;
      this.shownHalted = false;
      this.options.onShowing?.(attached.line.url);
      const said = attached.line.state;
      if (said?.[0] === 'playing' && attached.catchingUp) this.options.onState('catchingUp');
      else if (said) this.options.onState(said[0], said[1]);
    }
  }

  /** The stream on screen stops; its last picture stays until the incoming one takes over. */
  private haltShown(): void {
    if (this.shown === null || this.shownHalted) return;
    this.shownHalted = true;
    this.shown.stream.stop();
    // Its sound stops with it: a stopped picture takes no more audio. A stream that comes back
    // reconnects with a feed of its own.
    if (this.current?.line === this.shown) this.current.audio?.close();
    if (this.next !== null && this.next.line === this.incoming) this.next.handOver?.frontStopped();
  }

  private fed(line: Line): Attached | null {
    if (this.next?.line === line) return this.next;
    if (this.current?.line === line) return this.current;
    return null;
  }

  private moved(line: Line): boolean {
    const fed = this.fed(line);
    if (!fed || fed.player.failed !== null) return false;
    const at = this.options.videos[fed.index].currentTime;
    const moved = at > (this.marks.get(line) ?? 0);
    this.marks.set(line, at);
    return moved;
  }

  private dropIncoming(): void {
    const line = this.incoming;
    if (line === null) return;
    this.clearTimers();
    this.incoming = null;
    this.committed = false;
    this.saidSlow = null;
    line.stream.stop();
    if (this.next?.line === line) this.dropNext();
    if (this.shownHalted && this.shown !== null) {
      // The stream on screen was stopped for the other one: it comes back, behind its last picture.
      this.shownHalted = false;
      this.shown.stream.start();
    }
  }

  private retire(player: MsePlayer): void {
    this.stopRetired();
    this.retired = {
      player,
      timer: setTimeout(() => {
        this.stopRetired();
      }, RETIRE_MS),
    };
  }

  private stopRetired(): void {
    if (this.retired === null) return;
    clearTimeout(this.retired.timer);
    this.retired.player.stop();
    this.retired = null;
  }

  private dropNext(): void {
    const next = this.next;
    if (next === null) return;
    next.forget?.();
    next.handOver?.cancel();
    next.audio?.close();
    next.player.stop();
    this.next = null;
  }

  private clearTimers(): void {
    for (const timer of this.timers) clearTimeout(timer);
    this.timers = [];
  }

  private release(): void {
    this.stopRetired();
    this.dropNext();
    this.current?.unwatch?.();
    this.current?.audio?.close();
    this.current?.player.stop();
    this.current = null;
  }
}
