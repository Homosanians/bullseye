import { act, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { StageOverflow } from './StageOverflow';

/*
 * The "⋯" tray of a phone held upright (StageOverflow) over the camera grid, which takes the focus
 * (a `ul` with a tabindex). A press on a control in the tray that takes no focus (LQ/HQ's label)
 * must leave the tray open, so that it chooses.
 */

beforeEach(() => {
  // A phone held upright: every query matches.
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: true,
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
});

afterEach(() => {
  vi.unstubAllGlobals();
});

/** Where a browser puts the focus on a press of `element`: the nearest focusable thing around it. */
function focusAsABrowserDoes(element: HTMLElement) {
  const target = element.closest<HTMLElement>('[tabindex], button, a[href], input');
  target?.focus();
}

test('a tap on a label in the tray leaves the tray open when the focus moves after the tap', () => {
  render(
    <ul tabIndex={-1} aria-label="Cameras">
      <li>
        <StageOverflow>
          <label>
            <input type="radio" name="quality" className="sr-only" aria-label="Low quality" />
            <span>LQ</span>
          </label>
        </StageOverflow>
      </li>
    </ul>,
  );
  const more = screen.getByRole('button', { name: 'More controls' });
  fireEvent.click(more);
  expect(more).toHaveAttribute('aria-expanded', 'true');

  // A touch tap: pointerdown and pointerup, and only then the compatibility mousedown, which
  // moves the focus.
  const label = screen.getByText('LQ');
  fireEvent.pointerDown(label);
  fireEvent.pointerUp(label);
  act(() => {
    focusAsABrowserDoes(label);
  });
  expect(more).toHaveAttribute('aria-expanded', 'true');
  fireEvent.click(label);
  expect(screen.getByRole('radio', { name: 'Low quality' })).toBeChecked();
  expect(more).toHaveAttribute('aria-expanded', 'true');
});

test('the focus leaving the tray for the grid by itself still shuts the tray', () => {
  render(
    <ul tabIndex={-1} aria-label="Cameras">
      <li>
        <StageOverflow>
          <button type="button">Help</button>
        </StageOverflow>
      </li>
    </ul>,
  );
  const more = screen.getByRole('button', { name: 'More controls' });
  fireEvent.click(more);
  act(() => {
    screen.getByRole('list', { name: 'Cameras' }).focus();
  });
  expect(more).toHaveAttribute('aria-expanded', 'false');
});
