import { Button } from '../components/Button';
import { ModalActions } from '../components/Modal';
import { DoDont } from './DoDont';

/** As wide as a dialog's content on a phone, with its edge drawn. */
const frame = {
  width: 300,
  padding: 'var(--space-4)',
  border: 'var(--border-width) solid var(--color-border)',
  borderRadius: 'var(--radius-card)',
  background: 'var(--color-surface-raised)',
  overflow: 'hidden',
} as const;

/** A dialog's footer with three actions: short verbs, wrapped when they do not fit. */
export function ModalActionsSpecimen() {
  return (
    <DoDont
      good={{
        example: (
          <div style={frame}>
            <ModalActions>
              <Button block>Try each again</Button>
              <Button block>Change login</Button>
              <Button variant="primary" block>
                Done
              </Button>
            </ModalActions>
          </div>
        ),
        why: 'ModalActions wraps: the buttons that do not fit go to a row of their own, each row filled, the primary last. Short verbs that say what happens.',
      }}
      bad={{
        example: (
          <div style={frame}>
            <div style={{ display: 'flex', gap: 'var(--space-2)', marginTop: 'var(--space-5)' }}>
              <Button block>Adopt one by one</Button>
              <Button block>Try another login for these</Button>
              <Button variant="primary" block>
                Done
              </Button>
            </div>
          </div>
        ),
        why: 'one row that never wraps: the buttons run past the dialog, the last cut off, and the long labels say little.',
      }}
    />
  );
}
