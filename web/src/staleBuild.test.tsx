import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Suspense, lazy } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { ErrorBoundary } from './components/ErrorBoundary';
import { RELOAD_GRACE_MS, loadSheetsAgain, page } from './staleBuild';

/*
 * A screen's code that cannot be fetched is either a tab left open across an update (the server
 * has a new build and no longer the old files) or a server out of reach (a restart during a deploy,
 * a phone off its Wi-Fi). Only the first is mended by a reload, and only once: the page asks the
 * server for its index.html and reloads when it names another entry script than the one running.
 * Otherwise the shell stays and the screen offers Reload, so an installed app never lands on the
 * browser's offline page.
 */

const RUNNING = './assets/index-old.js';
const NEWER = './assets/index-new.js';

/** A screen whose code could not be fetched, as the browser says it (Chrome's words). */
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
let entryScript: HTMLScriptElement;

beforeEach(() => {
  window.sessionStorage.clear();
  entryScript = document.createElement('script');
  entryScript.type = 'module';
  entryScript.setAttribute('src', RUNNING);
  document.head.append(entryScript);
  reload = vi.fn<() => void>();
  vi.spyOn(page, 'reload').mockImplementation(reload);
  vi.spyOn(console, 'error').mockImplementation(() => undefined);
});

afterEach(() => {
  entryScript.remove();
  vi.restoreAllMocks();
});

test('Bullseye out of reach (offline, restarting): no reload, the shell stays and the screen offers Reload', async () => {
  vi.spyOn(page, 'readEntry').mockRejectedValue(new TypeError('Failed to fetch'));

  renderScreen(goneScreen());

  const alert = await screen.findByRole('alert');
  expect(alert).toHaveTextContent('This screen could not be loaded.');
  expect(reload).not.toHaveBeenCalled();
  await userEvent.click(screen.getByRole('button', { name: 'Reload' }));
  expect(reload).toHaveBeenCalledTimes(1);
});

test('a new build on the server (its index.html names another entry): the page reloads once and says nothing', async () => {
  vi.spyOn(page, 'readEntry').mockResolvedValue(NEWER);

  renderScreen(goneScreen());

  await waitFor(() => {
    expect(reload).toHaveBeenCalledTimes(1);
  });
  expect(screen.queryByRole('alert')).not.toBeInTheDocument();
});

test('the same build on the server: no reload, the screen offers Reload', async () => {
  vi.spyOn(page, 'readEntry').mockResolvedValue(RUNNING);

  renderScreen(goneScreen());

  expect(await screen.findByRole('alert')).toHaveTextContent('This screen could not be loaded.');
  expect(reload).not.toHaveBeenCalled();
});

test('a page that already reloaded for this build does not reload again: the screen offers Reload', async () => {
  vi.spyOn(page, 'readEntry').mockResolvedValue(NEWER);
  const first = renderScreen(goneScreen());
  await waitFor(() => {
    expect(reload).toHaveBeenCalledTimes(1);
  });
  first.unmount();

  // The page after the reload still runs the old entry (a cache kept it): no loop.
  renderScreen(goneScreen());
  expect(await screen.findByRole('alert')).toHaveTextContent('This screen could not be loaded.');
  expect(reload).toHaveBeenCalledTimes(1);
});

test('a reload that does not happen (the person stayed to keep their edits) leaves the screen offering Reload, never blank', async () => {
  vi.spyOn(page, 'readEntry').mockResolvedValue(NEWER);

  renderScreen(goneScreen());

  await waitFor(() => {
    expect(reload).toHaveBeenCalledTimes(1);
  });
  expect(
    await screen.findByRole('alert', {}, { timeout: RELOAD_GRACE_MS + 2_000 }),
  ).toHaveTextContent('This screen could not be loaded.');
});

test('a screen that throws for another reason does not ask the server: it says so and can be tried again', async () => {
  const readEntry = vi.spyOn(page, 'readEntry').mockResolvedValue(NEWER);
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
  expect(readEntry).not.toHaveBeenCalled();
  expect(reload).not.toHaveBeenCalled();
});

test('without session storage to remember the try, the page does not reload: the screen offers Reload', async () => {
  vi.spyOn(page, 'readEntry').mockResolvedValue(NEWER);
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

/** A style sheet's link, as the bundler puts one in for a part's code; this page fetches none. */
function sheet(href: string) {
  const link = document.createElement('link');
  link.rel = 'stylesheet';
  link.href = href;
  document.head.append(link);
  return link;
}
const linkTo = (href: string) => document.head.querySelector(`link[href="${href}"]`);

test('only a style sheet that failed is asked for again: one still on its way is left alone', async () => {
  const slow = sheet('/slow.css');
  const failed = sheet('/failed.css');
  failed.dispatchEvent(new Event('error'));

  const again = loadSheetsAgain();
  expect(linkTo('/slow.css')).toBe(slow);
  const asked = linkTo('/failed.css');
  expect(asked).not.toBe(failed);
  asked?.dispatchEvent(new Event('load'));
  await again;

  // It came now: nothing is left to ask for.
  await loadSheetsAgain();
  expect(linkTo('/failed.css')).toBe(asked);
  slow.remove();
  asked?.remove();
});

test('a style sheet that fails again says so, and is asked for again the next time', async () => {
  sheet('/failed.css').dispatchEvent(new Event('error'));
  const again = loadSheetsAgain();
  const second = linkTo('/failed.css');
  second?.dispatchEvent(new Event('error'));
  await expect(again).rejects.toThrow('Unable to preload CSS');

  const third = loadSheetsAgain();
  expect(linkTo('/failed.css')).not.toBe(second);
  linkTo('/failed.css')?.dispatchEvent(new Event('load'));
  await third;
  linkTo('/failed.css')?.remove();
});
