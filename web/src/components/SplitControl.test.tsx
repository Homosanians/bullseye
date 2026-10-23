import { fireEvent, render, screen } from '@testing-library/react';
import { useState } from 'react';
import { expect, test, vi } from 'vitest';
import { clampShare, shareAfterKey, shareAtPoint, SplitControl } from './SplitControl';

function Harness({ start = 30, onChange }: { start?: number; onChange?: (value: number) => void }) {
  const [value, setValue] = useState(start);
  return (
    <SplitControl
      label="History or quality"
      value={value}
      valueText={`${value}% high quality, about 4 days; low quality about 38 days`}
      firstLabel="High quality"
      secondLabel="Low quality"
      onChange={(next) => {
        setValue(next);
        onChange?.(next);
      }}
    />
  );
}

const handle = () => screen.getByRole('slider', { name: 'History or quality' });

test('the handle is a slider from 10 to 90 whose value text gives the days', () => {
  render(<Harness />);

  expect(handle()).toHaveAttribute('aria-valuemin', '10');
  expect(handle()).toHaveAttribute('aria-valuemax', '90');
  expect(handle()).toHaveAttribute('aria-valuenow', '30');
  expect(handle()).toHaveAttribute(
    'aria-valuetext',
    '30% high quality, about 4 days; low quality about 38 days',
  );
});

test('the blocks are labelled with their shares', () => {
  const { container } = render(<Harness />);

  expect(container).toHaveTextContent('High quality 30%');
  expect(container).toHaveTextContent('Low quality 70%');
});

test('a pointer position becomes a share in steps of five', () => {
  expect(shareAtPoint(100, 0, 200)).toBe(50);
  expect(shareAtPoint(62, 0, 200)).toBe(30);
  expect(shareAtPoint(64, 0, 200)).toBe(30);
  expect(shareAtPoint(66, 0, 200)).toBe(35);
  expect(shareAtPoint(150, 50, 200)).toBe(50);
});

test('a pointer beyond the bar stops at 10 and 90', () => {
  expect(shareAtPoint(-40, 0, 200)).toBe(10);
  expect(shareAtPoint(5, 0, 200)).toBe(10);
  expect(shareAtPoint(195, 0, 200)).toBe(90);
  expect(shareAtPoint(900, 0, 200)).toBe(90);
  expect(shareAtPoint(10, 0, 0)).toBe(10);
  expect(clampShare(47)).toBe(45);
});

test('the arrow keys move five, Home and End go to 10 and 90, and other keys do nothing', () => {
  expect(shareAfterKey(30, 'ArrowRight')).toBe(35);
  expect(shareAfterKey(30, 'ArrowUp')).toBe(35);
  expect(shareAfterKey(30, 'ArrowLeft')).toBe(25);
  expect(shareAfterKey(30, 'ArrowDown')).toBe(25);
  expect(shareAfterKey(30, 'Home')).toBe(10);
  expect(shareAfterKey(30, 'End')).toBe(90);
  expect(shareAfterKey(90, 'ArrowRight')).toBe(90);
  expect(shareAfterKey(10, 'ArrowLeft')).toBe(10);
  expect(shareAfterKey(30, 'a')).toBeNull();
});

test('the keys move the handle and the value text follows', () => {
  const onChange = vi.fn();
  render(<Harness onChange={onChange} />);

  fireEvent.keyDown(handle(), { key: 'ArrowRight' });
  fireEvent.keyDown(handle(), { key: 'ArrowRight' });
  expect(handle()).toHaveAttribute('aria-valuenow', '40');
  expect(handle().getAttribute('aria-valuetext')).toMatch(/^40% high quality/);

  fireEvent.keyDown(handle(), { key: 'Home' });
  expect(handle()).toHaveAttribute('aria-valuenow', '10');
  fireEvent.keyDown(handle(), { key: 'ArrowLeft' });
  expect(handle()).toHaveAttribute('aria-valuenow', '10');
  fireEvent.keyDown(handle(), { key: 'End' });
  expect(handle()).toHaveAttribute('aria-valuenow', '90');
  expect(onChange).toHaveBeenCalledTimes(4);
});

