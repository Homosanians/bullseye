/*
 * A tile's live sound: the box's audio socket fed into an audio SourceBuffer of the tile's
 * MediaSource, beside its video one.
 *
 * The socket (`GET devices/{id}/live/{stream}/audio`) sends:
 *   1. a text message {"type":"audio-init","codec":"mp4a.40.2"}, the codec in MSE's spelling;
 *   2. one binary message, the audio init segment;
 *   3. binary fragments of about 100 ms; between them, text {"type":"alive"} and
 *      {"type":"audio-gap"} (the camera's audio broke off and the server goes on from its next
 *      frame, silence filling the hole: the feed keeps going).
 * It closes with LiveSession's codes, and 4004 (the stream has no audio) or 4005 (the box cannot
 * serve that codec), which this browser can do nothing about: 'unsupported'.
 *
 * The feed never reconnects: every connection starts a new timeline, and a tile that wants its
 * sound again opens a new pair through its hand-over. It gives up (`failed`) when:
 * - 'unsupported': the box refused the codec, or this browser does not play what came;
 * - 'socket': the connection ended for any other reason;
 * - 'behind': its buffered end stayed BEHIND_GIVE_UP_SECONDS behind the video's for as long again
 *   (see `keepUp`). A hole in an audio buffer stalls the video in every browser (the spike, V2),
 *   so sound that cannot keep up is dropped and the picture plays on. The second of grace is for
 *   the start: the video's burst goes into its buffer before the audio socket has answered.
 * On giving up it closes the socket and takes its SourceBuffer out of the MediaSource, where the
 * browser has `removeSourceBuffer`, so the video is not held at the audio's end. Its owner still
 * hands the tile back to video only (D6) when the tile's sound is no longer on.
 */
import type { MediaSourceInstance, SourceBufferLike, TimeRangesLike } from '../video/mse';
import { LIVE_KEEP_SECONDS, LIVE_TRIM_SLACK_SECONDS, MAX_LIVE_QUEUE_BYTES } from '../video/mse';
import type { WebSocketLike } from '../video/liveStream';
import { audioMime, browserPlays, mseCodec } from './audioSupport';

/**
 * Audio whose buffer ends this far or more behind the video's, and still does this long after (in
 * seconds of real time), is given up.
 */
export const BEHIND_GIVE_UP_SECONDS = 1;
/** The stream has no audio. */
export const CLOSE_NO_AUDIO = 4004;
/** The box cannot serve the codec asked for. */
export const CLOSE_CODEC_REFUSED = 4005;

export type AudioFailure = 'unsupported' | 'socket' | 'behind';

/** What of a MediaSource the feed uses: the player's, and the browser's way to take a buffer out. */
export type AudioMediaSource = MediaSourceInstance & {
  removeSourceBuffer?(buffer: SourceBufferLike): void;
};

export interface AudioFeed {
  /** Adds an audio SourceBuffer; call before the first video append. */
  attach(mediaSource: AudioMediaSource): void;
  /** Where the audio buffered ends, in seconds of the timeline; null before any audio. */
  readonly bufferedEnd: number | null;
  /** What the audio buffer holds, in seconds of the timeline; null before it exists. */
  readonly buffered: TimeRangesLike | null;
  /** The codec the feed takes, in MSE's spelling: the socket's `audio-init`, or the one expected before it. */
  readonly codec: string | null;
  /** The rate and channels the socket's init segment says; null before it came. */
  readonly format: { sampleRate: number; channels: number } | null;
  readonly failed: AudioFailure | null;
  /**
   * The player says where its video buffered ends, after each video append. Audio that has fallen
   * BEHIND_GIVE_UP_SECONDS behind it, or never came while the video moved on that far, and is
   * still that far behind BEHIND_GIVE_UP_SECONDS later, is given up. So is audio whose buffer has
   * a hole after `playhead` (the video's current time; any hole when it is not given): the picture
   * would stall at it.
   */
  keepUp(videoBufferedEnd: number, playhead?: number): void;
  /**
   * The video's timeline was anchored again (the server's `shift`): the feed's socket is replaced
   * by one at `url`, whose own timeline starts at `offsetSeconds` of the buffer's: at most where
   * the buffer ends, so that no hole is left. The buffer stays:
   * MSE takes no new one once the video has metadata. What the old socket sent and was not
   * appended yet is dropped.
   */
  reopen(url: string, offsetSeconds: number): void;
  close(): void;
}

export interface LiveAudioOptions {
  /** The codec expected (MSE's spelling), so `attach` can add the buffer before `audio-init` comes. */
  expectedCodec?: string;
  /** Whether this browser plays a type; the browser's own answer by default. */
  support?: (mime: string) => boolean;
  /** Called once, when the feed gives up. */
  onFailed?: (failure: AudioFailure) => void;
}

/** The audio sample entries an init segment may carry (ISO/IEC 14496-12 AudioSampleEntry). */
const SAMPLE_ENTRIES = new Set(['mp4a', 'Opus', 'fLaC', 'alaw', 'ulaw']);

