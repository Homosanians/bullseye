import { act, fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { useState } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { TIP_CLOSE_DELAY_MS } from '../components/InfoTip';
import { SCROLL_QUIET_MS } from '../components/useWheelNotches';
import { SpeakerButton, FINE_POINTER_QUERY } from './SpeakerButton';
import type { TileSound } from './useTileAudio';
import { currentVolume, resetVolumeForTests, setVolume, useVolume } from './volume';

/*
 * The speaker's volume slider: with a mouse only, one level for every tile, remembered by
 * this browser.
 */

function pointer(fine: boolean) {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query === FINE_POINTER_QUERY ? fine : false,
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
}

beforeEach(() => {
  window.localStorage.clear();
  resetVolumeForTests();
  pointer(true);
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

/** A speaker with the shared volume, its sound kept here as a tile's hook keeps it. */
function Speaker({ start = 'muted', onToggle }: { start?: TileSound; onToggle?: () => void }) {
  const [sound, setSound] = useState<TileSound>(start);
  const volume = useVolume();
  return (
    <SpeakerButton
      sound={sound}
      reason={null}
      size="bar"
      onToggle={() => {
        onToggle?.();
        setSound((was) => (was === 'on' ? 'muted' : 'on'));
      }}
      volume={{ value: volume, onChange: setVolume }}
    />
  );
}

/** The pointer moves onto 	arget, then the wheel turns there; false when the default was prevented. */
function wheelOver(target: Element, init: WheelEventInit): boolean {
  fireEvent.pointerMove(target);
  return fireEvent.wheel(target, init);
}

test('with a mouse, resting on the speaker opens an upright volume slider that closes soon after the pointer leaves', async () => {
  const user = userEvent.setup();
  const wait = (ms: number) => act(() => new Promise<void>((resolve) => setTimeout(resolve, ms)));
  render(<Speaker />);
  expect(screen.queryByRole('slider', { name: 'Volume' })).toBeNull();

  await user.hover(screen.getByRole('button', { name: 'Turn sound on' }));
  const slider = screen.getByRole('slider', { name: 'Volume' });
  expect(slider).toHaveValue('100');

  // Over to the slider: it stays.
  await user.unhover(screen.getByRole('button', { name: 'Turn sound on' }));
  await user.hover(slider);
  await wait(TIP_CLOSE_DELAY_MS * 2);
  expect(screen.getByRole('slider', { name: 'Volume' })).toBeInTheDocument();

  await user.unhover(slider);
  // Not at once: the pointer may be on its way back.
  expect(screen.getByRole('slider', { name: 'Volume' })).toBeInTheDocument();
  await wait(TIP_CLOSE_DELAY_MS + 50);
  expect(screen.queryByRole('slider', { name: 'Volume' })).toBeNull();
});

test('the keyboard opens the slider by focusing the speaker, and its arrows are the slider’s own', async () => {
  render(<Speaker />);
  await userEvent.tab();
  const slider = screen.getByRole('slider', { name: 'Volume' });
  // A native range: the arrows, Home and End and the value read out come with it.
  expect(slider).toHaveAttribute('type', 'range');
  expect(slider).toHaveAttribute('aria-valuetext', '100%');
  await userEvent.tab();
  expect(slider).toHaveFocus();
});

test('a focus the browser does not show, a tap on a touch screen laptop, opens no slider', () => {
  const matches = Object.getOwnPropertyDescriptor(Element.prototype, 'matches')?.value as (
    this: Element,
    selector: string,
  ) => boolean;
  vi.spyOn(Element.prototype, 'matches').mockImplementation(function (this: Element, selector) {
    return selector === ':focus-visible' ? false : matches.call(this, selector);
  });
  render(<Speaker />);
  act(() => {
    screen.getByRole('button', { name: 'Turn sound on' }).focus();
  });
  expect(screen.queryByRole('slider', { name: 'Volume' })).toBeNull();
  vi.restoreAllMocks();
});

test('the slider stands up: the style sheet turns the range and fills it from the bottom in the accent', () => {
  const css = readFileSync(join(__dirname, 'SpeakerButton.module.css'), 'utf8');
  expect(css).toMatch(/\.volume \{[^}]*writing-mode: vertical-lr;[^}]*direction: rtl;/);
  expect(css).toMatch(/\.volume \{[^}]*height: calc\(6 \* var\(--size-slider-thumb\)\);/);
  expect(css).toMatch(/to top,\s*var\(--color-accent\)/);
  expect(css).toMatch(/::-webkit-slider-runnable-track \{[^}]*width: var\(--size-slider-track\);/);
});

test('one volume for every tile, remembered by this browser, and the sound itself never', async () => {
  const user = userEvent.setup();
  const view = render(
    <>
      <Speaker />
      <Speaker />
    </>,
  );
  const [first] = screen.getAllByRole('button', { name: 'Turn sound on' });
  if (!first) throw new Error('no speaker');
  await user.hover(first);
  fireEvent.change(screen.getByRole('slider', { name: 'Volume' }), { target: { value: '40' } });

  expect(currentVolume()).toBe(0.4);
  expect(window.localStorage.getItem('bullseye.audio.volume')).toBe('0.4');
  await user.click(first);
  // The level is all this browser keeps.
  expect(window.localStorage).toHaveLength(1);

  view.unmount();
  resetVolumeForTests();
  render(<Speaker />);
  expect(currentVolume()).toBe(0.4);
  expect(screen.getByRole('button', { name: 'Turn sound on' })).toBeInTheDocument();
});

test('the volume at nothing shows the muted glyph and keeps the tile’s turn', async () => {
  const toggled = vi.fn();
  const user = userEvent.setup();
  render(<Speaker start="on" onToggle={toggled} />);
  const speaker = screen.getByRole('button', { name: 'Turn sound off' });
  expect(speaker.querySelector('.lucide-volume-2')).not.toBeNull();
  await user.hover(speaker);

  fireEvent.change(screen.getByRole('slider', { name: 'Volume' }), { target: { value: '0' } });

  expect(speaker.querySelector('.lucide-volume-x')).not.toBeNull();
  expect(screen.getByRole('button', { name: 'Turn sound off' })).toBe(speaker);
  expect(toggled).not.toHaveBeenCalled();
});

test('raising the volume from nothing on a muted tile turns its sound on', async () => {
  setVolume(0);
  const user = userEvent.setup();
  render(<Speaker />);
  await user.hover(screen.getByRole('button', { name: 'Turn sound on' }));

  fireEvent.change(screen.getByRole('slider', { name: 'Volume' }), { target: { value: '30' } });

  expect(screen.getByRole('button', { name: 'Turn sound off' })).toBeInTheDocument();
  expect(currentVolume()).toBe(0.3);
});

test('a touch screen has no slider: the speaker only mutes and unmutes', async () => {
  pointer(false);
  const user = userEvent.setup();
  render(<Speaker />);
  const speaker = screen.getByRole('button', { name: 'Turn sound on' });
  await user.hover(speaker);
  speaker.focus();
  expect(screen.queryByRole('slider')).toBeNull();
  await user.click(speaker);
  expect(screen.getByRole('button', { name: 'Turn sound off' })).toBeInTheDocument();
});

test('storage that cannot be read or written leaves the volume full and working', () => {
  vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
    throw new Error('blocked');
  });
  vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
    throw new Error('blocked');
  });
  expect(currentVolume()).toBe(1);
  setVolume(0.5);
  expect(currentVolume()).toBe(0.5);
});