test('dragging the bar moves the share, measured along its width and not its height', () => {
  const onChange = vi.fn();
  const { container } = render(<Harness onChange={onChange} />);
  const bar = container.firstElementChild as HTMLElement;
  bar.getBoundingClientRect = () =>
    ({ left: 0, top: 100, width: 200, height: 40, right: 200, bottom: 140 }) as DOMRect;
  bar.setPointerCapture = vi.fn();
  bar.releasePointerCapture = vi.fn();
  bar.hasPointerCapture = () => true;

  // The bar is 200 px wide: x = 120 is 60 %. A far-off clientY changes nothing.
  fireEvent.pointerDown(bar, {
    clientX: 120,
    clientY: 900,
    pointerId: 1,
    button: 0,
    isPrimary: true,
  });
  expect(handle()).toHaveAttribute('aria-valuenow', '60');
  fireEvent.pointerMove(bar, { clientX: 190, clientY: 0, pointerId: 1, isPrimary: true });
  expect(handle()).toHaveAttribute('aria-valuenow', '90');
  fireEvent.pointerMove(bar, { clientX: 20, clientY: 120, pointerId: 1, isPrimary: true });
  expect(handle()).toHaveAttribute('aria-valuenow', '10');
  fireEvent.pointerUp(bar, { pointerId: 1 });
  fireEvent.pointerMove(bar, { clientX: 100, clientY: 120, pointerId: 1, isPrimary: true });
  expect(handle()).toHaveAttribute('aria-valuenow', '10');
});

test('the bar starts at its own left edge', () => {
  const { container } = render(<Harness />);
  const bar = container.firstElementChild as HTMLElement;
  bar.getBoundingClientRect = () =>
    ({ left: 20, top: 0, width: 300, height: 40, right: 320, bottom: 40 }) as DOMRect;
  bar.setPointerCapture = vi.fn();

  fireEvent.pointerDown(bar, {
    clientX: 20 + 150,
    pointerId: 1,
    button: 0,
    isPrimary: true,
  });

  expect(handle()).toHaveAttribute('aria-valuenow', '50');
});

test('the handle says it is horizontal', () => {
  render(<Harness />);

  expect(handle()).toHaveAttribute('aria-orientation', 'horizontal');
});

function dragBar() {
  const { container } = render(<Harness />);
  const bar = container.firstElementChild as HTMLElement;
  bar.getBoundingClientRect = () =>
    ({ left: 0, top: 100, width: 200, height: 40, right: 200, bottom: 140 }) as DOMRect;
  bar.setPointerCapture = vi.fn();
  bar.releasePointerCapture = vi.fn();
  bar.hasPointerCapture = () => true;
  return bar;
}

test('another pointer, and a pointer that is not primary, does not move a drag or start one', () => {
  const bar = dragBar();

  fireEvent.pointerDown(bar, { clientX: 120, pointerId: 2, button: 0, isPrimary: false });
  expect(handle()).toHaveAttribute('aria-valuenow', '30');

  fireEvent.pointerDown(bar, { clientX: 120, pointerId: 1, button: 0, isPrimary: true });
  expect(handle()).toHaveAttribute('aria-valuenow', '60');
  fireEvent.pointerMove(bar, { clientX: 190, pointerId: 2, isPrimary: false });
  expect(handle()).toHaveAttribute('aria-valuenow', '60');
  fireEvent.pointerUp(bar, { pointerId: 2, isPrimary: false });
  fireEvent.pointerMove(bar, { clientX: 190, pointerId: 1, isPrimary: true });
  expect(handle()).toHaveAttribute('aria-valuenow', '90');
});

test('losing the pointer capture ends the drag', () => {
  const bar = dragBar();

  fireEvent.pointerDown(bar, { clientX: 120, pointerId: 1, button: 0, isPrimary: true });
  fireEvent.lostPointerCapture(bar, { pointerId: 1 });
  fireEvent.pointerMove(bar, { clientX: 190, pointerId: 1, isPrimary: true });

  expect(handle()).toHaveAttribute('aria-valuenow', '60');
});
