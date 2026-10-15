import { useContext, useEffect, useId, useMemo, useRef, useState, type RefObject } from 'react';
import { useApi } from '../api/context';
import type { StreamRole } from '../api/types';
import { SegmentedControl } from '../components/SegmentedControl';
import { StatusDot, type StatusTone } from '../components/StatusDot';
import { canPlay, codecName, mediaSourceClass } from '../video/codecs';
import { LiveGridContext, LiveSocketContext } from '../video/context';
import { Lingering, OFFLINE_RETRY_MS, type ConnectionSlots } from '../video/liveGrid';
import { LivePlayer } from '../video/livePlayer';
import type { LiveState } from '../video/liveStream';
import styles from './screens.module.css';

export interface LiveTileProps {
  deviceId: string;
  name: string;
  stream: StreamRole;
  /** Another socket address than the device's live stream: an adoption's preview. */
  url?: string;
  /** The stream's codec where the device list knows it: one this device cannot play opens no socket. */
  codec?: string | null;
  /**
   * True for a camera the box has as offline. The tile connects all the same, because the
   * socket knows first when the camera is back, but asks only every OFFLINE_RETRY_MS; until
   * a picture comes it says "Offline".
   */
  offline?: boolean;
  /**
   * The stream's frames per second where the device list knows them, so that a slow camera
   * is not called stalled between two of its frames.
   */
  frameRate?: number | null;
  /** The tile's place in the grid. When there are more tiles than places, the first ones play. */
  order?: number;
  /** The streams the camera has. With two, and `onStreamChange`, the tile has a switch. */
  streams?: readonly StreamRole[];
  onStreamChange?: (stream: StreamRole) => void;
  /** Where the camera's name leads: its camera view with the timeline. */
  href?: string;
  /** The tooltip of that link; "Recordings of …" unless given. */
  linkTitle?: string;
  /** Another view plays this camera (the side panel): the tile lets go of its stream and its place, and says so. */
  held?: boolean;
  /** False where a title above already names the camera: the name is then read out only. */
  showName?: boolean;
}

/** What a tile can be doing: the stream's states, or not playing because of where the tile is. */
export type TileState = LiveState | 'paused' | 'limit' | 'held';

interface Words {
  /** The state in a word or three, always shown beside the camera's name. */
  label: string;
  /** What the user needs to know beyond that, in the middle of the tile. */
  explanation?: string;
  tone: StatusTone;
}

const STREAM_LABEL: Record<StreamRole, string> = { sub: 'Sub', main: 'Main' };

/** The states that end a stream for good: nothing plays until the tile is given another stream. */
function isFinal(state: LiveState): boolean {
  return state === 'unsupported' || state === 'signedOut';
}

function describe(
  state: TileState,
  detail: string | undefined,
  places: number,
  offline: boolean,
): Words {
  if (offline && (state === 'connecting' || state === 'waiting' || state === 'reconnecting')) {
    return { label: 'Offline', tone: 'danger' };
  }
  switch (state) {
    case 'playing':
      return { label: 'Live', tone: 'success' };
    case 'stalled':
      return { label: 'No signal', tone: 'warning' };
    case 'reconnecting':
      return { label: 'Reconnecting…', tone: 'warning' };
    case 'waiting':
      return { label: 'Waiting for camera', tone: 'warning' };
    case 'failed':
      return {
        label: 'Cannot play',
        explanation: 'The browser could not play this video. Trying again.',
        tone: 'danger',
      };
    case 'unsupported':
      return {
        label: 'Cannot play',
        explanation:
          detail === undefined
            ? 'This browser cannot play live video.'
            : `This device cannot play this camera's video (${codecName(detail)}).`,
        tone: 'danger',
      };
    case 'signedOut':
      return {
        label: 'Signed out',
        explanation: 'Sign in again to see this camera.',
        tone: 'danger',
      };
    case 'paused':
      return { label: 'Paused', tone: 'warning' };
    case 'limit':
      return {
        label: 'Not playing',
        explanation: `${places} cameras play at once on this page. This one starts when another leaves the screen.`,
        tone: 'warning',
      };
    case 'held':
      return { label: 'Shown in the panel', tone: 'neutral' };
    case 'connecting':
      return { label: 'Connecting…', tone: 'warning' };
  }
}