/**
 * The rate and channel count an audio init segment says, read from its sample entry: the
 * channelcount 24 bytes into the box and the 16.16 samplerate 32 bytes in; null when the bytes
 * hold no sample entry (a media fragment).
 */
export function audioInitFormat(
  bytes: ArrayBuffer,
): { sampleRate: number; channels: number } | null {
  const view = new DataView(bytes);
  for (let at = 4; at + 32 <= view.byteLength; at++) {
    const type = String.fromCharCode(
      view.getUint8(at),
      view.getUint8(at + 1),
      view.getUint8(at + 2),
      view.getUint8(at + 3),
    );
    if (!SAMPLE_ENTRIES.has(type)) continue;
    const start = at - 4;
    if (view.getUint32(start) < 36) continue;
    const channels = view.getUint16(start + 24);
    const sampleRate = view.getUint32(start + 32) >>> 16;
    if (channels > 0 && sampleRate > 0) return { sampleRate, channels };
  }
  return null;
}

/** Opens a stream's audio socket. Nothing is buffered until `attach`. */
export function openLiveAudio(
  url: string,
  socketFactory: (url: string) => WebSocketLike = (address) =>
    new WebSocket(address) as WebSocketLike,
  options: LiveAudioOptions = {},
): AudioFeed {
  return new LiveAudioFeed(url, socketFactory, options);
}

/** A new timeline origin for what follows in the queue (`reopen`). */
interface Offset {
  offset: number;
}

class LiveAudioFeed implements AudioFeed {
  failed: AudioFailure | null = null;
  codec: string | null = null;
  format: { sampleRate: number; channels: number } | null = null;
  /** The next binary message is an init segment: the first after each `audio-init`. */
  private initDue = false;
  private socket: WebSocketLike;
  private readonly support: (mime: string) => boolean;
  private mime: string | null = null;
  private source: AudioMediaSource | null = null;
  private buffer: SourceBufferLike | null = null;
  private queue: (ArrayBuffer | Offset)[] = [];
  private queuedBytes = 0;
  private removing = false;
  private closed = false;
  /** The video's end when the player first asked and no audio was buffered: where audio was due. */
  private dueFrom: number | null = null;
  /** Since when (Date.now()) the audio has been BEHIND_GIVE_UP_SECONDS behind; null while it is not. */
  private behindSince: number | null = null;
  private readonly onUpdateEnd = () => {
    this.removing = false;
    this.pump();
  };
  private readonly onBufferError = () => {
    this.fail('unsupported');
  };
  private readonly onSourceOpen = () => {
    this.source?.removeEventListener('sourceopen', this.onSourceOpen);
    this.addBuffer();
  };

  constructor(
    url: string,
    private readonly socketFactory: (url: string) => WebSocketLike,
    private readonly options: LiveAudioOptions,
  ) {
    this.support = options.support ?? browserPlays;
    if (options.expectedCodec !== undefined) this.takeCodec(options.expectedCodec);
    this.socket = this.connect(url);
  }

  private connect(url: string): WebSocketLike {
    const socket = this.socketFactory(url);
    socket.binaryType = 'arraybuffer';
    socket.onmessage = (event) => {
      this.receive(event.data);
    };
    socket.onclose = (event) => {
      if (this.closed) return;
      this.fail(
        event.code === CLOSE_NO_AUDIO || event.code === CLOSE_CODEC_REFUSED
          ? 'unsupported'
          : 'socket',
      );
    };
    return socket;
  }

  get buffered(): TimeRangesLike | null {
    // Once over, the buffer may have been taken out of its source: reading it would throw.
    if (this.closed) return null;
    return this.buffer?.buffered ?? null;
  }

  get bufferedEnd(): number | null {
    const ranges = this.buffered;
    if (!ranges || ranges.length === 0) return null;
    return ranges.end(ranges.length - 1);
  }

  attach(mediaSource: AudioMediaSource): void {
    if (this.closed || this.source !== null) return;
    this.source = mediaSource;
    if (mediaSource.readyState === 'open') this.addBuffer();
    else mediaSource.addEventListener('sourceopen', this.onSourceOpen);
  }

  keepUp(videoBufferedEnd: number, playhead = Number.NEGATIVE_INFINITY): void {
    if (this.closed) return;
    if (this.holeAhead(playhead)) {
      this.fail('behind');
      return;
    }
    let audioEnd = this.bufferedEnd;
    if (audioEnd === null) {
      this.dueFrom ??= videoBufferedEnd;
      audioEnd = this.dueFrom;
    }
    if (videoBufferedEnd - audioEnd < BEHIND_GIVE_UP_SECONDS) {
      this.behindSince = null;
      return;
    }
    const now = Date.now();
    this.behindSince ??= now;
    if (now - this.behindSince >= BEHIND_GIVE_UP_SECONDS * 1000) this.fail('behind');
  }

