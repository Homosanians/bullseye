import { DoDont } from './DoDont';
import styles from './designSystem.module.css';

/*
 * The timeline's low quality only marking on the design-system page (recording health,
 * 2026-11-23): the track's own muted shade, thinner and softer, beside the counter-example of a
 * coloured band that reads as a fault.
 */

const bar = (height: number, low: boolean) => ({
  height,
  width: low ? 3 : 6,
  marginInline: low ? 'auto' : undefined,
  borderRadius: 999,
  background: 'var(--color-accent)',
  opacity: low ? 0.55 : 1,
});

function Track({ band }: { band: boolean }) {
  return (
    <div style={{ display: 'flex', gap: 'var(--space-3)', alignItems: 'flex-start' }}>
      <div style={{ display: 'flex', flexDirection: 'column', width: 6, gap: 0 }}>
        <div style={bar(40, false)} />
        {band ? (
          <div style={{ ...bar(30, false), background: 'var(--color-status-warning)' }} />
        ) : (
          <div style={bar(30, true)} title="Low quality only" />
        )}
        <div style={bar(40, false)} />
      </div>
      <span style={{ fontSize: 'var(--font-size-sm)', paddingTop: 44 }}>
        {band ? 'Low quality only · main lost' : 'Low quality only'}
      </span>
    </div>
  );
}

export function LowQualitySpecimen() {
  return (
    <div className={styles.stack}>
      <DoDont
        good={{
          example: <Track band={false} />,
          why: 'The track itself, in its muted shade: thinner and softer than recorded, "Low quality only" on the pointer.',
        }}
        bad={{
          example: <Track band />,
          why: 'A coloured band for low quality, which reads as a fault; its label joining facts with a middle dot.',
        }}
      />
    </div>
  );
}
