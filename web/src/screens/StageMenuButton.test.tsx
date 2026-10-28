import { act, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, expect, test, vi } from 'vitest';
import { HOVER_OPEN_MS, LONG_PRESS_MS, StageMenuButton } from './StageMenuButton';

/*
 * A control-bar button whose press opens its menu (`pressOpens`): the phone's speed (owner,
 * 2026-10-28). A press opens the menu and acts on nothing; resting the pointer on it opens nothing.
 */

afterEach(() => {
  vi.useRealTimers();
});

const SPEEDS = ['1', '2', '4', '8'].map((value) => ({ value, label: `${value}×` }));

function renderSpeed(onChoose = vi.fn<(value: string) => void>()) {
  render(
    <StageMenuButton
      label="Playback speed, 1×"
      title="Playback speed 1×"
      menuLabel="Playback speed"
      options={SPEEDS}
      value="1"
      pressOpens
      onChoose={onChoose}
    >
      1×
    </StageMenuButton>,
  );
  return { button: screen.getByRole('button', { name: 'Playback speed, 1×' }), onChoose };
}

const menu = () => screen.queryByRole('menu', { name: 'Playback speed' });

test('a click opens the menu, and a second click shuts it', () => {
  const { button } = renderSpeed();
  fireEvent.click(button, { detail: 1 });
  expect(menu()).not.toBeNull();
  expect(button).toHaveAttribute('aria-expanded', 'true');
  // The mouse or a finger leaves the focus on the button.
  expect(menu()?.contains(document.activeElement)).toBe(false);

  fireEvent.click(button, { detail: 1 });
  expect(menu()).toBeNull();
});

test('a pick from the menu chooses the speed and shuts the menu', () => {
  const { button, onChoose } = renderSpeed();
  fireEvent.click(button, { detail: 1 });
  fireEvent.click(screen.getByRole('menuitemradio', { name: '4×' }));
  expect(onChoose).toHaveBeenCalledWith('4');
  expect(menu()).toBeNull();
});

test('Enter or Space opens the menu with the focus in it', () => {
  const { button } = renderSpeed();
  button.focus();
  // A key's click has no pointer: its detail is 0.
  fireEvent.click(button, { detail: 0 });
  expect(menu()).not.toBeNull();
  expect(menu()?.contains(document.activeElement)).toBe(true);
});

test('a pointer resting on the button opens nothing', () => {
  vi.useFakeTimers();
  const { button } = renderSpeed();
  fireEvent.pointerOver(button, { pointerType: 'mouse' });
  act(() => {
    vi.advanceTimersByTime(HOVER_OPEN_MS * 2);
  });
  expect(menu()).toBeNull();
  // Then a click opens it, rather than shutting it.
  fireEvent.click(button, { detail: 1 });
  expect(menu()).not.toBeNull();
});

test('a long press opens the menu, and the click that ends it does not shut it', () => {
  vi.useFakeTimers();
  const { button } = renderSpeed();
  fireEvent.pointerDown(button, { pointerType: 'touch', clientX: 10, clientY: 10 });
  act(() => {
    vi.advanceTimersByTime(LONG_PRESS_MS);
  });
  expect(menu()).not.toBeNull();
  fireEvent.pointerUp(button, { pointerType: 'touch' });
  fireEvent.click(button, { detail: 1 });
  expect(menu()).not.toBeNull();
});

test('a value none of the options has checks none of them', () => {
  render(
    <StageMenuButton
      label="Playback speed, 0.5×"
      title="Playback speed 0.5×"
      menuLabel="Playback speed"
      options={SPEEDS}
      value="0.5"
      pressOpens
      onChoose={vi.fn()}
    >
      1×
    </StageMenuButton>,
  );
  fireEvent.click(screen.getByRole('button', { name: 'Playback speed, 0.5×' }), { detail: 1 });
  const rows = screen.getAllByRole('menuitemradio');
  expect(rows).toHaveLength(4);
  for (const row of rows) expect(row).toHaveAttribute('aria-checked', 'false');
});
