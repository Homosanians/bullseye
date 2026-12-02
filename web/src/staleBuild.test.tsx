import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Suspense, lazy } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { ErrorBoundary } from './components/ErrorBoundary';
import { page } from './staleBuild';

/*
 * A tab left open across an update still runs the old build: the screens it has not opened yet are
 * files the server no longer has, so their import fails. The page reloads once, for the new build;
 * if that does not help, the screen says so and offers Reload, and nothing loops.
 */

/** A screen whose code is gone, as the browser says it (Chrome's words). */
function goneScreen() {
  return lazy(() =>
    Promise.reject(
      new TypeError(
        'Failed to fetch dynamically imported module: https://bullseye.local/assets/Settings-old.js',
      ),
    ),
  );
}

function renderScreen(Screen: ReturnType<typeof lazy>) {
  return render(
    <ErrorBoundary>
      <Suspense fallback={null}>
        <Screen />
      </Suspense>
    </ErrorBoundary>,
  );
}

let reload: ReturnType<typeof vi.fn<() => void>>;

beforeEach(() => {
  window.sessionStorage.clear();
  reload = vi.fn<() => void>();
  vi.spyOn(page, 'reload').mockImplementation(reload);
  vi.spyOn(console, 'error').mockImplementation(() => undefined);
});

afterEach(() => {
  vi.restoreAllMocks();
});

test('a screen whose code is gone after an update reloads the page, once, and says nothing', async () => {
  renderScreen(goneScreen());

  await waitFor(() => {
    expect(reload).toHaveBeenCalledTimes(1);
  });
  expect(screen.queryByRole('alert')).not.toBeInTheDocument();
});

test('when the reloaded page fails the same way, the screen offers Reload and does not reload by itself', async () => {
  // The first page: it reloads.
  const first = renderScreen(goneScreen());
  await waitFor(() => {
    expect(reload).toHaveBeenCalledTimes(1);
  });
  first.unmount();

  // The page after the reload, the same build (the server still has no such file): no second reload.
  renderScreen(goneScreen());
  const alert = await screen.findByRole('alert');
  expect(alert).toHaveTextContent('This screen could not be loaded.');
  expect(reload).toHaveBeenCalledTimes(1);

  // Reload is the person's own choice.
  await userEvent.click(screen.getByRole('button', { name: 'Reload' }));
  expect(reload).toHaveBeenCalledTimes(2);
});

test('a screen that throws for another reason does not reload: it says so and can be tried again', async () => {
  function Broken(): never {
    throw new Error('the screen broke');
  }
  render(
    <ErrorBoundary>
      <Broken />
    </ErrorBoundary>,
  );

  expect(await screen.findByRole('alert')).toHaveTextContent('This screen stopped working');
  expect(screen.getByRole('button', { name: 'Try again' })).toBeInTheDocument();
  expect(reload).not.toHaveBeenCalled();
});

test('without session storage to remember the try, the page does not reload: the screen offers Reload', async () => {
  vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
    throw new Error('storage is off');
  });
  vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
    throw new Error('storage is off');
  });

  renderScreen(goneScreen());

  expect(await screen.findByRole('alert')).toHaveTextContent('This screen could not be loaded.');
  expect(reload).not.toHaveBeenCalled();
});
