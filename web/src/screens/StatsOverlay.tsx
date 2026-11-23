import { Activity } from 'lucide-react';
import { useCallback, useEffect, useRef, useState, type ReactNode } from 'react';
import { useApi } from '../api/context';
import type { StreamAudioStats, StreamRole, StreamStats } from '../api/types';
import { serverSoundRows, soundRows, type SoundReading, type StatRow } from '../audio/audioStats';
import { PHONE_QUERY } from '../breakpoints';
import { BottomSheet } from '../components/BottomSheet';
import { COPY_WORDS, CopyFace, useCopy } from '../components/CopyButton';
import { Icon } from '../components/Icon';
import { Status } from '../components/Status';
import { useMediaQuery } from '../components/useMediaQuery';
import { NetworkTally, VideoProbe, type VideoReading } from '../video/statsProbe';
import { useStageKeys, type StageMode } from './stageKeys';
import styles from './StatsOverlay.module.css';
import stageStyles from './screens.module.css';
import {
  amberFigures,
  copyText,
  CPU_PERCENT,
  fixed,
  kilobytes,
  megabytes,
  percent,
  size,
  usualFps,
  useStatsOpen,
  whole,
  type AmberKey,
  type BrowserFigures,
} from './statsLogic';

/** How often the box is asked while the overlay is open. */
export const STATS_POLL_MS = 2000;

/** The most fps samples kept, to tell what the stream usually gives. */
const FPS_HISTORY = 30;

export interface StatsOverlayProps {
  deviceId: string;
  /** The stream whose picture shows. */
  role: StreamRole;
  /** True in playback: no socket, and a segment instead. */
  recording: boolean;
  /** The video whose picture shows: the front one live, the only one in playback. */
  video: () => HTMLVideoElement | null;
  /** What the live sockets received (live only). */
  tally?: NetworkTally;
  /** Seconds behind live (live only). */
  latency?: () => number | null;
  /** The segment playing and what its file took to fetch (playback only). */
  segment?: () => { startMs: number; fetchMs: number } | null;
  /** The tile's sound (`audioStats.ts`); null or absent for a camera without an audio input. */
  sound?: () => SoundReading | null;
  onClose: () => void;
  /** For tests: the time between two polls. */
  pollMs?: number;
}

function Row({ label, value, amber }: { label: string; value: ReactNode; amber?: boolean }) {
  return (
    <>
      <dt>{label}</dt>
      <dd data-amber={amber === true ? '' : undefined}>{value}</dd>
    </>
  );
}

function Rows({ children }: { children: ReactNode }) {
  return <dl className={styles.rows}>{children}</dl>;
}

interface Figures {
  stats: StreamStats | null;
  /** The box did not answer the last time it was asked. */
  failed: boolean;
  browser: BrowserFigures;
  amber: ReadonlySet<AmberKey>;
  sound: SoundReading | null;
  /** The server's audio of the stream that carries the sound, and that stream when it is not the picture's. */
  serverSound: { audio: StreamAudioStats; role: StreamRole | null } | null;
}

const NOTHING: Figures = {
  stats: null,
  failed: false,
  sound: null,
  serverSound: null,
  browser: {
    video: null,
    latencySeconds: null,
    socketBytesPerSecond: null,
    socketReconnects: null,
    segment: null,
  },
  amber: new Set(),
};

