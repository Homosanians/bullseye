/*
 * One live picture: a reconnecting stream (liveStream.ts) played through a media source
 * (mse.ts). This is everything a tile does that is not drawing, in plain TypeScript against
 * small interfaces, so it is tested with stand-ins for the socket, the media source and the
 * video element (livePlayer.test.ts).
 *
 * Every connection gets a new media source, because its MP4 timeline starts at zero again.
 * A new media source means a video element that shows nothing until its first frame is
 * decoded. So a tile has two stacked video elements: the next connection is prepared in the
 * one behind, and the two change places when its first picture is there (`onFront`). The last
 * picture of the connection before stays until then; nothing flashes when a camera restarts.
 */
import { canPlay, mimeType } from './codecs';
import { LiveStream, type LiveInit, type LiveState, type WebSocketLike } from './liveStream';
import { MsePlayer, type MediaSourceClass, type VideoLike } from './mse';

export interface LivePlayerOptions {
  /** The WebSocket address of the stream. */
  url: string;
  /** The tile's two video elements. Both muted, or a browser will not let them start. */
  videos: readonly [VideoLike, VideoLike];
  /** `MediaSource` or its like; null where the browser has none. */
  mediaSource: MediaSourceClass | null;
  /**
   * The stream's codec when it is known before connecting (the device list has it once the
   * stream was measured). A codec this device cannot decode then never opens a socket.
   */
  codec?: string | null;
  createSocket?: (url: string) => WebSocketLike;
  /** See `LiveStreamOptions.checkSession`. */
  checkSession?: () => Promise<boolean>;
  /** See `LiveStreamOptions.waitForStreamMs`. */
  waitForStreamMs?: number;
  /** See `LiveStreamOptions.frameIntervalMs`. */
  frameIntervalMs?: number;
  /** The state to show, when it changes. For `unsupported` the detail is the codec, if known. */
  onState: (state: LiveState, detail?: string) => void;
  /** Which of the two videos holds the picture to show. */
  onFront: (index: 0 | 1) => void;
}

interface Attached {
  player: MsePlayer;
  index: 0 | 1;
}

export class LivePlayer {
  private stream: LiveStream | null = null;
  /** The player whose picture shows. */
  private current: Attached | null = null;
  /** The player of a newer connection, behind `current` until its first picture is decoded. */
  private next: Attached | null = null;
  private forget: (() => void) | null = null;
  /** Where the playhead was when the stream last asked whether the picture moves. */
  private mark = 0;

  constructor(private readonly options: LivePlayerOptions) {}

  start(): void {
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
    this.stream = new LiveStream({
      url: this.options.url,
      createSocket: this.options.createSocket,
      checkSession: this.options.checkSession,
      waitForStreamMs: this.options.waitForStreamMs,
      frameIntervalMs: this.options.frameIntervalMs,
      onInit: (init) => this.begin(init, mediaSource),
      onData: (bytes) => {
        (this.next ?? this.current)?.player.append(bytes);
      },
      isPlaying: () => this.moved(),
      onState: (state, detail) => {
        // Final states: nothing will play here until the tile is started again.
        if (state === 'unsupported' || state === 'signedOut') this.release();
        onState(state, detail);
      },
    });
    this.stream.start();
  }

  /** Closes the socket and releases both video elements and every media source. */
  stop(): void {
    this.stream?.stop();
    this.stream = null;
    this.release();
  }

  /** A connection described its stream: give it a player of its own. */
  private begin(init: LiveInit, Source: MediaSourceClass): boolean {
    if (!canPlay(init.codec, Source)) return false;
    // A connection that ended before its first picture: its player never showed anything.
    this.dropNext();

    const index = this.current ? (this.current.index === 0 ? 1 : 0) : 0;
    const video = this.options.videos[index];
    const stream = this.stream;
    const player = new MsePlayer(video, Source, {
      live: true,
      onFailed: (reason) => {
        // Only the player being fed can fail the stream; an old picture left standing cannot.
        if ((this.next ?? this.current)?.player === player) stream?.fail(reason);
      },
    });
    const attached: Attached = { player, index };
    this.mark = 0;
    void player.start(mimeType(init.codec));

    if (this.current === null) {
      this.current = attached;
      this.options.onFront(index);
      return true;
    }
    this.next = attached;
    const onPicture = () => {
      this.forget?.();
      if (this.next !== attached) return;
      this.current?.player.stop();
      this.current = attached;
      this.next = null;
      this.options.onFront(index);
    };
    video.addEventListener('loadeddata', onPicture);
    this.forget = () => {
      video.removeEventListener('loadeddata', onPicture);
      this.forget = null;
    };
    return true;
  }

  private moved(): boolean {
    const fed = this.next ?? this.current;
    if (!fed || fed.player.failed !== null) return false;
    const at = this.options.videos[fed.index].currentTime;
    const moved = at > this.mark;
    this.mark = at;
    return moved;
  }

  private dropNext(): void {
    this.forget?.();
    this.next?.player.stop();
    this.next = null;
  }

  private release(): void {
    this.dropNext();
    this.current?.player.stop();
    this.current = null;
  }
}
