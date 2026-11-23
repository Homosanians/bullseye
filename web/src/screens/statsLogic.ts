/*
 * The stats overlay's logic ("stats for nerds", Task 88): what it remembers, when a figure is
 * amber, and the text the Copy button gives. Pure: the component only draws it. The overlay
 * measures and never alters, and nothing here holds an address or a login.
 */
import { useSyncExternalStore } from 'react';
import type { StreamRole, StreamStats } from '../api/types';
import type { VideoReading } from '../video/statsProbe';

// ---------- Remembered per browser ----------

const KEY = 'bullseye.statsOverlay';
const listeners = new Set<() => void>();
/** What this tab holds when the browser would not let it keep the choice. */
let held = false;

function read(): boolean {
  try {
    const stored = window.localStorage.getItem(KEY);
    if (stored !== null) return stored === '1';
  } catch {
    // Storage is blocked: the choice lasts as long as the page.
  }
  return held;
}

/** Whether the stats overlay is on. */
export function getStatsOpen(): boolean {
  return read();
}

/** Turns the overlay on or off, for this browser. */
export function setStatsOpen(open: boolean): void {
  held = open;
  try {
    window.localStorage.setItem(KEY, open ? '1' : '0');
  } catch {
    // Not kept past this page.
  }
  listeners.forEach((listener) => {
    listener();
  });
}

const subscribe = (listener: () => void) => {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
};

/** The overlay's switch, shared by the bars, the shortcut and the overlay itself. */
export function useStatsOpen(): [boolean, (open: boolean) => void] {
  const open = useSyncExternalStore(subscribe, read, () => false);
  return [open, setStatsOpen];
}

// ---------- Amber ----------

/** Which figures are amber. */
export type AmberKey = 'fps' | 'queue' | 'dropped' | 'age' | 'cpu' | 'browserDropped';

/** Received fps under this share of what the stream usually gives is amber. */
export const FPS_SHARE = 0.8;
/** More dropped frames than this share of the frames is amber. */
export const DROPPED_SHARE = 0.01;
/** A newest frame older than this is amber. */
export const FRAME_AGE_MS = 2000;
/** CPU over this share (percent) is amber. */
export const CPU_PERCENT = 85;
/** A send that has lasted this long means a viewer is not taking the video. */
export const STUCK_SEND_MS = 1000;
/** The samples of fps wanted before "usually" is a number. */
export const MIN_FPS_SAMPLES = 3;

/**
 * What the stream usually gives: the 80th percentile of the rates it showed while the overlay was open (so one
 * spike does not stick), once there are
 * `MIN_FPS_SAMPLES` of them. The box does not know the rate the camera is set to (reading it is an ONVIF
 * call), so a stream that gives less than it did is what is flagged.
 */
export function usualFps(history: readonly number[]): number | null {
  if (history.length < MIN_FPS_SAMPLES) return null;
  const sorted = [...history].sort((a, b) => a - b);
  return sorted[Math.floor(0.8 * (sorted.length - 1))] ?? null;
}

/** The figures that are amber now. `previous` is the snapshot before this one, for what is growing. */
export function amberFigures(
  stats: StreamStats | null,
  previous: StreamStats | null,
  usual: number | null,
  browser: VideoReading | null,
): ReadonlySet<AmberKey> {
  const amber = new Set<AmberKey>();
  if (stats !== null) {
    const { ingest, relay, box } = stats;
    if (
      ingest.framesPerSecond !== null &&
      usual !== null &&
      ingest.framesPerSecond < usual * FPS_SHARE
    ) {
      amber.add('fps');
    }
    const grew =
      previous !== null &&
      (relay.waitingBytes > previous.relay.waitingBytes ||
        sum(relay.items.map((item) => item.slowSends)) >
          sum(previous.relay.items.map((item) => item.slowSends)));
    if (
      (grew && relay.waitingBytes > 0) ||
      relay.items.some((item) => item.sendingForMs >= STUCK_SEND_MS) ||
      (previous !== null && relay.viewersTooSlow > previous.relay.viewersTooSlow)
    ) {
      amber.add('queue');
    }
    if (ingest.framesReceived > 0 && ingest.framesDropped / ingest.framesReceived > DROPPED_SHARE) {
      amber.add('dropped');
    }
    if (ingest.lastFrameAgeMs !== null && ingest.lastFrameAgeMs > FRAME_AGE_MS) amber.add('age');
    const cpus = [box.mediaCpuPercent, box.controlCpuPercent, box.systemCpuPercent];
    if (cpus.some((cpu) => cpu !== null && cpu > CPU_PERCENT)) amber.add('cpu');
  }
  if (
    browser?.totalFrames != null &&
    browser.totalFrames > 0 &&
    (browser.droppedFrames ?? 0) / browser.totalFrames > DROPPED_SHARE
  ) {
    amber.add('browserDropped');
  }
  return amber;
}

function sum(values: readonly number[]): number {
  return values.reduce((total, value) => total + value, 0);
}

// ---------- Words ----------

const dash = '–';

export function fixed(value: number | null, digits = 1): string {
  return value === null ? dash : value.toFixed(digits);
}

export function whole(value: number | null): string {
  return value === null ? dash : String(Math.round(value));
}