/**
 * Whether the element is on screen in a tab that is showing: null until that is known, then
 * true after a short wait on screen and false after a longer one off it (see `Lingering`).
 */
function useOnScreen(element: RefObject<Element | null>): boolean | null {
  const [onScreen, setOnScreen] = useState<boolean | null>(null);

  useEffect(() => {
    const node = element.current;
    if (!node) return;
    const lingering = new Lingering(setOnScreen);
    // Where the browser cannot say what is in view, everything counts as in view.
    let inView = typeof IntersectionObserver === 'undefined';
    const update = () => {
      const wanted = inView && document.visibilityState !== 'hidden';
      lingering.set(wanted);
      // A tile that starts out of view is paused at once; there is nothing to linger for.
      if (!wanted) setOnScreen((known) => known ?? false);
    };
    const observer =
      typeof IntersectionObserver === 'undefined'
        ? null
        : new IntersectionObserver((entries) => {
            inView = entries.at(-1)?.isIntersecting ?? false;
            update();
          });
    observer?.observe(node);
    if (!observer) update();
    document.addEventListener('visibilitychange', update);
    return () => {
      observer?.disconnect();
      document.removeEventListener('visibilitychange', update);
      lingering.dispose();
    };
  }, [element]);

  return onScreen;
}

/** A place among the grid's simultaneous streams: null until asked, then whether the tile has one. */
function usePlace(
  wanted: boolean,
  slots: ConnectionSlots | undefined,
  order: number,
): boolean | null {
  const [granted, setGranted] = useState<boolean | null>(null);
  // The order as it is when the tile asks. A camera added before this one later on does not
  // make a playing tile ask again.
  const asked = useRef(order);
  useEffect(() => {
    asked.current = order;
  }, [order]);

  useEffect(() => {
    if (!wanted || !slots) return;
    const release = slots.request(setGranted, asked.current);
    return () => {
      release();
      setGranted(null);
    };
  }, [wanted, slots]);

  if (!slots) return wanted;
  return wanted ? granted : null;
}

/**
 * One live picture: a stream over a WebSocket, played through Media Source Extensions. All of
 * that is `LivePlayer`; the tile decides when it runs (on screen, and within the grid's limit)
 * and says in words what it is doing.
 */
