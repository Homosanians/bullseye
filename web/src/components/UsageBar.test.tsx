import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { UsageBar } from './UsageBar';

afterEach(() => {
  vi.restoreAllMocks();
});

const SEGMENTS = [
  { key: 'high', label: 'High quality', value: 300, color: 'blue' },
  { key: 'free', label: 'Free', value: 700, color: 'gray', hatched: true },
];

test('the legend and the popover draw their dots without a React warning', async () => {
  const errors = vi.spyOn(console, 'error').mockImplementation(() => undefined);
  render(
    <UsageBar label="Recordings volume" segments={SEGMENTS} format={(value) => `${value} GB`} />,
  );
  // The popover lists the segments too: open it so its dots are drawn as well.
  await userEvent.click(screen.getByRole('button', { name: /Recordings volume/ }));

  expect(document.querySelectorAll('[data-swatch]').length).toBeGreaterThanOrEqual(2);
  expect(errors).not.toHaveBeenCalled();
});