export function percent(value: number | null): string {
  return value === null ? dash : `${value.toFixed(1)}%`;
}

export function megabytes(bytes: number): string {
  return `${(bytes / (1024 * 1024)).toFixed(0)} MB`;
}

export function kilobytes(bytes: number): string {
  return `${(bytes / 1024).toFixed(0)} KB`;
}

export function size(width: number | null, height: number | null): string {
  return width !== null && height !== null && width > 0 && height > 0
    ? `${String(width)}x${String(height)}`
    : dash;
}

/** What the browser says of itself, for the overlay and for Copy. */
export interface BrowserFigures {
  video: VideoReading | null;
  /** Seconds behind live, from the delivery lead; null in playback or while unknown. */
  latencySeconds: number | null;
  /** Bytes per second the socket received over the last interval; null in playback. */
  socketBytesPerSecond: number | null;
  /** Connections lost and made again, this session; null in playback. */
  socketReconnects: number | null;
  /** In playback: the segment being played and how long its file took to arrive. */
  segment: { startMs: number; fetchMs: number } | null;
}

export interface CopyInput {
  role: StreamRole;
  recording: boolean;
  stats: StreamStats | null;
  browser: BrowserFigures;
  /** The moment the text is made, for the first line. */
  at: Date;
}

/** All the values as plain text, for a bug report. It holds no address, no login and no camera name. */
export function copyText({ role, recording, stats, browser, at }: CopyInput): string {
  const lines = [
    `Bullseye stats ${at.toISOString()}`,
    `stream: ${role === 'main' ? 'HQ (main)' : 'LQ (sub)'}, ${recording ? 'playback' : 'live'}`,
  ];
  const video = browser.video;
  lines.push('-- browser');
  lines.push(`picture: ${size(video?.width ?? null, video?.height ?? null)}`);
  lines.push(`decoded fps: ${fixed(video?.decodedFps ?? null)}`);
  lines.push(
    `frames dropped / total: ${whole(video?.droppedFrames ?? null)} / ${whole(video?.totalFrames ?? null)}`,
  );
  lines.push(`buffer ahead: ${fixed(video?.bufferAheadSeconds ?? null)} s`);
  if (!recording) {
    lines.push(`behind live: ${fixed(browser.latencySeconds)} s`);
    lines.push(
      `socket in: ${kilobytes(browser.socketBytesPerSecond ?? 0)}/s, reconnects ${whole(browser.socketReconnects)}`,
    );
  }
  lines.push(`stalls: ${whole(video?.stalls ?? null)}, ${whole(video?.stallMs ?? null)} ms in all`);
  if (video?.lastStall) lines.push(`last stall: ${whole(video.lastStall.durationMs)} ms`);
  if (recording && browser.segment) {
    lines.push(
      `segment: ${new Date(browser.segment.startMs).toISOString()}, fetched in ${whole(browser.segment.fetchMs)} ms`,
    );
  }
  if (stats === null) {
    lines.push('-- server', 'not available');
    return lines.join('\n');
  }
  const { ingest, relay, box } = stats;
  lines.push('-- server: from the camera');
  lines.push(`state: ${stats.state}`);
  lines.push(`codec: ${ingest.codec ?? dash}, ${size(ingest.width, ingest.height)}`);
  lines.push(`received fps: ${fixed(ingest.framesPerSecond, 2)}`);
  lines.push(`bitrate in: ${whole(ingest.bitrateKbps)} kbit/s`);
  lines.push(`keyframe interval: ${fixed(ingest.gopSeconds, 2)} s`);
  lines.push(
    `frames received / written / dropped: ${String(ingest.framesReceived)} / ${String(ingest.framesWritten)} / ${String(ingest.framesDropped)}`,
  );
  lines.push(`last frame age: ${whole(ingest.lastFrameAgeMs)} ms`);
  lines.push(`clock drift: ${fixed(ingest.clockDriftMs)} ms`);
  lines.push(`reconnects: ${String(ingest.reconnects)}`);
  lines.push(
    ingest.lastStall
      ? `last stall: ${ingest.lastStall.start}, ${String(ingest.lastStall.durationMs)} ms`
      : 'last stall: none',
  );
  lines.push('-- server: to browsers');
  lines.push(`viewers: ${String(relay.viewers)}, sockets: ${String(relay.sockets)}`);
  lines.push(`send queue (slowest viewer): ${kilobytes(relay.waitingBytes)}`);
  lines.push(`viewers cut off as too slow: ${String(relay.viewersTooSlow)}`);
  relay.items.forEach((item, index) => {
    lines.push(
      `socket ${String(index + 1)}: ${megabytes(item.bytesSent)} sent, sending for ${String(item.sendingForMs)} ms, slow sends ${String(item.slowSends)}, longest send ${String(item.longestSendMs)} ms`,
    );
  });
  lines.push('-- server: machine');
  lines.push(
    `cpu recorder / web: ${percent(box.mediaCpuPercent)} / ${percent(box.controlCpuPercent)}`,
  );
  lines.push(`cpu server: ${percent(box.systemCpuPercent)}`);
  lines.push(
    `memory recorder / web: ${megabytes(box.mediaWorkingSetBytes)} / ${megabytes(box.controlWorkingSetBytes)}`,
  );
  return lines.join('\n');
}
