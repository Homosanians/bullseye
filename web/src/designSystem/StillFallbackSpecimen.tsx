import { StillImage } from '../search/StillImage';
import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

/*
 * A small picture slot with no picture (PR 467): under 96 px the slot shows its glyph, its words
 * kept as its name, beside the counter-example of the words cut to a letter or two.
 */

const SQUEEZED = {
  display: 'flex',
  flexDirection: 'column' as const,
  width: 56,
  aspectRatio: '1 / 1',
  overflow: 'hidden',
  padding: 'var(--space-1) var(--space-1-5)',
  boxSizing: 'border-box' as const,
  borderRadius: 'var(--radius-control)',
  background: 'var(--color-surface-inverse-soft)',
  color: 'var(--color-text-on-inverse)',
  fontSize: 'var(--font-size-sm)',
  whiteSpace: 'nowrap' as const,
  textOverflow: 'ellipsis',
};

export function StillFallbackSpecimen() {
  return (
    <div className={styles.stack}>
      <DoDont
        good={{
          example: (
            <div style={{ display: 'flex', gap: 'var(--space-3)', alignItems: 'center' }}>
              <StillImage
                cameraName="A face seen on Gate"
                time="11/26/2026, 3:58 AM"
                timeChip={false}
                aspect="1 / 1"
                className={styles.stillFallback56}
              />
              <StillImage
                cameraName="Gate"
                time="3:58:12 AM"
                timeChip={false}
                className={styles.stillFallback160}
              />
            </div>
          ),
          why: 'Under 96 px the glyph alone, centred, its words its name; at 96 px and up the camera and the time as before.',
        }}
        bad={{
          example: (
            <span style={SQUEEZED}>
              <strong>A fac…</strong>
              <span>11/26/…</span>
              <span>No rec…</span>
            </span>
          ),
          why: 'The words cut to a letter or two in a 56 px face: noise that says nothing.',
        }}
      />
    </div>
  );
}
