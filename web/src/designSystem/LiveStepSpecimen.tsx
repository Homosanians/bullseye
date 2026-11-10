import { Pause } from 'lucide-react';
import { Icon } from '../components/Icon';
import { LiveStepButton } from '../screens/LiveStepButton';
import tile from '../screens/screens.module.css';
import { DoDont } from './DoDont';

const noop = () => undefined;

/** The wide live bar's start: the time, pause, then the step back (or the wrong buttons). */
function LiveBar({ wrong = false }: { wrong?: boolean }) {
  return (
    <figure
      className={tile.tile}
      aria-label={wrong ? 'Bakery, the wrong live bar' : 'Bakery, live'}
    >
      <div className={tile.stageBar}>
        <span className={tile.stageTime}>
          <time>14:03:10</time>
        </span>
        <button type="button" className={tile.stageButton} aria-label="Pause" title="Pause (Space)">
          <Icon icon={Pause} />
        </button>
        {wrong ? (
          <button
            type="button"
            className={tile.stageStep}
            aria-label="Forward 10 seconds"
            title="Live: nothing is later"
            disabled
          >
            +10s
          </button>
        ) : (
          <LiveStepButton step="10s" onStep={noop} onChoose={noop} />
        )}
      </div>
    </figure>
  );
}

export function LiveStepSpecimen() {
  return (
    <DoDont
      good={{
        example: <LiveBar />,
        why: "Playback's back step right after pause: one click plays the recording 10 s back; resting on it opens the steps (1 s to 10 min), shared with Playback's back step. The left arrow does the same.",
      }}
      bad={{
        example: <LiveBar wrong />,
        why: 'no way back but dragging the time scroller, and a disabled forward step on the wide bar, where nothing is later than live.',
      }}
    />
  );
}
