import { act, fireEvent, render, screen } from '@testing-library/react';
import { useRef } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { IDLE_MS, useIdle } from './useIdle';

function Area({ enabled }: { enabled: boolean }) {
  const area = useRef<HTMLDivElement>(null);
  const idle = useIdle(area, enabled);
  return (
    <div ref={area} data-testid="area" data-idle={idle ? '' : undefined}>
      <button type="button">Controls</button>
    </div>
  );
}

beforeEach(() => {
  vi.useFakeTimers();
});

afterEach(() => {
  vi.useRealTimers();
});

test('goes idle after a few seconds without a touch, and a touch brings the controls back', () => {
  render(<Area enabled />);
  const area = screen.getByTestId('area');
  expect(area).not.toHaveAttribute('data-idle');

  act(() => {
    vi.advanceTimersByTime(IDLE_MS + 10);
  });
  expect(area).toHaveAttribute('data-idle');

  fireEvent.pointerDown(area);
  expect(area).not.toHaveAttribute('data-idle');
  act(() => {
    vi.advanceTimersByTime(IDLE_MS - 100);
  });
  expect(area).not.toHaveAttribute('data-idle');
  act(() => {
    vi.advanceTimersByTime(200);
  });
  expect(area).toHaveAttribute('data-idle');
});

test('a touch keeps pushing the idle time back', () => {
  render(<Area enabled />);
  const area = screen.getByTestId('area');

  for (let touches = 0; touches < 3; touches += 1) {
    act(() => {
      vi.advanceTimersByTime(IDLE_MS - 500);
    });
    fireEvent.pointerMove(area);
  }
  expect(area).not.toHaveAttribute('data-idle');
});

test('never idle while disabled', () => {
  render(<Area enabled={false} />);

  act(() => {
    vi.advanceTimersByTime(10 * IDLE_MS);
  });
  expect(screen.getByTestId('area')).not.toHaveAttribute('data-idle');
});
