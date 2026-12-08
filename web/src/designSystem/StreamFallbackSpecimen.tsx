import type { ReactNode } from 'react';
import { Button } from '../components/Button';
import { StatusDot } from '../components/StatusDot';
import {
  fallbackWhy,
  QualitySwitch,
  StageQualityButton,
  type StageQuality,
} from '../screens/StageControls';
import { StageRow } from '../screens/StageRow';
import tile from '../screens/screens.module.css';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

const noop = () => undefined;

/** The reason, as `switchNote` words it for a main stream that gave up. */
const REASON = "Main stream couldn't start. Showing the sub stream.";

const PHONE_QUALITY: StageQuality = {
  value: 'main',
  onChange: noop,
  fallback: { reason: REASON, retry: noop },
};

/** A tile's name and status, as `LiveTile` draws its caption. */
function Caption({ children }: { children?: ReactNode }) {
  return (
    <figcaption className={tile.tileCaption} data-visible="">
      <span className={tile.tileName}>Bakery</span>
      <span className={tile.tileState}>
        <StatusDot tone="success" />
        <span>Live</span>
      </span>
      {children}
    </figcaption>
  );
}

/** LQ/HQ of one camera's phone row (`StageQualityButton`). */
function PhoneQuality({ quality }: { quality: StageQuality }) {
  return (
    <StageQualityButton
      value={quality.value}
      onChange={quality.onChange}
      fallback={quality.fallback}
      why={fallbackWhy(quality)}
    />
  );
}

/** The one-camera view's bar, its quality switch on HQ with the mark, and a grid tile with its badge. */
function RightFallback() {
  return (
    <div className={styles.stack}>
      <figure className={tile.tile} aria-label="Bakery, one camera">
        <Caption />
        <div className={tile.stageBar}>
          <span className={tile.stageBarEnd}>
            <QualitySwitch
              inTray={false}
              quality={{ value: 'main', onChange: noop, fallback: { reason: REASON, retry: noop } }}
            />
          </span>
        </div>
      </figure>
      <figure className={tile.tile} aria-label="Bakery, one camera on a phone">
        {/* A phone held upright: LQ/HQ in the row carries the dot, the reason a line in its sheet. */}
        <StageRow name="Bakery" more={[]}>
          <PhoneQuality quality={PHONE_QUALITY} />
        </StageRow>
      </figure>
      <figure className={tile.tile} aria-label="Bakery, in the grid">
        <span
          className={`${tile.pictureBadge} ${tile.fillBadge} ${tile.fallbackBadge}`}
          role="img"
          title={REASON}
          aria-label={REASON}
        >
          LQ
        </span>
        <Caption />
      </figure>
    </div>
  );
}

/** The caption before 2026-11-08: the reason as a sentence under the status, and a big button. */
function WrongFallback() {
  return (
    <figure className={tile.tile} aria-label="Bakery, the old caption">
      <Caption>
        <span className={tile.tileNote}>
          Main stream: it could not start. Showing the sub stream.
        </span>
        <Button>Try again</Button>
      </Caption>
    </figure>
  );
}

/** A main stream that is only slow to start, as `switchNote` words it: no failure, the main stream takes over by itself. */
const SLOW = 'Main stream is slow to start. Showing the sub stream.';

const SLOW_QUALITY: StageQuality = {
  value: 'main',
  onChange: noop,
  fallback: { reason: SLOW, quiet: true },
};

/** One camera's phone row with the main stream slow to start: the dot on HQ alone, nothing over the picture. */
function RightSlow() {
  return (
    <figure className={tile.tile} aria-label="Garden, the main stream slow to start">
      <StageRow name="Garden" more={[]}>
        <PhoneQuality quality={SLOW_QUALITY} />
      </StageRow>
    </figure>
  );
}

/** The phone row before 2026-12-07: the slow start written over the row, widening the bar. */
function WrongSlow() {
  return (
    <figure className={tile.tile} aria-label="Garden, the slow start written out">
      <StageRow
        name="Garden"
        over={
          <span className={tile.stageTray} data-over="">
            <span className={tile.qualityWhy} aria-hidden="true">
              {SLOW}
            </span>
          </span>
        }
        more={[]}
      >
        <PhoneQuality quality={SLOW_QUALITY} />
      </StageRow>
    </figure>
  );
}

export function StreamFallbackSpecimen() {
  return (
    <>
      <DoDont
        good={{
          example: <RightFallback />,
          why: 'the choice stays with a warning dot, the reason on its tooltip and to a screen reader; picked again it retries. On one camera’s phone row LQ/HQ carries the dot and says why in its name, and its Quality sheet says the reason in a warning line under the two choices. A grid tile shows a small LQ badge with the same reason.',
        }}
        bad={{
          example: <WrongFallback />,
          why: 'a sentence and a big button under the name crowd the picture and repeat what the LQ/HQ switch is for.',
        }}
      />
      <DoDont
        good={{
          example: <RightSlow />,
          why: 'a main stream only slow to start is said by the dot on HQ alone, its sentence on the tooltip, the description and the switch’s name: the main stream takes over by itself.',
        }}
        bad={{
          example: <WrongSlow />,
          why: '“Main stream is slow to start. Showing the sub stream.” written into the bar, widening it, for a wait that ends by itself.',
        }}
      />
    </>
  );
}
