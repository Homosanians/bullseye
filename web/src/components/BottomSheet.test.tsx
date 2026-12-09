import { render, screen } from '@testing-library/react';
import { expect, test, vi } from 'vitest';
import { BottomSheet } from './BottomSheet';
import { InfoTip } from './InfoTip';

test('A sheet with an (i) by its title opens with the focus on the sheet and the tip closed', () => {
  render(
    <BottomSheet
      title="Event marks"
      onClose={vi.fn()}
      titleAfter={<InfoTip about="Event marks">How the marks are drawn</InfoTip>}
    >
      <button type="button">First row</button>
    </BottomSheet>,
  );
  expect(screen.getByRole('dialog', { name: 'Event marks' })).toHaveFocus();
  expect(screen.queryByRole('tooltip')).toBeNull();
});

test('A sheet without an (i) puts the focus on its first control', () => {
  render(
    <BottomSheet title="Gate" onClose={vi.fn()}>
      <button type="button">First row</button>
    </BottomSheet>,
  );
  expect(screen.getByRole('button', { name: 'First row' })).toHaveFocus();
});