/** What the overlay says: the browser's figures, then the box's. */
function Body({
  figures,
  recording,
  role,
}: {
  figures: Figures;
  recording: boolean;
  role: StreamRole;
}) {
  const { stats, browser, amber, sound, serverSound } = figures;
  const video: VideoReading | null = browser.video;
  const ingest = stats?.ingest;
  const relay = stats?.relay;
  const box = stats?.box;
  const server = serverSound === null ? null : serverSoundRows(serverSound.audio, serverSound.role);
  const rows = (list: readonly StatRow[]) =>
    list.map(([label, value]) => <Row key={label} label={label} value={value} />);
  return (
    <>
      <h3 className={styles.group}>Browser</h3>
      <Rows>
        <Row label="Stream" value={role === 'main' ? 'HQ (main)' : 'LQ (sub)'} />
        <Row
          label="Picture"
          value={`${ingest?.codec ?? '–'}  ${size(video?.width ?? null, video?.height ?? null)}`}
        />
        <Row label="Decoded fps" value={fixed(video?.decodedFps ?? null)} />
        <Row
          label="Frames dropped"
          value={`${whole(video?.droppedFrames ?? null)} of ${whole(video?.totalFrames ?? null)}`}
          amber={amber.has('browserDropped')}
        />
        <Row label="Buffer ahead" value={`${fixed(video?.bufferAheadSeconds ?? null)} s`} />
        {!recording && <Row label="Behind live" value={`${fixed(browser.latencySeconds)} s`} />}
        <Row
          label="Stalls"
          value={`${whole(video?.stalls ?? null)}, ${fixed((video?.stallMs ?? 0) / 1000)} s in all`}
        />
        <Row
          label="Last stall"
          value={video?.lastStall ? `${whole(video.lastStall.durationMs)} ms` : 'none'}
        />
        {!recording && (
          <>
            <Row label="Socket in" value={`${kilobytes(browser.socketBytesPerSecond ?? 0)}/s`} />
            <Row label="Socket reconnects" value={whole(browser.socketReconnects)} />
          </>
        )}
        {recording && (
          <Row
            label="Segment"
            value={
              browser.segment
                ? `${new Date(browser.segment.startMs).toISOString().slice(11, 19)} (fetched in ${whole(browser.segment.fetchMs)} ms)`
                : '–'
            }
          />
        )}
      </Rows>
      {sound !== null && (
        <>
          <h3 className={styles.group}>Audio</h3>
          <Rows>{rows(soundRows(sound))}</Rows>
        </>
      )}
      <h3 className={styles.group}>Server: from the camera</h3>
      {stats === null ? (
        // Nothing while the server has not answered yet (README rule 24); its failure is said.
        figures.failed && <p className={styles.note}>The server did not answer.</p>
      ) : (
        <Rows>
          <Row
            label="Received fps"
            value={fixed(ingest?.framesPerSecond ?? null, 2)}
            amber={amber.has('fps')}
          />
          <Row label="Bitrate in" value={`${whole(ingest?.bitrateKbps ?? null)} kbit/s`} />
          <Row label="Keyframe every" value={`${fixed(ingest?.gopSeconds ?? null, 2)} s`} />
          <Row
            label="Frames"
            value={`${String(ingest?.framesReceived)} in, ${String(ingest?.framesWritten)} written, ${String(ingest?.framesDropped)} dropped`}
            amber={amber.has('dropped')}
          />
          <Row
            label="Last frame"
            value={`${whole(ingest?.lastFrameAgeMs ?? null)} ms ago`}
            amber={amber.has('age')}
          />
          <Row label="Clock drift" value={`${fixed(ingest?.clockDriftMs ?? null)} ms`} />
          <Row label="Reconnects" value={String(ingest?.reconnects)} />
          <Row
            label="Last stall"
            value={
              ingest?.lastStall
                ? `${String(ingest.lastStall.durationMs)} ms at ${ingest.lastStall.start.slice(11, 19)}`
                : 'none'
            }
          />
          {server !== null && rows(server.fromCamera)}
        </Rows>
      )}
      {stats !== null && relay && box && (
        <>
          <h3 className={styles.group}>Server: to browsers</h3>
          <Rows>
            <Row
              label="Viewers"
              value={`${String(relay.viewers)} (${String(relay.sockets)} sockets)`}
            />
            <Row
              label="Send queue"
              value={kilobytes(relay.waitingBytes)}
              amber={amber.has('queue')}
            />
            <Row label="Cut off as too slow" value={String(relay.viewersTooSlow)} />
            {relay.items.map((item, index) => (
              <Row
                key={index}
                label={`Socket ${String(index + 1)}`}
                value={`${megabytes(item.bytesSent)} sent, send ${String(item.sendingForMs)} ms, ${String(item.slowSends)} slow`}
              />
            ))}
            {server !== null && rows(server.toBrowsers)}
          </Rows>
          <h3 className={styles.group}>Server: machine</h3>
          <Rows>
            <Row
              label="CPU recorder"
              value={percent(box.mediaCpuPercent)}
              amber={amber.has('cpu') && (box.mediaCpuPercent ?? 0) > CPU_PERCENT}
            />
            <Row
              label="CPU web"
              value={percent(box.controlCpuPercent)}
              amber={amber.has('cpu') && (box.controlCpuPercent ?? 0) > CPU_PERCENT}
            />
            <Row
              label="CPU server"
              value={percent(box.systemCpuPercent)}
              amber={amber.has('cpu') && (box.systemCpuPercent ?? 0) > CPU_PERCENT}
            />
            <Row
              label="Memory"
              value={`${megabytes(box.mediaWorkingSetBytes)} recorder, ${megabytes(box.controlWorkingSetBytes)} web`}
            />
          </Rows>
        </>
      )}
    </>
  );
}

