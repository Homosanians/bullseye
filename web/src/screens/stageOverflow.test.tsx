import { act, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { fallbackShort, QualitySwitch } from './StageControls';
import { StageOverflow } from './StageOverflow';

const REASON = "Main stream couldn't start. Showing the sub stream.";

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

test('a fallback puts a warning dot on "⋯" and says why in its name', () => {
  render(
    <StageOverflow mark="main stream couldn't start">
      <button type="button">Help</button>
    </StageOverflow>,
  );
  const more = screen.getByRole('button', { name: "More controls, main stream couldn't start" });
  expect(more.querySelector('[data-tone="warning"]')).not.toBeNull();
});

test('without a fallback "⋯" has no dot', () => {
  render(
    <StageOverflow>
      <button type="button">Help</button>
    </StageOverflow>,
  );
  expect(
    screen.getByRole('button', { name: 'More controls' }).querySelector('[data-tone]'),
  ).toBeNull();
});

test('in the tray the switch has the reason and the retry hint as a muted line under it, and as its description', () => {
  const retry = vi.fn();
  render(
    <StageOverflow mark={fallbackShort(REASON)}>
      <QualitySwitch
        quality={{ value: 'main', onChange: vi.fn(), fallback: { reason: REASON, retry } }}
      />
    </StageOverflow>,
  );
  fireEvent.click(
    screen.getByRole('button', { name: "More controls, main stream couldn't start" }),
  );
  const hq = screen.getByRole('radio', { name: 'High quality (main stream)' });
  expect(hq).toHaveAccessibleDescription(`${REASON} Pick HQ again to retry.`);
  const line = screen.getByTestId('quality-why');
  expect(line).toHaveTextContent(`${REASON} Pick HQ again to retry.`);
  // Said once to a screen reader: by the description, not by the line too.
  expect(line).toHaveAttribute('aria-hidden', 'true');
  expect(
    screen.getByRole('button', { name: "More controls, main stream couldn't start" }),
  ).toBeInTheDocument();
});

test('a wider screen has no tray and no line: the bar shows the switch with its dot and tooltip only', () => {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: false,
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
  render(
    <StageOverflow mark={fallbackShort(REASON)}>
      <QualitySwitch quality={{ value: 'main', onChange: vi.fn(), fallback: { reason: REASON } }} />
    </StageOverflow>,
  );
  expect(screen.queryByTestId('quality-why')).toBeNull();
  expect(screen.queryByRole('button', { name: /More controls/ })).toBeNull();
});

test('the short reason of "⋯" is the first sentence, lower case, without its stop', () => {
  expect(fallbackShort(REASON)).toBe("main stream couldn't start");
  expect(
    fallbackShort("The camera isn't sending the main stream now. Showing the sub stream."),
  ).toBe("the camera isn't sending the main stream now");
});

test('the line has no retry hint where a retry cannot help', () => {
  const reason = "This device can't play the main stream. Showing the sub stream.";
  render(
    <StageOverflow>
      <QualitySwitch quality={{ value: 'main', onChange: vi.fn(), fallback: { reason } }} />
    </StageOverflow>,
  );
  fireEvent.click(screen.getByRole('button', { name: 'More controls' }));
  expect(screen.getByTestId('quality-why')).toHaveTextContent(reason);
  expect(screen.getByTestId('quality-why')).not.toHaveTextContent('again');
  expect(
    screen.getByRole('radio', { name: 'High quality (main stream)' }),
  ).toHaveAccessibleDescription(reason);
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
