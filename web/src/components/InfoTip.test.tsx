import { TriangleAlert } from 'lucide-react';
import { act, fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test, vi } from 'vitest';
import { InfoTip } from './InfoTip';

afterEach(() => {
  vi.restoreAllMocks();
});

test('hovering and then clicking pins the tip; a second click closes it', async () => {
  const user = userEvent.setup();
  render(<InfoTip about="Days">Text.</InfoTip>);
  const button = screen.getByRole('button', { name: 'More about Days' });
  const tip = screen.getByRole('tooltip', { hidden: true });

  await user.hover(button);
  expect(tip).toHaveAttribute('data-open');
  await user.click(button);
  expect(tip).toHaveAttribute('data-open');
  // Pinned: it stays when the pointer leaves.
  await user.unhover(button);
  await new Promise((resolve) => setTimeout(resolve, 300));
  expect(tip).toHaveAttribute('data-open');

  await user.click(button);
  expect(tip).not.toHaveAttribute('data-open');
});

test('Escape and a press elsewhere close a pinned tip', async () => {
  const user = userEvent.setup();
  render(
    <>
      <InfoTip about="Days">Text.</InfoTip>
      <button type="button">Elsewhere</button>
    </>,
  );
  const button = screen.getByRole('button', { name: 'More about Days' });
  const tip = screen.getByRole('tooltip', { hidden: true });

  await user.hover(button);
  await user.click(button);
  await user.keyboard('{Escape}');
  expect(tip).not.toHaveAttribute('data-open');

  await user.click(button);
  expect(tip).toHaveAttribute('data-open');
  await user.click(screen.getByRole('button', { name: 'Elsewhere' }));
  await user.unhover(button);
  await new Promise((resolve) => setTimeout(resolve, 300));
  expect(tip).not.toHaveAttribute('data-open');
});

test('a badge shows its glyph and words, or the glyph alone, under the button name given', () => {
  const { rerender } = render(
    <InfoTip about="x" buttonLabel="Alert on Gate" badge={{ icon: TriangleAlert, text: 'Alert' }}>
      Text.
    </InfoTip>,
  );
  expect(screen.getByRole('button', { name: 'Alert on Gate' })).toHaveTextContent('Alert');
  rerender(
    <InfoTip
      about="x"
      buttonLabel="Alert on Gate"
      badge={{ icon: TriangleAlert, text: 'Alert', compact: true }}
    >
      Text.
    </InfoTip>,
  );
  const compact = screen.getByRole('button', { name: 'Alert on Gate' });
  expect(compact).not.toHaveTextContent('Alert');
});

/** Gives the button and the tip a place on the screen, which jsdom does not lay out. */
function place(
  button: { left: number; top: number; bottom: number },
  tip: { w: number; h: number },
) {
  const rect = (left: number, top: number, width: number, height: number): DOMRect => ({
    left,
    top,
    width,
    height,
    right: left + width,
    bottom: top + height,
    x: left,
    y: top,
    toJSON: () => ({}),
  });
  vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function (
    this: HTMLElement,
  ) {
    return this.getAttribute('role') === 'tooltip'
      ? rect(0, 0, tip.w, tip.h)
      : rect(button.left, button.top, 20, button.bottom - button.top);
  });
}

function openFixed() {
  render(
    <InfoTip about="x" buttonLabel="Alert" badge={{ icon: TriangleAlert, text: 'Alert' }} fixed>
      Text.
    </InfoTip>,
  );
  const button = screen.getByRole('button', { name: 'Alert' });
  const tip = screen.getByRole('tooltip', { hidden: true });
  act(() => {
    button.focus();
  });
  return { button, tip };
}

test('a fixed tip opens below its button, from the button edge', () => {
  window.innerWidth = 1024;
  window.innerHeight = 768;
  place({ left: 100, top: 100, bottom: 120 }, { w: 200, h: 80 });
  const { tip } = openFixed();
  expect(tip).toHaveStyle({ position: 'fixed', top: '128px', left: '100px' });
  expect(tip).not.toHaveAttribute('data-above');
});

test('a fixed tip stays inside the screen: clamped at the right, flipped above at the bottom', () => {
  window.innerWidth = 1024;
  window.innerHeight = 768;
  place({ left: 990, top: 700, bottom: 720 }, { w: 200, h: 100 });
  const { tip } = openFixed();
  // 1024 - 200 - 8 at the right; above the button (700 - 8 - 100) for want of room below.
  expect(tip).toHaveStyle({ left: '816px', top: '592px' });
  expect(tip).toHaveAttribute('data-above');
});

test('a fixed tip closes on a scroll and on a resize', () => {
  window.innerWidth = 1024;
  window.innerHeight = 768;
  place({ left: 100, top: 100, bottom: 120 }, { w: 200, h: 80 });
  const { button, tip } = openFixed();
  expect(tip).toHaveAttribute('data-open');
  fireEvent.scroll(window);
  expect(tip).not.toHaveAttribute('data-open');
  // Opened again, measured again; a resize closes it as well.
  act(() => {
    button.blur();
    button.focus();
  });
  expect(tip).toHaveAttribute('data-open');
  fireEvent(window, new Event('resize'));
  expect(tip).not.toHaveAttribute('data-open');
});