  /**
   * A hole in the audio buffer that the playhead has still to cross: the picture would stall
   * there, whatever made it. The browser has joined what is close enough to play across already.
   */
  private holeAhead(playhead: number): boolean {
    const ranges = this.buffer?.buffered;
    if (!ranges) return false;
    for (let index = 1; index < ranges.length; index++) {
      if (ranges.start(index) > ranges.end(index - 1) && ranges.start(index) > playhead) {
        return true;
      }
    }
    return false;
  }

  reopen(url: string, offsetSeconds: number): void {
    if (this.closed) return;
    const old = this.socket;
    old.onmessage = null;
    old.onclose = null;
    old.close();
    this.queue = [{ offset: offsetSeconds }];
    this.queuedBytes = 0;
    this.socket = this.connect(url);
    this.pump();
  }

  close(): void {
    if (this.closed) return;
    this.closed = true;
    this.stop();
  }

  private receive(data: unknown) {
    if (this.closed) return;
    if (typeof data === 'string') {
      this.receiveText(data);
      return;
    }
    if (!(data instanceof ArrayBuffer)) return;
    if (this.initDue) {
      this.initDue = false;
      this.format = audioInitFormat(data) ?? this.format;
    }
    this.queue.push(data);
    this.queuedBytes += data.byteLength;
    // Fragments piling up unappended are audio that cannot keep up.
    if (this.queuedBytes > MAX_LIVE_QUEUE_BYTES) this.fail('behind');
    else this.pump();
  }

  private receiveText(text: string) {
    let message: { type?: unknown; codec?: unknown };
    try {
      message = JSON.parse(text) as typeof message;
    } catch {
      return;
    }
    // 'alive' and 'audio-gap' need nothing: the server fills the hole with silence.
    if (message.type !== 'audio-init') return;
    if (typeof message.codec !== 'string' || !this.takeCodec(message.codec)) {
      this.fail('unsupported');
      return;
    }
    this.initDue = true;
    if (this.buffer === null) this.addBuffer();
  }

  /** Learns the codec; false when this browser does not play it. A buffer made for another one changes type. */
  private takeCodec(codec: string): boolean {
    const mse = mseCodec(codec);
    if (mse === null || !this.support(audioMime(mse))) return false;
    const mime = audioMime(mse);
    if (this.buffer !== null && this.mime !== null && this.mime !== mime) {
      try {
        this.buffer.changeType(mime);
      } catch {
        return false;
      }
    }
    this.mime = mime;
    this.codec = mse;
    return true;
  }

  private addBuffer() {
    const source = this.source;
    if (this.closed || source === null || this.buffer !== null || this.mime === null) return;
    if (source.readyState !== 'open') return;
    try {
      this.buffer = source.addSourceBuffer(this.mime);
    } catch {
      // Too late (the video has its metadata) or a type the browser turned down after all.
      this.fail('unsupported');
      return;
    }
    this.buffer.addEventListener('updateend', this.onUpdateEnd);
    this.buffer.addEventListener('error', this.onBufferError);
    this.pump();
  }

  private pump() {
    const buffer = this.buffer;
    if (this.closed || buffer === null || buffer.updating) return;
    if (this.trim(buffer)) return;
    let next = this.queue.shift();
    while (next !== undefined && !(next instanceof ArrayBuffer)) {
      try {
        buffer.timestampOffset = next.offset;
      } catch {
        this.fail('unsupported');
        return;
      }
      next = this.queue.shift();
    }
    if (!next) return;
    this.queuedBytes -= next.byteLength;
    try {
      buffer.appendBuffer(next);
    } catch {
      this.fail('unsupported');
    }
  }

  /** Drops what is long played, as the video's buffer does; true when a removal started. */
  private trim(buffer: SourceBufferLike): boolean {
    if (this.removing) return false;
    const ranges = buffer.buffered;
    if (ranges.length === 0) return false;
    const start = ranges.start(0);
    const end = ranges.end(ranges.length - 1);
    if (end - start <= LIVE_KEEP_SECONDS + LIVE_TRIM_SLACK_SECONDS) return false;
    try {
      buffer.remove(start, end - LIVE_KEEP_SECONDS);
    } catch {
      return false;
    }
    this.removing = true;
    return true;
  }

  private fail(failure: AudioFailure) {
    if (this.closed) return;
    this.failed = failure;
    this.closed = true;
    this.stop();
    const source = this.source;
    const buffer = this.buffer;
    if (source !== null && buffer !== null && source.removeSourceBuffer) {
      try {
        if (buffer.updating) buffer.abort();
        source.removeSourceBuffer(buffer);
      } catch {
        // The source has ended or moved on: nothing holds the video any more.
      }
    }
    this.options.onFailed?.(failure);
  }

  private stop() {
    this.socket.onmessage = null;
    this.socket.onclose = null;
    this.socket.close();
    this.queue = [];
    this.queuedBytes = 0;
    this.source?.removeEventListener('sourceopen', this.onSourceOpen);
    this.buffer?.removeEventListener('updateend', this.onUpdateEnd);
    this.buffer?.removeEventListener('error', this.onBufferError);
  }
}
