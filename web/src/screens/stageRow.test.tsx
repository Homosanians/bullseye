import { act, fireEvent, render, screen, within } from '@testing-library/react';
import { createRef, useContext, useState } from 'react';
import { createPortal } from 'react-dom';
import { afterEach, beforeEach, expect, onTestFinished, test, vi } from 'vitest';
import { ZoomStore } from '../video/zoomStore';
import type { PtzControl } from './ptz/usePtz';
import { StageControls, type StageQuality } from './StageControls';
import { PlayheadSlotContext } from './timeline/playheadSlot';
import { StageMenuSlotContext } from './timeline/stageMenuSlot';

/*
 * One camera's bar on a phone held upright: one fixed row of five (StageRow), the speaker, Hold to
 * talk, PTZ, LQ/HQ and "⋯", spread evenly and never scrolling. LQ/HQ opens a Quality sheet, "⋯" a
 * sheet of the rest. The PTZ bar stands over the picture, outside the row.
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

/** A desktop window: no query of a phone matches. */
function desktop() {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: false,
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
}

beforeEach(phoneUpright);

afterEach(() => {
  vi.unstubAllGlobals();
});

function fullscreenEnabled() {
  Object.defineProperty(document, 'fullscreenEnabled', { configurable: true, value: true });
  onTestFinished(() => {
    Reflect.deleteProperty(document, 'fullscreenEnabled');
  });
}

/** Click to move only: the least a PTZ camera's bar shows while PTZ is on. */
const PTZ_CONTROL = {
  offer: { center: true, presets: false, centerApproximate: false },
  blocked: false,
  clickToMove: false,
  setClickToMove: () => undefined,
  followable: false,
} as unknown as PtzControl;

/** The scroller's event filter, as `TimeScroller` puts it in the bar's slot: its own button and state. */
function EventFilter() {
  const slot = useContext(StageMenuSlotContext);
  const [open, setOpen] = useState(false);
  if (!slot?.node) return null;
  return (
    <>
      {createPortal(
        <button
          type="button"
          aria-label="Event marks"
          onClick={() => {
            setOpen(true);
          }}
        />,
        slot.node,
      )}
      {open && <p>The event filter is open</p>}
    </>
  );
}

function Bar({
  quality,
  ptz = false,
  playhead = false,
  control = PTZ_CONTROL,
  talk = false,
  filter = false,
}: {
  quality?: StageQuality;
  ptz?: boolean;
  /** A standing scroller gives the playhead's place (a phone held upright, no clip range on). */
  playhead?: boolean;
  control?: PtzControl;
  /** A camera with sound that takes a voice: the speaker, Hold to talk and its settings. */
  talk?: boolean;
  /** The scroller's event filter in the bar's slot. */
  filter?: boolean;
}) {
  const [shown, setShown] = useState(false);
  const [slot, setSlot] = useState<HTMLElement | null>(null);
  const [line, setLine] = useState<HTMLElement | null>(null);
  const bar = (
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
        speaker={
          talk ? (
            <button type="button" aria-label="Turn sound on" data-slot="speaker">
              S
            </button>
          ) : undefined
        }
        talk={
          talk ? (
            <span data-slot="talk">
              <button type="button" aria-label="Hold to talk">
                T
              </button>
            </span>
          ) : undefined
        }
        talkSettings={
          talk ? (
            <button type="button" aria-label="Talk settings">
              TS
            </button>
          ) : undefined
        }
        settings={
          <button type="button" aria-label="Camera settings">
            S
          </button>
        }
      />
      {filter && <EventFilter />}
    </StageMenuSlotContext>
  );
  if (!playhead) return bar;
  return (
    <PlayheadSlotContext value={{ node: line, set: setLine }}>
      <section aria-label="Time">
        <span ref={setLine} />
      </section>
      {bar}
    </PlayheadSlotContext>
  );
}

const QUALITY: StageQuality = { value: 'main', onChange: () => undefined };

