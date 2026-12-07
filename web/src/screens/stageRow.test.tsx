import { fireEvent, render, screen, within } from '@testing-library/react';
import { createRef, useState } from 'react';
import { afterEach, beforeEach, expect, onTestFinished, test, vi } from 'vitest';
import { ZoomStore } from '../video/zoomStore';
import type { PtzControl } from './ptz/usePtz';
import { StageControls, type StageQuality } from './StageControls';
import { StageMenuSlotContext } from './timeline/stageMenuSlot';

/*
 * One camera's bar on a phone held upright: every control in one
 * row that scrolls sideways (StageRow), nothing behind "⋯". The PTZ bar and a fallback's reason
 * stand over the picture, outside the scrolling row.
 */

const REASON = "Main stream couldn't start. Showing the sub stream.";

/** A phone held upright: `PHONE_UPRIGHT_QUERY` matches, and so does every narrower query. */
function phoneUpright() {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query.includes('max-width: 599px'),
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
}

beforeEach(phoneUpright);

afterEach(() => {
  vi.unstubAllGlobals();
});

/** Click to move only: the least a PTZ camera's bar shows while PTZ is on. */
const PTZ_CONTROL = {
  offer: { center: true, presets: false, centerApproximate: false },
  blocked: false,
  clickToMove: false,
  setClickToMove: () => undefined,
  followable: false,
} as unknown as PtzControl;

function Bar({
  quality,
  ptz = false,
  control = PTZ_CONTROL,
}: {
  quality?: StageQuality;
  ptz?: boolean;
  control?: PtzControl;
}) {
  const [shown, setShown] = useState(false);
  const [slot, setSlot] = useState<HTMLElement | null>(null);
  return (
    <StageMenuSlotContext value={{ node: slot, set: setSlot }}>
      <StageControls
        name="Gate"
        figure={createRef<HTMLElement>()}
        hold={createRef<HTMLCanvasElement>()}
        zoom={new ZoomStore()}
        frontVideo={() => null}
        picture
        pause={{ at: null, onChange: () => undefined }}
        quality={quality}
        ptz={ptz ? { shown, onChange: setShown, lens: false, control } : undefined}
        seekBack={() => undefined}
        settings={
          <button type="button" aria-label="Camera settings">
            S
          </button>
        }
      />
    </StageMenuSlotContext>
  );
}

const QUALITY: StageQuality = { value: 'main', onChange: () => undefined };

test('phone live bar has no More controls button', () => {
  render(<Bar quality={QUALITY} />);
  const bar = screen.getByRole('toolbar', { name: 'Controls of Gate' });
  expect(within(bar).queryByRole('button', { name: /More controls/ })).toBeNull();
  // Every control is in the row, seen without a press.
  for (const name of ['Camera settings', 'Keyboard shortcuts', 'Debug']) {
    expect(within(bar).getByRole('button', { name })).toBeVisible();
  }
  expect(within(bar).getByRole('radiogroup', { name: 'Picture quality' })).toBeVisible();
});

test('phone bar scrolls sideways, with the event filter slot last in the row', () => {
  const { container } = render(<Bar quality={QUALITY} />);
  const bar = screen.getByRole('toolbar', { name: 'Controls of Gate' });
  expect(bar).toHaveAttribute('data-scroll');
  const row = bar.querySelector(':scope > [data-row]');
  expect(row).not.toBeNull();
  // The scroller's event filter goes in the last place of the row, not in a tray.
  expect(row?.lastElementChild?.tagName).toBe('SPAN');
  expect(container.querySelector('[data-tray]')).toBeNull();
});

test('fallback marks LQ/HQ', () => {
  render(<Bar quality={{ ...QUALITY, fallback: { reason: REASON } }} />);
  const bar = screen.getByRole('toolbar', { name: 'Controls of Gate' });
  const quality = within(bar).getByRole('radiogroup', {
    name: "Picture quality, main stream couldn't start",
  });
  expect(quality.querySelector('[data-tone="warning"]')).not.toBeNull();
  // The reason is still a line for a touch screen, over the picture and outside the scrolling row.
  const line = screen.getByTestId('quality-why');
  expect(line).toHaveTextContent(REASON);
  expect(line).toHaveAttribute('aria-hidden', 'true');
  expect(bar.querySelector(':scope > [data-row]')?.contains(line)).toBe(false);
});