/**
 * The stats for nerds panel (Task 88): the picture's figures from the browser, and the box's from
 * `GET devices/{id}/streams/{role}/stats`, to tell a freeze of the camera or the network from one of
 * the box or the browser. It exists only while it is open: it asks the box every two seconds from
 * the moment it is shown, and stops when it goes. A translucent panel over the picture; a sheet on a phone.
 */
export function StatsOverlay(props: StatsOverlayProps) {
  const { deviceId, role, recording, onClose } = props;
  const pollMs = props.pollMs ?? STATS_POLL_MS;
  const api = useApi();
  const phone = useMediaQuery(PHONE_QUERY);
  const [figures, setFigures] = useState<Figures>(NOTHING);
  const latest = useRef(props);
  const shown = useRef<Figures>(NOTHING);
  useEffect(() => {
    latest.current = props;
  });

  useEffect(() => {
    const probe = new VideoProbe();
    const fps: number[] = [];
    // The newest answer of the box and the one before it: what grew is read from the two.
    let last: StreamStats | null = null;
    let before: StreamStats | null = null;
    let tallied: { bytes: number; at: number } | null = null;
    let stopped = false;
    let waiting = false;
    // The sound may be on the other stream than the picture's (a camera whose sub has none): its
    // audio is asked of that stream, as often as the picture's.
    let soundAudio: { role: StreamRole; audio: StreamAudioStats | null } | null = null;
    let soundWaiting = false;

    const serverSoundOf = (
      reading: SoundReading | null,
    ): { audio: StreamAudioStats; role: StreamRole | null } | null => {
      const other = reading?.role ?? role;
      if (other === role) return last?.audio ? { audio: last.audio, role: null } : null;
      return soundAudio?.role === other && soundAudio.audio
        ? { audio: soundAudio.audio, role: other }
        : null;
    };

    const tick = () => {
      const { video, tally, latency, segment, sound: soundOf } = latest.current;
      const heard = soundOf?.() ?? null;
      probe.attach(video());
      const reading = probe.read();
      // Playback holds picture and sound in one buffer: the sound's ahead is the picture's.
      const sound =
        heard?.sharedBuffer === true && heard.sound === 'on'
          ? { ...heard, aheadSeconds: reading.bufferAheadSeconds }
          : heard;
      const now = Date.now();
      let rate: number | null = null;
      let reconnects: number | null = null;
      if (tally) {
        const read = tally.read();
        if (tallied !== null && now > tallied.at) {
          rate = ((read.bytes - tallied.bytes) * 1000) / (now - tallied.at);
        }
        tallied = { bytes: read.bytes, at: now };
        reconnects = read.reconnects;
      }
      const browser: BrowserFigures = {
        video: reading,
        latencySeconds: latency?.() ?? null,
        socketBytesPerSecond: rate,
        socketReconnects: reconnects,
        segment: segment?.() ?? null,
      };
      const apply = (fresh: StreamStats | null, failed: boolean) => {
        if (stopped) return;
        if (fresh !== null) {
          before = last;
          last = fresh;
        }
        const next: Figures = {
          stats: last,
          failed,
          browser,
          amber: amberFigures(last, before, usualFps(fps), reading),
          sound,
          serverSound: serverSoundOf(sound),
        };
        shown.current = next;
        setFigures(next);
      };
      apply(null, shown.current.failed);
      const soundRole = sound?.role ?? role;
      if (soundRole !== role && !soundWaiting) {
        soundWaiting = true;
        api.getStreamStats(deviceId, soundRole).then(
          (stats) => {
            soundWaiting = false;
            if (stopped) return;
            soundAudio = { role: soundRole, audio: stats.audio };
            apply(null, shown.current.failed);
          },
          () => {
            soundWaiting = false;
          },
        );
      }
      if (waiting) return;
      waiting = true;
      api.getStreamStats(deviceId, role).then(
        (stats) => {
          waiting = false;
          if (stopped) return;
          if (stats.ingest.framesPerSecond !== null) {
            fps.push(stats.ingest.framesPerSecond);
            if (fps.length > FPS_HISTORY) fps.shift();
          }
          apply(stats, false);
        },
        () => {
          waiting = false;
          apply(null, true);
        },
      );
    };

    // A hidden tab asks nothing: the timer is let go, and made again with an asking at once when the tab shows.
    let timer: ReturnType<typeof setInterval> | null = null;
    const start = () => {
      tick();
      timer = setInterval(tick, pollMs);
    };
    const onVisibility = () => {
      if (document.hidden) {
        if (timer !== null) clearInterval(timer);
        timer = null;
      } else if (timer === null) {
        start();
      }
    };
    if (!document.hidden) start();
    document.addEventListener('visibilitychange', onVisibility);
    return () => {
      stopped = true;
      document.removeEventListener('visibilitychange', onVisibility);
      if (timer !== null) clearInterval(timer);
      probe.dispose();
    };
  }, [api, deviceId, role, pollMs]);

  const readings = useCallback(() => {
    const { sound, serverSound } = shown.current;
    const server =
      serverSound === null ? null : serverSoundRows(serverSound.audio, serverSound.role);
    const audioLines = [
      ...(sound === null ? [] : soundRows(sound)),
      ...(server === null ? [] : [...server.fromCamera, ...server.toBrowsers]),
    ].map(([label, value]) => `${label.toLowerCase()}: ${value}`);
    return [
      copyText({
        role,
        recording,
        stats: shown.current.stats,
        browser: shown.current.browser,
        at: new Date(),
      }),
      ...(audioLines.length === 0 ? [] : ['-- audio', ...audioLines]),
    ].join('\n');
  }, [role, recording]);
  // The shared copy feedback (CopyButton) in the overlay's own button, which stays dark over video.
  const { result: copied, copy } = useCopy(readings);

  const actions = (
    <span className={styles.actions}>
      <button type="button" className={styles.action} onClick={() => void copy()}>
        <CopyFace result={copied}>Copy</CopyFace>
      </button>
      {!phone && (
        <button type="button" className={styles.action} onClick={onClose}>
          Close
        </button>
      )}
    </span>
  );
  const status = <Status className="sr-only">{copied === null ? null : COPY_WORDS[copied]}</Status>;

  if (phone) {
    return (
      <BottomSheet title="Debug" onClose={onClose}>
        <div className={styles.sheetBody}>
          <div className={styles.head}>{actions}</div>
          <Body figures={figures} recording={recording} role={role} />
          {status}
        </div>
      </BottomSheet>
    );
  }
  return (
    <section className={styles.overlay} aria-label="Debug" data-testid="stats-overlay">
      <div className={styles.head}>
        <h2 className={styles.title}>Debug</h2>
        {actions}
      </div>
      <Body figures={figures} recording={recording} role={role} />
      {status}
    </section>
  );
}

/**
 * The bar's "Debug" button and the key that does the same, Shift+D. The overlay is one switch for the
 * browser (`statsLogic.ts`), so the live bar, the playback bar and the key all turn the same one.
 */
export function StatsButton({ mode }: { mode: StageMode }) {
  const [open, setOpen] = useStatsOpen();
  useStageKeys(mode, (action) => {
    if (action.type !== 'stats') return false;
    setOpen(!open);
    return true;
  });
  return (
    <button
      type="button"
      className={stageStyles.stageButton}
      aria-label="Debug"
      title="Debug (Shift+D)"
      aria-pressed={open}
      data-zoomed={open ? '' : undefined}
      onClick={() => {
        setOpen(!open);
      }}
    >
      <Icon icon={Activity} />
    </button>
  );
}