export function LiveTile({
  deviceId,
  name,
  stream,
  url,
  codec = null,
  offline = false,
  frameRate = null,
  order = 0,
  streams,
  onStreamChange,
  href,
  linkTitle,
  held = false,
  showName = true,
}: LiveTileProps) {
  const api = useApi();
  const createSocket = useContext(LiveSocketContext);
  const grid = useContext(LiveGridContext);
  const figure = useRef<HTMLElement>(null);
  const first = useRef<HTMLVideoElement>(null);
  const second = useRef<HTMLVideoElement>(null);
  const captionId = useId();
  const address = url ?? api.liveUrl(deviceId, stream);

  const [live, setLive] = useState<{ address: string; state: LiveState; detail?: string } | null>(
    null,
  );
  const [front, setFront] = useState<0 | 1>(0);
  const shown = live?.address === address ? live : null;

  // A tile that cannot play, or whose stream ended for good, takes no place from one that can.
  const playable = useMemo(() => {
    const Source = mediaSourceClass();
    return Source !== null && (codec === null || canPlay(codec, Source));
  }, [codec]);
  const ended = shown !== null && isFinal(shown.state);
  const onScreen = useOnScreen(figure);
  const place = usePlace(onScreen === true && playable && !ended && !held, grid?.slots, order);
  const plays = onScreen === true && place === true;
  const checkSession = grid?.checkSession;

  // What the device list knows about the stream is read when a player starts. The list learns
  // it after the stream began (a camera just added), and that must not restart a playing tile:
  // the player checks the codec itself when the stream describes itself.
  const known = useRef({ codec, frameRate });
  useEffect(() => {
    known.current = { codec, frameRate };
  }, [codec, frameRate]);

  useEffect(() => {
    const videos = [first.current, second.current] as const;
    if (!plays || !videos[0] || !videos[1]) return;
    const player = new LivePlayer({
      url: address,
      videos: [videos[0], videos[1]],
      mediaSource: mediaSourceClass(),
      codec: known.current.codec,
      createSocket,
      checkSession,
      waitForStreamMs: offline ? OFFLINE_RETRY_MS : undefined,
      frameIntervalMs:
        known.current.frameRate !== null && known.current.frameRate > 0
          ? 1000 / known.current.frameRate
          : undefined,
      onState: (state, detail) => {
        setLive({ address, state, detail });
      },
      onFront: setFront,
    });
    player.start();
    return () => {
      player.stop();
      // What ended for good stays said; anything else starts over with the next player.
      setLive((last) => (last !== null && isFinal(last.state) ? last : null));
    };
  }, [plays, address, offline, createSocket, checkSession]);

  let state: TileState = 'connecting';
  if (held) state = 'held';
  else if (!playable) state = 'unsupported';
  else if (shown !== null && ended) state = shown.state;
  else if (onScreen === false) state = 'paused';
  // Only a grid has a limit; a tile on its own waits only for its short delay on screen.
  else if (place === false && grid !== null) state = 'limit';
  else if (shown !== null) state = shown.state;
  const { label, explanation, tone } = describe(
    state,
    // Without a media source there is no codec to name: no browser on this device plays any.
    playable ? shown?.detail : mediaSourceClass() === null ? undefined : (codec ?? undefined),
    grid?.slots.max ?? 0,
    offline,
  );

  // One polite region for the whole grid says what changed, and only for the tile in use.
  const announce = grid?.announce;
  useEffect(() => {
    if (announce && figure.current?.contains(document.activeElement)) announce(`${name}: ${label}`);
  }, [announce, name, label]);

  const roles = streams && onStreamChange && streams.length > 1 ? streams : null;
  const videoProps = (index: 0 | 1) => ({
    className: styles.tileVideo,
    'data-front': index === front ? '' : undefined,
    'aria-label': index === front ? `Live view of ${name}` : undefined,
    'aria-hidden': index === front ? undefined : true,
  });

  return (
    <figure ref={figure} className={styles.tile} data-state={state} aria-labelledby={captionId}>
      {/*
        Two videos, one in front: the next connection gets its first picture ready in the one
        behind (see livePlayer.ts). Muted and inline, so that browsers let them start by
        themselves; there is no audio in this version.
      */}
      <video ref={first} {...videoProps(0)} muted playsInline disableRemotePlayback />
      <video ref={second} {...videoProps(1)} muted playsInline disableRemotePlayback />
      <figcaption className={styles.tileCaption}>
        <span id={captionId} className={showName ? styles.tileName : 'sr-only'}>
          {href === undefined ? (
            name
          ) : (
            <a href={href} className={styles.tileLink} title={linkTitle ?? `Recordings of ${name}`}>
              {name}
            </a>
          )}
        </span>
        <span className={styles.tileState}>
          <StatusDot tone={tone} />
          <span>{label}</span>
        </span>
      </figcaption>
      {explanation !== undefined && <p className={styles.tileMessage}>{explanation}</p>}
      {roles && onStreamChange && (
        <SegmentedControl
          label={`Stream of ${name}`}
          variant="track"
          className={styles.tileSwitch}
          options={(['sub', 'main'] as const)
            .filter((role) => roles.includes(role))
            .map((role) => ({ value: role, label: STREAM_LABEL[role] }))}
          value={stream}
          onChange={onStreamChange}
        />
      )}
    </figure>
  );
}