test('a main stream slow to start is said by the dot alone: no line over the picture, no empty tray', () => {
  const slow = 'Main stream is slow to start. Showing the sub stream.';
  const { container } = render(
    <Bar quality={{ ...QUALITY, fallback: { reason: slow, quiet: true } }} />,
  );
  const bar = screen.getByRole('toolbar', { name: 'Controls of Gate' });
  const quality = within(bar).getByRole('radiogroup', {
    name: 'Picture quality, main stream is slow to start',
  });
  // The dot stays, with the sentence on its tooltip and in its description.
  expect(quality.querySelector('[data-tone="warning"]')).not.toBeNull();
  const high = within(quality).getByRole('radio', { name: /High quality/ });
  expect(high).toHaveAccessibleDescription(slow);
  expect(high.closest('label')).toHaveAttribute('title', slow);
  expect(screen.queryByTestId('quality-why')).toBeNull();
  expect(container.querySelector('[data-over]')).toBeNull();
});

test('a pad-only camera with PTZ shown leaves no empty tray over the picture', () => {
  // No Click to move, no Pick a target, no presets: the bar over the picture has nothing to hold.
  const padOnly = {
    ...PTZ_CONTROL,
    offer: { center: false, presets: false, centerApproximate: false },
  } as unknown as PtzControl;
  const { container } = render(<Bar ptz control={padOnly} />);
  const bar = screen.getByRole('toolbar', { name: 'Controls of Gate' });
  const row = bar.querySelector<HTMLElement>(':scope > [data-row]') as HTMLElement;
  fireEvent.click(within(row).getByRole('button', { name: 'PTZ' }));
  expect(within(row).getByRole('button', { name: 'PTZ' })).toHaveAttribute('aria-pressed', 'true');
  expect(container.querySelector('[data-over]')).toBeNull();
});

test('PTZ toggle in the row opens PTZ', () => {
  render(<Bar ptz />);
  const bar = screen.getByRole('toolbar', { name: 'Controls of Gate' });
  const row = bar.querySelector<HTMLElement>(':scope > [data-row]') as HTMLElement;
  const toggle = within(row).getByRole('button', { name: 'PTZ' });
  expect(toggle).toBeVisible();
  expect(screen.queryByRole('button', { name: 'Click to move' })).toBeNull();

  fireEvent.click(toggle);
  expect(toggle).toHaveAttribute('aria-pressed', 'true');
  const clickToMove = screen.getByRole('button', { name: 'Click to move' });
  expect(clickToMove).toBeVisible();
  // Over the picture, not in the scrolling row: it never scrolls away with the row.
  expect(row.contains(clickToMove)).toBe(false);
});

test('Full screen is an icon at the picture corner, not in the row, and PTZ follows the speed', () => {
  Object.defineProperty(document, 'fullscreenEnabled', { configurable: true, value: true });
  onTestFinished(() => {
    Reflect.deleteProperty(document, 'fullscreenEnabled');
  });
  render(<Bar ptz quality={QUALITY} />);
  const bar = screen.getByRole('toolbar', { name: 'Controls of Gate' });
  const row = bar.querySelector(':scope > [data-row]');
  const full = within(bar).getByRole('button', { name: 'Full screen' });
  // Over the picture's corner, never cut by the row's edge.
  expect(row?.contains(full)).toBe(false);
  expect(full.closest('[role="toolbar"]')).toBe(bar);
  const names = Array.from(row?.querySelectorAll('button[aria-label]') ?? []).map((button) =>
    button.getAttribute('aria-label'),
  );
  expect(names).not.toContain('Full screen');
  expect(names[names.indexOf('Playback speed, 1×') + 1]).toBe('PTZ');
});
