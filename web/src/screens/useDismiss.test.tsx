import { fireEvent, render } from '@testing-library/react';
import { useRef } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { useDismiss } from './useDismiss';

/** A focusable container (as the camera grid is) holding a popup with a label that takes no focus. */
function Harness({ close }: { close: (byKeyboard: boolean) => void }) {
  const root = useRef<HTMLDivElement>(null);
  useDismiss(true, root, close);
  return (
    <ul tabIndex={-1} data-testid="around">
      <li>
        <div ref={root}>
          <span data-testid="inside">LQ</span>
        </div>
      </li>
      <li>
        <button type="button">Outside</button>
      </li>
    </ul>
  );
}

describe('useDismiss', () => {
  it('keeps the popup open when a press inside moves the focus to a container around it', () => {
    const close = vi.fn();
    const view = render(<Harness close={close} />);
    const inside = view.getByTestId('inside');
    // A press on something that takes no focus: the browser focuses the nearest focusable
    // thing around it, outside the popup, before the press is let go.
    fireEvent.pointerDown(inside);
    view.getByTestId('around').focus();
    fireEvent.pointerUp(inside);
    expect(close).not.toHaveBeenCalled();
  });

  it('closes the popup when the focus moves outside with no press, as by Tab', () => {
    const close = vi.fn();
    const view = render(<Harness close={close} />);
    view.getByRole('button', { name: 'Outside' }).focus();
    expect(close).toHaveBeenCalledWith(false);
  });

  it('closes the popup on a press outside it', () => {
    const close = vi.fn();
    const view = render(<Harness close={close} />);
    fireEvent.pointerDown(view.getByRole('button', { name: 'Outside' }));
    expect(close).toHaveBeenCalledWith(false);
  });

  it('closes the popup when the focus leaves after a press inside has been let go', () => {
    const close = vi.fn();
    const view = render(<Harness close={close} />);
    const inside = view.getByTestId('inside');
    fireEvent.pointerDown(inside);
    fireEvent.pointerUp(inside);
    view.getByRole('button', { name: 'Outside' }).focus();
    expect(close).toHaveBeenCalledWith(false);
  });
});
