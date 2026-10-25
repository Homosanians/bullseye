import { act, renderHook } from '@testing-library/react';
import { afterEach, describe, expect, test, vi } from 'vitest';
import {
  IDLE,
  TAP_SHOW_MS,
  asLabelMode,
  isEngaged,
  labelView,
  reduceEngagement,
  useEngagement,
  type Engagement,
  type EngagementEvent,
} from './tileLabels';

afterEach(() => {
  vi.useRealTimers();
});

const focusTarget = (visible: boolean) =>
  ({
    matches: (selector: string) => selector === ':focus-visible' && visible,
  }) as unknown as EventTarget;
const keyboard = focusTarget(true);
const pointerFocus = focusTarget(false);

const run = (...events: EngagementEvent[]): Engagement =>
  events.reduce<Engagement>(reduceEngagement, IDLE);

describe('what draws attention to a tile', () => {
  test('the pointer, the focus and a tap each engage it, and each lets go on its own', () => {
    expect(isEngaged(IDLE)).toBe(false);
    expect(isEngaged(run('pointerEnter'))).toBe(true);
    expect(isEngaged(run('focusIn'))).toBe(true);
    expect(isEngaged(run('tap'))).toBe(true);
    expect(isEngaged(run('pointerEnter', 'pointerLeave'))).toBe(false);
    // The pointer leaves but the keyboard focus is still there: still engaged.
    expect(isEngaged(run('pointerEnter', 'focusIn', 'pointerLeave'))).toBe(true);
    expect(isEngaged(run('focusIn', 'focusOut'))).toBe(false);
    expect(isEngaged(run('tap', 'tapEnd'))).toBe(false);
  });

  test('a tap on a touch screen shows for three seconds and then goes', () => {
    vi.useFakeTimers();
    const { result } = renderHook(() => useEngagement());

    act(() => {
      result.current.handlers.onPointerDown({ pointerType: 'touch' });
    });
    expect(isEngaged(result.current.engagement)).toBe(true);
    act(() => {
      vi.advanceTimersByTime(TAP_SHOW_MS - 1);
    });
    expect(isEngaged(result.current.engagement)).toBe(true);
    act(() => {
      vi.advanceTimersByTime(1);
    });
    expect(isEngaged(result.current.engagement)).toBe(false);
    expect(TAP_SHOW_MS).toBe(3000);
  });

  test('a tap that also focuses the button does not keep the name up past three seconds', () => {
    vi.useFakeTimers();
    const { result } = renderHook(() => useEngagement());
    act(() => {
      result.current.handlers.onPointerDown({ pointerType: 'touch' });
      result.current.handlers.onFocus({ target: pointerFocus });
    });
    expect(isEngaged(result.current.engagement)).toBe(true);
    act(() => {
      vi.advanceTimersByTime(TAP_SHOW_MS);
    });
    expect(isEngaged(result.current.engagement)).toBe(false);
    // The label of the engagement is hidden again for a live tile on hover.
    expect(labelView('hover', true, isEngaged(result.current.engagement)).visible).toBe(false);
  });

  test('a second tap starts the three seconds again', () => {
    vi.useFakeTimers();
    const { result } = renderHook(() => useEngagement());
    act(() => {
      result.current.handlers.onPointerDown({ pointerType: 'touch' });
    });
    act(() => {
      vi.advanceTimersByTime(2000);
    });
    act(() => {
      result.current.handlers.onPointerDown({ pointerType: 'touch' });
    });
    act(() => {
      vi.advanceTimersByTime(2000);
    });
    expect(isEngaged(result.current.engagement)).toBe(true);
    act(() => {
      vi.advanceTimersByTime(1000);
    });
    expect(isEngaged(result.current.engagement)).toBe(false);
  });

  test('a mouse press is no tap, and the enter and leave around a touch are not hovering', () => {
    const { result } = renderHook(() => useEngagement());
    act(() => {
      result.current.handlers.onPointerDown({ pointerType: 'mouse' });
      result.current.handlers.onPointerEnter({ pointerType: 'touch' });
    });
    expect(isEngaged(result.current.engagement)).toBe(false);
    act(() => {
      result.current.handlers.onPointerEnter({ pointerType: 'mouse' });
    });
    expect(isEngaged(result.current.engagement)).toBe(true);
  });

  test('the focus moving inside the tile is not leaving it', () => {
    const { result } = renderHook(() => useEngagement());
    const inside = document.createElement('div');
    const child = document.createElement('button');
    inside.append(child);
    act(() => {
      result.current.handlers.onFocus({ target: keyboard });
    });
    act(() => {
      result.current.handlers.onBlur({ relatedTarget: child, currentTarget: inside });
    });
    expect(isEngaged(result.current.engagement)).toBe(true);
    act(() => {
      result.current.handlers.onBlur({ relatedTarget: null, currentTarget: inside });
    });
    expect(isEngaged(result.current.engagement)).toBe(false);
  });

  test('a setting the server does not know is the default', () => {
    expect(asLabelMode('hover')).toBe('hover');
    expect(asLabelMode('sometimes')).toBe('hover');
    expect(asLabelMode(undefined)).toBe('hover');
  });
});

describe('what the label shows', () => {
  test('always shows the name and the state, live or not, pointed at or not', () => {
    for (const live of [true, false]) {
      for (const engaged of [true, false]) {
        expect(labelView('always', live, engaged)).toEqual({
          visible: true,
          name: true,
          status: true,
          badge: false,
        });
      }
    }
  });

  test('on hover, Live and the name show only while the tile is engaged', () => {
    expect(labelView('hover', true, false).visible).toBe(false);
    expect(labelView('hover', true, true)).toEqual({
      visible: true,
      name: true,
      status: true,
      badge: false,
    });
  });

  test('on hover, any state besides Live shows without hover, with the name beside it', () => {
    expect(labelView('hover', false, false)).toEqual({
      visible: true,
      name: true,
      status: true,
      badge: false,
    });
  });

  test('off shows nothing while live and not pointed at', () => {
    expect(labelView('off', true, false).visible).toBe(false);
  });

  test('off shows a state besides Live as a compact badge, the word only', () => {
    expect(labelView('off', false, false)).toEqual({
      visible: true,
      name: false,
      status: true,
      badge: true,
    });
  });

  test('off shows the name when the tile is engaged, and the state if it is not Live', () => {
    expect(labelView('off', true, true)).toEqual({
      visible: true,
      name: true,
      status: false,
      badge: false,
    });
    expect(labelView('off', false, true)).toEqual({
      visible: true,
      name: true,
      status: true,
      badge: false,
    });
  });
});
