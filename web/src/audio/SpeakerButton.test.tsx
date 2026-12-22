import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { SpeakerButton } from './SpeakerButton';
import { cssClass } from '../test/cssClass';
import styles from './SpeakerButton.module.css';

test('the button says what a press does', async () => {
  const user = userEvent.setup();
  const onToggle = vi.fn();
  const { rerender } = render(<SpeakerButton sound="muted" reason={null} onToggle={onToggle} />);
  await user.click(screen.getByRole('button', { name: 'Turn sound on' }));
  expect(onToggle).toHaveBeenCalledOnce();
  rerender(<SpeakerButton sound="on" reason={null} onToggle={onToggle} size="bar" />);
  expect(screen.getByRole('button', { name: 'Turn sound off' })).toBeEnabled();
});

test('unavailable sound is a disabled button that tells why', () => {
  render(
    <SpeakerButton
      sound="unavailable"
      reason="Sound unavailable in this browser"
      onToggle={() => undefined}
    />,
  );
  const button = screen.getByRole('button', { name: 'Turn sound on' });
  expect(button).toBeDisabled();
  expect(button).toHaveAccessibleDescription('Sound unavailable in this browser');
  expect(button).toHaveAttribute('title', 'Sound unavailable in this browser');
});

test('a camera without sound has no button', () => {
  const { container } = render(
    <SpeakerButton sound="none" reason={null} onToggle={() => undefined} />,
  );
  expect(container).toBeEmptyDOMElement();
});

test("the bar's button takes the bar's colour and only the tile's is light over the picture", () => {
  render(<SpeakerButton sound="muted" reason={null} onToggle={() => undefined} size="bar" />);
  expect(screen.getByRole('button')).toHaveClass(
    cssClass(styles, 'button'),
    cssClass(styles, 'bar'),
  );
  const css = readFileSync(join(__dirname, 'SpeakerButton.module.css'), 'utf8');
  expect(css).toMatch(/\.button \{[^}]*color: inherit;/);
  expect(css).toMatch(/\.bar \{[^}]*color: inherit;/);
  expect(css).toMatch(/\.tile \{[^}]*color: var\(--color-text-on-inverse\);/);
});

test('the button is at least 44 px on a phone', () => {
  render(<SpeakerButton sound="muted" reason={null} onToggle={() => undefined} />);
  expect(screen.getByRole('button')).toHaveClass(cssClass(styles, 'button'));
  // jsdom lays nothing out: the button is a --size-control square, as the bar's other icon
  // buttons are, and a touch screen makes that 44 px in the tokens.
  const css = readFileSync(join(__dirname, 'SpeakerButton.module.css'), 'utf8');
  expect(css).toMatch(
    /\.button \{[^}]*width: var\(--size-control\);[^}]*height: var\(--size-control\);/,
  );
  // The one touch rule is a small tile's: the speaker drawn in a chip's square keeps a finger's target.
  expect(css.match(/pointer: coarse/g)).toHaveLength(1);
  expect(css).toMatch(
    /@container \(width <= 240px\)[\s\S]*@media \(pointer: coarse\) \{\s*\.button\.tile::after \{[^}]*var\(--size-touch-target\)/,
  );
  const tokens = readFileSync(join(__dirname, '..', 'styles', 'tokens.css'), 'utf8');
  const touch = /@media \(pointer: coarse\) \{\s*:root \{[^}]*--size-control:\s*(\d+)px/.exec(
    tokens,
  )?.[1];
  expect(Number(touch)).toBeGreaterThanOrEqual(44);
});