/** The row of the bar: the toolbar's own row of controls. */
function rowOf(): HTMLElement {
  const bar = screen.getByRole('toolbar', { name: 'Controls of Gate' });
  const row = bar.querySelector<HTMLElement>(':scope > [data-row]');
  if (row === null) throw new Error('no row');
  return row;
}

/** The slots of the row, in order, each with whether it is seen. */
function slotsOf(row: HTMLElement) {
  return Array.from(row.querySelectorAll<HTMLElement>(':scope > [data-slot]')).map((slot) => ({
    slot: slot.dataset.slot,
    seen: getComputedStyle(slot).visibility !== 'hidden',
  }));
}

/**
 * Opens "⋯" and gives the names of its sheet's rows, in order. The rows are read from the buttons
 * held out of sight, once they have come (an observer's callback, after the render).
 */
async function openMore(): Promise<string[]> {
  await act(async () => {
    await Promise.resolve();
  });
  fireEvent.click(within(rowOf()).getByRole('button', { name: 'More controls' }));
  const sheet = screen.getByRole('dialog', { name: 'Gate' });
  return within(sheet)
    .getAllByRole('menuitem')
    .map((row) => row.textContent);
}

test('the live row is exactly the speaker, Hold to talk, PTZ, LQ/HQ and More, in that order', () => {
  render(<Bar playhead talk ptz quality={QUALITY} />);
  const row = rowOf();
  expect(slotsOf(row)).toEqual([
    { slot: 'speaker', seen: true },
    { slot: 'talk', seen: true },
    { slot: 'ptz', seen: true },
    { slot: 'quality', seen: true },
    { slot: 'more', seen: true },
  ]);
  const names = within(row)
    .getAllByRole('button')
    .map((button) => button.getAttribute('aria-label'));
  expect(names).toEqual([
    'Turn sound on',
    'Hold to talk',
    'PTZ',
    'Picture quality, HQ',
    'More controls',
  ]);
});

test('the row never scrolls and has no corner over the picture', () => {
  fullscreenEnabled();
  render(<Bar playhead talk quality={QUALITY} />);
  const bar = screen.getByRole('toolbar', { name: 'Controls of Gate' });
  expect(bar).not.toHaveAttribute('data-scroll');
  expect(bar).not.toHaveAttribute('data-more');
  // Full screen is a row of "⋯", never a button over the picture's corner.
  expect(screen.queryByRole('button', { name: 'Full screen' })).toBeNull();
});

test('a camera without sound, talk or PTZ has no slot for them, and the rest spread', () => {
  render(<Bar playhead quality={QUALITY} />);
  expect(slotsOf(rowOf()).map((each) => each.slot)).toEqual(['quality', 'more']);
});

test('LQ/HQ shows the quality chosen and opens a Quality sheet of both, the chosen one checked', () => {
  const onChange = vi.fn();
  render(<Bar playhead quality={{ value: 'main', onChange }} />);
  const button = within(rowOf()).getByRole('button', { name: 'Picture quality, HQ' });
  expect(button).toHaveTextContent('HQ');
  fireEvent.click(button);
  const sheet = screen.getByRole('dialog', { name: 'Quality' });
  const high = within(sheet).getByRole('menuitemradio', { name: 'High quality' });
  const low = within(sheet).getByRole('menuitemradio', { name: 'Low quality' });
  expect(high).toHaveAttribute('aria-checked', 'true');
  expect(low).toHaveAttribute('aria-checked', 'false');
  fireEvent.click(low);
  expect(onChange).toHaveBeenCalledWith('sub');
  expect(screen.queryByRole('dialog', { name: 'Quality' })).toBeNull();
});

test('a fallback marks LQ/HQ with the warning dot, and its reason is one warning line in the Quality sheet, not over the picture', () => {
  render(<Bar playhead quality={{ ...QUALITY, fallback: { reason: REASON } }} />);
  const button = within(rowOf()).getByRole('button', {
    name: "Picture quality, HQ, main stream couldn't start",
  });
  expect(button.querySelector('[data-tone="warning"]')).not.toBeNull();
  expect(screen.queryByTestId('quality-why')).toBeNull();
  expect(screen.queryByText(REASON)).toBeNull();
  fireEvent.click(button);
  const sheet = screen.getByRole('dialog', { name: 'Quality' });
  const line = within(sheet).getByText(REASON);
  expect(line).toBeVisible();
  expect(sheet.querySelector('[data-tone="warning"]')).not.toBeNull();
});

