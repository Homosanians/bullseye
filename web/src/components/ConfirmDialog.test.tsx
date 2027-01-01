import { render, screen } from '@testing-library/react';
import { expect, test } from 'vitest';
import { Checkbox } from './Checkbox';
import { ConfirmDialog } from './ConfirmDialog';

/** A question with a choice of its own, its answer on its way or not. */
function question(busy: boolean) {
  return (
    <ConfirmDialog
      title="Set up as suggested?"
      confirmLabel="Set up"
      busy={busy}
      onConfirm={() => undefined}
      onCancel={() => undefined}
    >
      <Checkbox label="Gate" />
    </ConfirmDialog>
  );
}

test('a choice inside the question takes nothing while the confirmed action runs, Cancel stays', () => {
  const { rerender } = render(question(false));
  expect(screen.getByRole('checkbox', { name: 'Gate' })).toBeEnabled();
  rerender(question(true));
  expect(screen.getByRole('checkbox', { name: 'Gate' })).toBeDisabled();
  expect(screen.getByRole('button', { name: 'Cancel' })).toBeEnabled();
  rerender(question(false));
  expect(screen.getByRole('checkbox', { name: 'Gate' })).toBeEnabled();
});