test('the wheel over the speaker changes the volume by 5% a notch, shows the slider, and does not scroll the page', () => {
  setVolume(0.5);
  render(<Speaker start="on" />);
  const speaker = screen.getByRole('button', { name: 'Turn sound off' });
  expect(screen.queryByRole('slider', { name: 'Volume' })).toBeNull();

  expect(wheelOver(speaker, { deltaY: -100 })).toBe(false);
  expect(currentVolume()).toBe(0.55);
  // The slider shows while the wheel turns, as on a hover.
  const slider = screen.getByRole('slider', { name: 'Volume' });
  expect(slider).toHaveValue('55');
  // Over the slider too.
  wheelOver(slider, { deltaY: 100 });
  wheelOver(slider, { deltaY: 100 });
  expect(currentVolume()).toBe(0.45);
});

test('the wheel stops the volume at 100% and at 0%, where the glyph is the muted one', () => {
  setVolume(0.95);
  render(<Speaker start="on" />);
  const speaker = screen.getByRole('button', { name: 'Turn sound off' });
  wheelOver(speaker, { deltaY: -100 });
  wheelOver(speaker, { deltaY: -100 });
  expect(currentVolume()).toBe(1);
  for (let i = 0; i < 25; i += 1) wheelOver(speaker, { deltaY: 100 });
  expect(currentVolume()).toBe(0);
  expect(speaker.querySelector('.lucide-volume-x')).not.toBeNull();
  // The tile keeps its turn at nothing.
  expect(screen.getByRole('button', { name: 'Turn sound off' })).toBe(speaker);
});