test('picking the chosen quality again in the sheet retries a fallback that can be retried', () => {
  const retry = vi.fn();
  render(<Bar playhead quality={{ ...QUALITY, fallback: { reason: REASON, retry } }} />);
  fireEvent.click(within(rowOf()).getByRole('button', { name: /^Picture quality, HQ/ }));
  fireEvent.click(screen.getByRole('menuitemradio', { name: 'High quality' }));
  expect(retry).toHaveBeenCalledTimes(1);
});

test('live, "⋯" opens a sheet named after the camera: Talk settings, Full screen, Events on the timeline, Camera settings, Debug, Help', async () => {
  fullscreenEnabled();
  render(<Bar playhead talk filter quality={QUALITY} />);
  expect(await openMore()).toEqual([
    'Talk settings',
    'Full screen',
    'Events on the timeline',
    'Camera settings',
    'Debug',
    'Help',
  ]);
});

test('a row of "⋯" a camera or a user lacks is not there', async () => {
  render(<Bar playhead quality={QUALITY} />);
  // No talk, no full screen in this browser, no event filter in the slot.
  expect(await openMore()).toEqual(['Camera settings', 'Debug', 'Help']);
});

test('Debug in "⋯" turns the same switch as the Debug button and the key', async () => {
  render(<Bar playhead quality={QUALITY} />);
  await openMore();
  fireEvent.click(screen.getByRole('menuitem', { name: 'Debug' }));
  expect(screen.queryByRole('dialog', { name: 'Gate' })).toBeNull();
  // The bar's own Debug button, held out of sight: unseen, its name is not read out.
  const held = document.querySelector('button[aria-label="Debug"]');
  expect(held).toHaveAttribute('aria-pressed', 'true');
  // The key turns it off again: one switch.
  fireEvent.keyDown(document.body, { key: 'D', shiftKey: true });
  expect(held).toHaveAttribute('aria-pressed', 'false');
});

test('Help in "⋯" opens the keyboard shortcuts, and they stay open', async () => {
  render(<Bar playhead quality={QUALITY} />);
  await openMore();
  fireEvent.click(screen.getByRole('menuitem', { name: 'Help' }));
  expect(await screen.findByRole('dialog', { name: 'Keyboard shortcuts' })).toBeInTheDocument();
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 50));
  });
  expect(screen.getByRole('dialog', { name: 'Keyboard shortcuts' })).toBeInTheDocument();
});

test('Events on the timeline opens the event filter the scroller keeps, not a copy of it', async () => {
  render(<Bar playhead filter quality={QUALITY} />);
  await openMore();
  fireEvent.click(screen.getByRole('menuitem', { name: 'Events on the timeline' }));
  expect(screen.getByText('The event filter is open')).toBeInTheDocument();
});

test('a main stream slow to start is said by the dot alone: no line over the picture, no empty tray', () => {
  const slow = 'Main stream is slow to start. Showing the sub stream.';
  const { container } = render(
    <Bar playhead quality={{ ...QUALITY, fallback: { reason: slow, quiet: true } }} />,
  );
  const button = within(rowOf()).getByRole('button', {
    name: 'Picture quality, HQ, main stream is slow to start',
  });
  expect(button.querySelector('[data-tone="warning"]')).not.toBeNull();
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
  const row = rowOf();
  fireEvent.click(within(row).getByRole('button', { name: 'PTZ' }));
  expect(within(row).getByRole('button', { name: 'PTZ' })).toHaveAttribute('aria-pressed', 'true');
  expect(container.querySelector('[data-over]')).toBeNull();
});

