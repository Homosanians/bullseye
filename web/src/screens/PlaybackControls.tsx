import { Maximize, Minimize, Pause, Play } from 'lucide-react';
import { useMemo, type RefObject } from 'react';
import type { StreamRole } from '../api/types';
import { Icon } from '../components/Icon';
import { SegmentedControl } from '../components/SegmentedControl';
import type { ZoomStore } from '../video/zoomStore';
import type { PlaybackState } from '../video/recordedPlayer';
import type { LoadedCoverage } from './nextFootage';
import { SKIP_MS, SPEEDS, useTime, type PlaybackView } from './playback';
import styles from './screens.module.css';
import { highQualityAt, lowQualityAt, qualitiesOf } from './scrollerTrack';
import { useFullscreen } from './useFullscreen';
import { ZoneClock } from './zoneClock';
import { ZoomControl } from './ZoomControl';

/** The states in which there is a picture to pause or play. */
const PAUSABLE = new Set<PlaybackState>(['playing', 'paused', 'caughtUp', 'loading', 'ended']);

export const ONLY_LOW_HERE = 'Only low quality kept here';
export const ONLY_HIGH_HERE = 'Only high quality kept here';

export interface PlaybackControlsProps {
  name: string;
  figure: RefObject<HTMLElement | null>;
  playback: PlaybackView;
  /** The coverage on the scale: where it says low quality only, high quality is not offered. */
  coverage: LoadedCoverage | null;
  /** The picture's zoom. */
  zoom: ZoomStore;
  /** The streams the camera has; both, and the control offers the choice. */
  streams: readonly StreamRole[];
  /** The viewer chose a stream. */
  onQuality: (role: StreamRole) => void;
  /** Says a change in the grid's polite region. */
  announce?: (text: string) => void;
  /** The moment the address asks for: the capsule shows it until the picture has a time. */
  fallbackAt?: number | null;
}

/**
 * The control bar in Playback: the time of the picture in its capsule, play and pause, ten
 * seconds back and forward, the speed (1×, 2×, 4×), LQ/HQ for the recorded stream, and full
 * screen. A place is left after the speed for "Download a clip".
 */
export function PlaybackControls({
  name,
  figure,
  playback,
  coverage,
  zoom,
  streams,
  onQuality,
  announce,
  fallbackAt = null,
}: PlaybackControlsProps) {
  const clock = useMemo(() => new ZoneClock(), []);
  const cellAt = useTime(playback.time);
  const at = cellAt ?? fallbackAt;
  const { supported: fullscreen, full, toggle: toggleFull } = useFullscreen(figure);
  const q = useMemo(() => qualitiesOf(coverage?.value ?? null, streams), [coverage, streams]);
  const asked = coverage === null ? null : { fromMs: coverage.fromMs, toMs: coverage.toMs };

  const highHere = at === null || highQualityAt(q, asked, at);
  const lowHere = at === null || lowQualityAt(q, asked, at);
  const picture = PAUSABLE.has(playback.state);
  const paused = playback.paused;

  const nextSpeed = SPEEDS[(SPEEDS.indexOf(playback.speed) + 1) % SPEEDS.length] ?? 1;

  return (
    <div className={styles.stageBar} role="toolbar" aria-label={`Controls of ${name}`}>
      <span className={styles.stageTime}>
        {at !== null && <time dateTime={new Date(at).toISOString()}>{clock.clock(at)}</time>}
        {paused && <span className={styles.stagePaused}>Paused</span>}
      </span>
      {picture && (
        <button
          type="button"
          className={styles.stageButton}
          aria-label={paused ? 'Play' : 'Pause'}
          title={paused ? 'Play' : 'Pause'}
          onClick={playback.togglePause}
        >
          <Icon icon={paused ? Play : Pause} />
        </button>
      )}
      <button
        type="button"
        className={styles.stageButton}
        aria-label="Back 10 seconds"
        title="Back 10 seconds"
        onClick={() => {
          playback.skip(-SKIP_MS);
        }}
      >
        <span aria-hidden="true">−10</span>
      </button>
      <button
        type="button"
        className={styles.stageButton}
        aria-label="Forward 10 seconds"
        title="Forward 10 seconds"
        onClick={() => {
          playback.skip(SKIP_MS);
        }}
      >
        <span aria-hidden="true">+10</span>
      </button>
      <button
        type="button"
        className={styles.stageButton}
        aria-label={`Playback speed, ${playback.speed}×`}
        title={`Playback speed ${playback.speed}×: press for ${nextSpeed}×`}
        onClick={() => {
          playback.setSpeed(nextSpeed);
          announce?.(`${name}: speed ${nextSpeed}×.`);
        }}
      >
        <span aria-hidden="true">{playback.speed}×</span>
      </button>
      {/* "Download a clip" goes here. */}
      <span className={styles.stageBarEnd}>
        <ZoomControl name={name} store={zoom} announce={announce} />
        {streams.includes('main') && streams.includes('sub') && (
          <SegmentedControl
            label="Picture quality"
            variant="track"
            options={[
              {
                value: 'sub',
                label: (
                  <span
                    title={lowHere ? undefined : ONLY_HIGH_HERE}
                    data-only={lowHere ? undefined : ''}
                  >
                    LQ
                  </span>
                ),
                ariaLabel: lowHere
                  ? 'Low quality (sub stream)'
                  : `Low quality (sub stream), ${ONLY_HIGH_HERE.toLowerCase()}`,
                disabled: !lowHere,
              },
              {
                value: 'main',
                label: (
                  <span
                    title={highHere ? undefined : ONLY_LOW_HERE}
                    data-only={highHere ? undefined : ''}
                  >
                    HQ
                  </span>
                ),
                ariaLabel: highHere
                  ? 'High quality (main stream)'
                  : `High quality (main stream), ${ONLY_LOW_HERE.toLowerCase()}`,
                disabled: !highHere,
              },
            ]}
            value={playback.role}
            onChange={onQuality}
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
  );
}
