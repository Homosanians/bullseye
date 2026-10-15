import { Maximize, Minimize, Pause, Play } from 'lucide-react';
import { useEffect, useMemo, useRef, useState, type RefObject } from 'react';
import type { StreamRole } from '../api/types';
import { Icon } from '../components/Icon';
import { SegmentedControl } from '../components/SegmentedControl';
import styles from './screens.module.css';
import { useNow } from './useNow';
import { ZoneClock } from './zoneClock';

export interface StageQuality {
  /** The stream shown large: `main` is HQ, `sub` LQ. */
  value: StreamRole;
  onChange: (role: StreamRole) => void;
}

/** The pause of the one-camera view, kept by the view so that the time scroller says it too. */
export interface StagePause {
  /** When the picture was paused, or null while it plays. */
  at: number | null;
  onChange: (at: number | null) => void;
}

export interface StageControlsProps {
  name: string;
  figure: RefObject<HTMLElement | null>;
  /** The video in front: the one whose picture a pause holds. */
  frontVideo: () => HTMLVideoElement | null;
  /** True while there is a picture on screen to pause (the tile plays). */
  picture: boolean;
  pause?: StagePause;
  /** The manual LQ/HQ choice, for a camera with both streams. */
  quality?: StageQuality;
  /** Says a change in the grid's polite region. */
  announce?: (text: string) => void;
}

/**
 * Holds the picture on screen: a copy of the frame in front, drawn over both videos. The
 * stream goes on underneath, so the hand-over between the two videos (livePlayer.ts) is not
 * disturbed, and taking the copy away is live again at once. False where no frame can be
 * copied, and then nothing is paused.
 */
function holdFrame(video: HTMLVideoElement | null, canvas: HTMLCanvasElement | null): boolean {
  // HAVE_CURRENT_DATA: a decoded frame is there to copy.
  if (!video || !canvas || video.readyState < 2) return false;
  if (video.videoWidth === 0 || video.videoHeight === 0) return false;
  let context: CanvasRenderingContext2D | null = null;
  try {
    context = canvas.getContext('2d');
  } catch {
    return false;
  }
  if (!context) return false;
  canvas.width = video.videoWidth;
  canvas.height = video.videoHeight;
  try {
    context.drawImage(video, 0, 0, canvas.width, canvas.height);
  } catch {
    return false;
  }
  return true;
}

/** Whether this browser can show an element full screen (not, for one, Safari on an iPhone). */
function canFullscreen(): boolean {
  // Not there at all in some browsers, whatever the types say.
  return (
    typeof document !== 'undefined' && (document.fullscreenEnabled as boolean | undefined) === true
  );
}

/**
 * The one-camera view's bottom control bar: the time in its own capsule, play/pause, LQ/HQ
 * and full screen. Pause is offered only while there is a picture to hold, as on the timeline;
 * full screen only where the browser can do it. Mute is left out: no live stream of this
 * version carries audio.
 */
export function StageControls({
  name,
  figure,
  frontVideo,
  picture,
  pause,
  quality,
  announce,
}: StageControlsProps) {
  const clock = useMemo(() => new ZoneClock(), []);
  const now = useNow();
  const canvas = useRef<HTMLCanvasElement>(null);
  const [full, setFull] = useState(false);
  const fullscreen = canFullscreen();

  useEffect(() => {
    const onChange = () => {
      setFull(document.fullscreenElement != null && document.fullscreenElement === figure.current);
    };
    document.addEventListener('fullscreenchange', onChange);
    return () => {
      document.removeEventListener('fullscreenchange', onChange);
    };
  }, [figure]);

  // Leaving the view leaves full screen too.
  useEffect(
    () => () => {
      if (document.fullscreenElement != null && document.fullscreenElement === figure.current) {
        document.exitFullscreen().catch(() => undefined);
      }
    },
    [figure],
  );

  const pausedAt = pause?.at ?? null;
  const paused = pausedAt !== null;
  const togglePause = () => {
    if (!pause) return;
    if (paused) {
      pause.onChange(null);
      announce?.(`${name}: live.`);
      return;
    }
    // Only a frame that was really copied is a pause; otherwise the picture would go on under
    // the word "Paused".
    if (!holdFrame(frontVideo(), canvas.current)) return;
    pause.onChange(Date.now());
    announce?.(`${name}: paused.`);
  };

  const toggleFull = () => {
    const element = figure.current;
    if (!element) return;
    if (full) {
      document.exitFullscreen().catch(() => undefined);
    } else {
      element.requestFullscreen().catch(() => undefined);
    }
  };

  // The browser's time, not the frame's: frames carry no wall-clock time yet, so the capsule is
  // ahead of the picture by the live latency (a fraction of a second on a LAN).
  const time = pausedAt ?? now;

  return (
    <>
      <canvas
        ref={canvas}
        className={styles.stageHold}
        data-held={paused ? '' : undefined}
        aria-hidden="true"
      />
      <div className={styles.stageBar} role="toolbar" aria-label={`Controls of ${name}`}>
        <span className={styles.stageTime}>
          <time dateTime={new Date(time).toISOString()}>{clock.clock(time)}</time>
          {paused && <span className={styles.stagePaused}>Paused</span>}
        </span>
        {pause && (picture || paused) && (
          <button
            type="button"
            className={styles.stageButton}
            aria-label={paused ? 'Play' : 'Pause'}
            title={paused ? 'Play' : 'Pause'}
            onClick={togglePause}
          >
            <Icon icon={paused ? Play : Pause} />
          </button>
        )}
        <span className={styles.stageBarEnd}>
          {quality && (
            <SegmentedControl
              label="Picture quality"
              variant="track"
              options={[
                { value: 'sub', label: 'LQ', ariaLabel: 'Low quality (sub stream)' },
                { value: 'main', label: 'HQ', ariaLabel: 'High quality (main stream)' },
              ]}
              value={quality.value}
              onChange={quality.onChange}
            />
          )}
          {fullscreen && (
            <button
              type="button"
              className={styles.stageButton}
              aria-label={full ? 'Leave full screen' : 'Full screen'}
              title={full ? 'Leave full screen' : 'Full screen'}
              onClick={toggleFull}
            >
              <Icon icon={full ? Minimize : Maximize} />
            </button>
          )}
        </span>
      </div>
    </>
  );
}