test('PTZ toggle in the row opens PTZ, its bar over the picture outside the row', () => {
  render(<Bar ptz />);
  const row = rowOf();
  const toggle = within(row).getByRole('button', { name: 'PTZ' });
  expect(toggle).toBeVisible();
  expect(screen.queryByRole('button', { name: 'Click to move' })).toBeNull();

  fireEvent.click(toggle);
  expect(toggle).toHaveAttribute('aria-pressed', 'true');
  const clickToMove = screen.getByRole('button', { name: 'Click to move' });
  expect(clickToMove).toBeVisible();
  expect(row.contains(clickToMove)).toBe(false);
});

test('on a phone, live, the capsule on the playhead holds Back and Pause, and the row has neither', () => {
  render(<Bar playhead quality={QUALITY} />);
  const capsule = within(screen.getByRole('region', { name: 'Time' })).getByRole('group', {
    name: 'Playback controls',
  });
  const names = within(capsule)
    .getAllByRole('button')
    .map((button) => button.getAttribute('aria-label'));
  expect(names).toEqual(['Back 10 seconds', 'Pause']);
  const row = screen.getByRole('toolbar', { name: 'Controls of Gate' });
  expect(within(row).queryByRole('button', { name: /^Back / })).toBeNull();
  expect(within(row).queryByRole('button', { name: 'Pause' })).toBeNull();
});

test('live has no step forward and no speed on a phone, in the capsule or the row', () => {
  render(<Bar playhead quality={QUALITY} />);
  expect(screen.queryByRole('button', { name: /^Forward / })).toBeNull();
  expect(screen.queryByRole('button', { name: /Playback speed/ })).toBeNull();
});

test('without a scroller to stand on, a phone keeps Back and Pause in the row, first', () => {
  render(<Bar quality={QUALITY} />);
  expect(screen.queryByRole('group', { name: 'Playback controls' })).toBeNull();
  const row = screen.getByRole('toolbar', { name: 'Controls of Gate' });
  const names = within(row)
    .getAllByRole('button')
    .map((button) => button.getAttribute('aria-label'));
  expect(names.slice(0, 2)).toEqual(['Back 10 seconds', 'Pause']);
});

test('the desktop bar is unchanged: LQ/HQ and Full screen at its end, no row of five, no "⋯" sheet', () => {
  desktop();
  fullscreenEnabled();
  render(<Bar talk ptz quality={QUALITY} />);
  const bar = screen.getByRole('toolbar', { name: 'Controls of Gate' });
  expect(bar.querySelector(':scope > [data-row]')).toBeNull();
  expect(within(bar).getByRole('radiogroup', { name: 'Picture quality' })).toBeInTheDocument();
  expect(within(bar).getByRole('button', { name: 'Full screen' })).toBeInTheDocument();
  expect(within(bar).getByRole('button', { name: 'Talk settings' })).toBeInTheDocument();
  expect(within(bar).queryByRole('button', { name: 'More controls' })).toBeNull();
});

test('in full screen the sheets of "⋯" and LQ/HQ are drawn in the picture shown full screen, and the row stays live behind them only while they are open', async () => {
  fullscreenEnabled();
  const { container } = render(
    <figure aria-label="Gate">
      <Bar playhead quality={QUALITY} />
    </figure>,
  );
  const figure = container.querySelector('figure');
  Object.defineProperty(document, 'fullscreenElement', { configurable: true, get: () => figure });
  onTestFinished(() => {
    Reflect.deleteProperty(document, 'fullscreenElement');
  });
  await openMore();
  const sheet = screen.getByRole('dialog', { name: 'Gate' });
  // Only the element in full screen is drawn: the sheet is in it, and nothing holding it is inert.
  expect(figure?.contains(sheet)).toBe(true);
  expect(sheet.closest('[inert]')).toBeNull();
  // What is behind the sheet in the picture is inert while it is open.
  expect(rowOf().closest('[inert]')).not.toBeNull();
  fireEvent.click(within(sheet).getByRole('button', { name: 'Close' }));
  expect(rowOf().closest('[inert]')).toBeNull();
  fireEvent.click(within(rowOf()).getByRole('button', { name: 'Picture quality, HQ' }));
  expect(figure?.contains(screen.getByRole('dialog', { name: 'Quality' }))).toBe(true);
});
