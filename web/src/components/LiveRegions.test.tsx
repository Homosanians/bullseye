import { act, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { File } from 'lucide-react';
import { renderToStaticMarkup } from 'react-dom/server';
import { afterEach, expect, test, vi } from 'vitest';
import { ErrorBoundary } from './ErrorBoundary';
import { Status } from './Status';
import { Toast, ToastCorner, ToastRegion, ToastRow } from './Toast';

afterEach(() => {
  vi.useRealTimers();
});

/*
 * A screen reader announces a live region when its text changes, and often not when
 * the region appears already filled. So the regions are mounted empty and filled after.
 */
test('status: mounts as an empty live region and is filled afterwards', () => {
  expect(renderToStaticMarkup(<Status>3 cameras found</Status>)).toBe('<p role="status"></p>');

  render(<Status>3 cameras found</Status>);
  expect(screen.getByRole('status')).toHaveTextContent('3 cameras found');
});

test('status: follows its text and stays mounted when there is none', () => {
  const { rerender } = render(<Status>3 cameras found</Status>);
  const region = screen.getByRole('status');

  rerender(<Status>{null}</Status>);
  expect(screen.getByRole('status')).toBe(region);
  expect(region).toBeEmptyDOMElement();

  rerender(<Status>2 cameras found</Status>);
  expect(region).toHaveTextContent('2 cameras found');
});

test('toast region: is there before any toast, and the toast appears inside it', () => {
  const { rerender } = render(<ToastRegion>{null}</ToastRegion>);
  const region = screen.getByRole('status');
  expect(region).toBeEmptyDOMElement();

  rerender(
    <ToastRegion>
      <Toast title="Camera added" onDismiss={vi.fn()}>
        <ToastRow icon={File} done>
          Barn
        </ToastRow>
      </Toast>
    </ToastRegion>,
  );

  expect(screen.getByRole('status')).toBe(region);
  expect(region).toHaveTextContent('Camera added');
  expect(within(region).getByText('Done')).toHaveClass('sr-only');
});

test('toast: is not a live region of its own', () => {
  render(<Toast title="1 clip exported" />);

  expect(screen.queryByRole('status')).not.toBeInTheDocument();
  expect(screen.getByText('1 clip exported')).toBeInTheDocument();
});

test('toast: has no dismiss button unless it can be dismissed', () => {
  render(
    <Toast title="Exporting">
      <ToastRow>Yard_May-14.zip</ToastRow>
    </Toast>,
  );

  expect(screen.queryByRole('button')).not.toBeInTheDocument();
  expect(screen.queryByText('Done')).not.toBeInTheDocument();
});

test('toast: the close button dismisses it, by click and by keyboard', async () => {
  const user = userEvent.setup();
  const onDismiss = vi.fn();
  render(<Toast title="Camera added" onDismiss={onDismiss} />);

  await user.click(screen.getByRole('button', { name: 'Dismiss' }));
  await user.keyboard('{Enter}');

  expect(onDismiss).toHaveBeenCalledTimes(2);
});

test('toast: dismisses itself after its time, and not before', () => {
  vi.useFakeTimers();
  const onDismiss = vi.fn();
  render(<Toast title="Camera added" onDismiss={onDismiss} dismissAfterMs={8000} />);

  act(() => {
    vi.advanceTimersByTime(7999);
  });
  expect(onDismiss).not.toHaveBeenCalled();

  act(() => {
    vi.advanceTimersByTime(1);
  });
  expect(onDismiss).toHaveBeenCalledOnce();
});

test('toast: waits while the pointer or the keyboard focus is on it', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
  const onDismiss = vi.fn();
  render(<Toast title="Camera added" onDismiss={onDismiss} dismissAfterMs={8000} />);

  await user.tab();
  expect(screen.getByRole('button', { name: 'Dismiss' })).toHaveFocus();
  act(() => {
    vi.advanceTimersByTime(20_000);
  });
  expect(onDismiss).not.toHaveBeenCalled();

  await user.tab();
  act(() => {
    vi.advanceTimersByTime(8000);
  });
  expect(onDismiss).toHaveBeenCalledOnce();
});

function Broken(): never {
  throw new Error('the screen broke');
}

test('error boundary: shows a message instead of a broken screen, and can try again', async () => {
  const user = userEvent.setup();
  const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
  let broken = true;
  function Screen() {
    if (broken) return <Broken />;
    return <p>Devices</p>;
  }
  render(
    <>
      <nav>Rail</nav>
      <ErrorBoundary>
        <Screen />
      </ErrorBoundary>
    </>,
  );

  const alert = screen.getByRole('alert');
  expect(alert).toHaveTextContent('This screen stopped working');
  // What is outside the boundary keeps working.
  expect(screen.getByText('Rail')).toBeInTheDocument();
  expect(log).toHaveBeenCalled();

  broken = false;
  await user.click(within(alert).getByRole('button', { name: 'Try again' }));

  expect(screen.getByText('Devices')).toBeInTheDocument();
  expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  log.mockRestore();
});

test('error boundary: renders its children when nothing is wrong', () => {
  render(
    <ErrorBoundary>
      <p>Devices</p>
    </ErrorBoundary>,
  );

  expect(screen.getByText('Devices')).toBeInTheDocument();
});

test('two toasts at once stand in one corner, one above the other', () => {
  render(
    <>
      <ToastCorner>
        <Toast title="One" />
      </ToastCorner>
      <ToastRegion>
        <Toast title="Two" />
      </ToastRegion>
    </>,
  );
  const corner = (words: string) =>
    screen.getByText(words).closest('[aria-live], [role]')?.parentElement;
  expect(corner('One')).not.toBe(document.body);
  expect(corner('One')).toBe(corner('Two'));
});
