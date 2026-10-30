import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { WithTopBar } from '../../test/withTopBar';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets, fakeSourceClass } from '../../video/fakes';
import { Live } from '../Live';

/*
 * The Live header in the app's top bar (Task 5a): View options and Full screen are in the top
 * bar's end slot on a wide screen, in the "⋯" menu on a phone, and there is no toolbar row.
 */

let fullscreenElement: Element | null = null;

function mockFullscreen() {
  Object.defineProperty(document, 'fullscreenEnabled', { configurable: true, value: true });
  Object.defineProperty(document, 'fullscreenElement', {
    configurable: true,
    get: () => fullscreenElement,
  });
  const change = (element: Element | null) => {
    act(() => {
      fullscreenElement = element;
      document.dispatchEvent(new Event('fullscreenchange'));
    });
    return Promise.resolve();
  };
  HTMLElement.prototype.requestFullscreen = function (this: Element) {
    return change(this);
  };
  document.exitFullscreen = () => change(null);
}

function phone(on: boolean) {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: on && query.includes('max-width: 599px'),
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
}

beforeEach(() => {
  window.location.hash = '#/live';
  fullscreenElement = null;
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  Reflect.deleteProperty(document, 'fullscreenEnabled');
  Reflect.deleteProperty(document, 'fullscreenElement');
  Reflect.deleteProperty(HTMLElement.prototype, 'requestFullscreen');
  Reflect.deleteProperty(document, 'exitFullscreen');
  window.location.hash = '';
});

/** Live with the shell's top bar; `leave()` takes Live away, as another screen would. */
async function renderLive() {
  let leave: () => void = () => undefined;
  function Screen() {
    const [shown, setShown] = useState(true);
    leave = () => {
      setShown(false);
    };
    return shown ? <Live /> : <p>Elsewhere</p>;
  }
  const view = render(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane().fetch })}>
      <LiveSocketContext value={fakeSockets().create}>
        <WithTopBar>
          <Screen />
        </WithTopBar>
      </LiveSocketContext>
    </ApiContext>,
  );
  await screen.findByRole('list', { name: 'Cameras' });
  const page = view.container.firstElementChild as HTMLElement;
  return {
    page,
    bar: screen.getByRole('banner'),
    leave: () => {
      act(() => {
        leave();
      });
    },
  };
}

test('on a desktop view options and full screen are in the top bar and there is no toolbar row', async () => {
  phone(false);
  mockFullscreen();
  const { page, bar } = await renderLive();

  const options = await within(bar).findByRole('button', { name: 'View options' });
  const full = within(bar).getByRole('button', { name: 'Full screen' });
  // View options, then Full screen.
  expect(options.compareDocumentPosition(full) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  // Nothing of them is left in the page: no row above the tiles.
  expect(within(page).queryByRole('button', { name: 'View options' })).toBeNull();
  expect(within(page).queryByRole('button', { name: 'Full screen' })).toBeNull();
  expect(page.querySelector('[class*="liveToolbar"]')).toBeNull();
  expect(within(bar).queryByRole('button', { name: 'More Live options' })).toBeNull();
});

test('below 600 pixels system status, view options and full screen are in the overflow menu', async () => {
  phone(true);
  mockFullscreen();
  const user = userEvent.setup();
  const { bar } = await renderLive();

  const more = await within(bar).findByRole('button', { name: 'More Live options' });
  expect(within(bar).queryByRole('button', { name: 'View options' })).toBeNull();
  expect(within(bar).queryByRole('button', { name: 'Full screen' })).toBeNull();

  await user.click(more);
  const menu = screen.getByRole('dialog', { name: 'More Live options' });
  expect(
    within(menu)
      .getAllByRole('listitem')
      .map((row) => row.textContent),
  ).toEqual(['System status', 'View options', 'Full screen']);
  await user.click(within(menu).getByRole('button', { name: 'View options' }));
  const sheet = await screen.findByRole('dialog', { name: 'View options' });
  expect(screen.getByTestId('sheet-scrim')).toContainElement(sheet);
  expect(screen.queryByRole('dialog', { name: 'More Live options' })).toBeNull();

  // Closing it puts the focus back on the "⋯".
  await user.click(within(sheet).getByRole('button', { name: 'Close' }));
  await waitFor(() => {
    expect(more).toHaveFocus();
  });

  // Full screen from the menu enters it.
  await user.click(more);
  await user.click(
    within(screen.getByRole('dialog', { name: 'More Live options' })).getByRole('button', {
      name: 'Full screen',
    }),
  );
  await waitFor(() => {
    expect(fullscreenElement).not.toBeNull();
  });
});

test('leaving full screen puts the focus back on the full screen button', async () => {
  phone(false);
  mockFullscreen();
  const user = userEvent.setup();
  const { page, bar } = await renderLive();

  await user.click(await within(bar).findByRole('button', { name: 'Full screen' }));
  await waitFor(() => {
    expect(page).toHaveAttribute('data-fullscreen');
  });
  // Full screen has no top bar: the header is not drawn in it.
  expect(within(bar).queryByRole('button', { name: 'Full screen' })).toBeNull();
  expect(within(bar).queryByRole('button', { name: 'View options' })).toBeNull();

  await user.click(screen.getByRole('button', { name: 'Exit full screen' }));
  await waitFor(() => {
    expect(page).not.toHaveAttribute('data-fullscreen');
  });
  expect(within(bar).getByRole('button', { name: 'Full screen' })).toHaveFocus();
});

test('the top bar slots empty when live is left', async () => {
  phone(false);
  mockFullscreen();
  const { bar, leave } = await renderLive();
  await within(bar).findByRole('button', { name: 'View options' });

  leave();

  expect(screen.getByText('Elsewhere')).toBeInTheDocument();
  expect(within(bar).queryAllByRole('button')).toEqual([]);
});