test('a trackpad over the speaker adds its small deltas up to one notch', () => {
  setVolume(0.5);
  render(<Speaker start="on" />);
  const speaker = screen.getByRole('button', { name: 'Turn sound off' });
  wheelOver(speaker, { deltaY: -40 });
  wheelOver(speaker, { deltaY: -40 });
  expect(currentVolume()).toBe(0.5);
  wheelOver(speaker, { deltaY: -40 });
  expect(currentVolume()).toBe(0.55);
});

test('raising the volume from nothing with the wheel on a muted tile turns its sound on', () => {
  setVolume(0);
  render(<Speaker />);
  wheelOver(screen.getByRole('button', { name: 'Turn sound on' }), { deltaY: -100 });
  expect(currentVolume()).toBe(0.05);
  expect(screen.getByRole('button', { name: 'Turn sound off' })).toBeInTheDocument();
});

test('on a touch screen the wheel over the speaker changes nothing and the page scrolls', () => {
  pointer(false);
  setVolume(0.5);
  render(<Speaker start="on" />);
  expect(wheelOver(screen.getByRole('button', { name: 'Turn sound off' }), { deltaY: -100 })).toBe(
    true,
  );
  expect(currentVolume()).toBe(0.5);
});

test('a speaker scrolled under a still pointer takes no wheel: the page goes on scrolling', () => {
  setVolume(0.5);
  render(<Speaker start="on" />);
  const speaker = screen.getByRole('button', { name: 'Turn sound off' });
  // No move of the pointer onto it: the page's scroll brought it there.
  expect(fireEvent.wheel(speaker, { deltaY: -100 })).toBe(true);
  expect(currentVolume()).toBe(0.5);
});

test('while the page is scrolling, the wheel over the speaker passes through, and is the speaker’s once the page rests', async () => {
  setVolume(0.5);
  render(<Speaker start="on" />);
  const speaker = screen.getByRole('button', { name: 'Turn sound off' });
  fireEvent.pointerMove(speaker);
  fireEvent.scroll(document);
  expect(fireEvent.wheel(speaker, { deltaY: -100 })).toBe(true);
  // A wheel that went to the page counts as a scroll too.
  fireEvent.wheel(document.body, { deltaY: -100 });
  expect(fireEvent.wheel(speaker, { deltaY: -100 })).toBe(true);
  expect(currentVolume()).toBe(0.5);

  await act(() => new Promise<void>((resolve) => setTimeout(resolve, SCROLL_QUIET_MS + 50)));
  expect(fireEvent.wheel(speaker, { deltaY: -100 })).toBe(false);
  expect(currentVolume()).toBe(0.55);
});

test('a grid tile’s speaker that is not shown (opacity 0) ignores the wheel', () => {
  setVolume(0.5);
  render(
    <span style={{ opacity: 0 }}>
      <Speaker start="muted" />
    </span>,
  );
  expect(wheelOver(screen.getByRole('button', { name: 'Turn sound on' }), { deltaY: -100 })).toBe(
    true,
  );
  expect(currentVolume()).toBe(0.5);
});

test('the pointer leaving the speaker forgets a trackpad’s part of a notch', () => {
  setVolume(0.5);
  render(<Speaker start="on" />);
  const speaker = screen.getByRole('button', { name: 'Turn sound off' });
  wheelOver(speaker, { deltaY: -60 });
  fireEvent.pointerLeave(speaker.parentElement as Element);
  wheelOver(speaker, { deltaY: -60 });
  expect(currentVolume()).toBe(0.5);
  wheelOver(speaker, { deltaY: -60 });
  expect(currentVolume()).toBe(0.55);
});
