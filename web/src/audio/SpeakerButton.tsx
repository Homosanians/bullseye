import { useId } from 'react';
import { Volume2, VolumeX } from 'lucide-react';
import { Icon } from '../components/Icon';
import { cx } from '../components/cx';
import type { TileSound } from './useTileAudio';
import styles from './SpeakerButton.module.css';

interface SpeakerButtonProps {
  sound: TileSound;
  reason: string | null;
  onToggle: () => void;
  /** `tile`: over the picture, in a tile's corner (the tile places it); `bar`: an icon button of the bar. */
  size?: 'tile' | 'bar';
}

/**
 * The speaker: "Turn sound on" while muted, "Turn sound off" while on. Unavailable sound is a
 * disabled button whose reason is its tooltip and description; a camera without sound has none.
 */
export function SpeakerButton({ sound, reason, onToggle, size = 'tile' }: SpeakerButtonProps) {
  const reasonId = useId();
  if (sound === 'none') return null;
  const on = sound === 'on';
  const unavailable = sound === 'unavailable';
  const described = unavailable && reason !== null;
  return (
    <button
      type="button"
      className={cx(styles.button, styles[size])}
      aria-label={on ? 'Turn sound off' : 'Turn sound on'}
      data-on={on ? '' : undefined}
      disabled={unavailable}
      title={described ? reason : undefined}
      aria-describedby={described ? reasonId : undefined}
      onClick={onToggle}
    >
      <Icon icon={on ? Volume2 : VolumeX} />
      {described ? (
        <span id={reasonId} className="sr-only">
          {reason}
        </span>
      ) : null}
    </button>
  );
}
