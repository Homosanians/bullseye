import { Ellipsis } from 'lucide-react';
import type { ReactNode } from 'react';
import { Button } from '../components/Button';
import { Icon } from '../components/Icon';
import { StatusDot } from '../components/StatusDot';
import { fallbackShort, QualitySwitch } from '../screens/StageControls';
import tile from '../screens/screens.module.css';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

const noop = () => undefined;

/** The reason, as `switchNote` words it for a main stream that gave up. */
const REASON = "Main stream couldn't start. Showing the sub stream.";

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
        {/* A phone held upright: "⋯" carries the dot, and its tray says the reason under LQ/HQ. */}
        <div className={tile.stageBar}>
          <span className={tile.stageBarEnd} data-compact="">
            <button
              type="button"
              className={tile.stageButton}
              aria-label={`More controls, ${fallbackShort(REASON)}`}
              aria-expanded="true"
              data-marked=""
            >
              <Icon icon={Ellipsis} />
              <StatusDot tone="warning" className={tile.stageButtonMark} />
            </button>
            <span className={tile.stageTray} role="group" aria-label="More controls">
              <QualitySwitch
                inTray
                quality={{
                  value: 'main',
                  onChange: noop,
                  fallback: { reason: REASON, retry: noop },
                }}
              />
            </span>
          </span>
        </div>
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

export function StreamFallbackSpecimen() {
  return (
    <DoDont
      good={{
        example: <RightFallback />,
        why: 'the choice stays with a warning dot, the reason on its tooltip and to a screen reader; picked again it retries. On a phone "⋯" carries the dot and the tray has the reason as a muted line under LQ/HQ. A grid tile shows a small LQ badge with the same reason.',
      }}
      bad={{
        example: <WrongFallback />,
        why: 'a sentence and a big button under the name crowd the picture and repeat what the LQ/HQ switch is for.',
      }}
    />
  );
}
