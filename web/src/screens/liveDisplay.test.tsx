import { WithTopBar } from '../test/withTopBar';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { PROBLEM_FORBIDDEN } from '../api/types';
import { LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass, initSegment, keyframe } from '../video/fakes';
import { LivePlayer } from '../video/livePlayer';
import { Live } from './Live';
import { READ_ONLY_NOTE } from './ViewOptions';

/*
 * The live view's display settings (Task 63): when a tile shows its name and state, whether a
 * picture that is not live is dimmed, how the picture fills the tile, and the View options
 * popover that changes the global ones from the live page.
 */

const INIT = { type: 'init', codec: 'avc1.64001E', width: 640, height: 360 };

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function LiveRoute() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Live path={parseRoute(hash).path} />;
}

beforeEach(() => {
  // The clock stands still: a playing stream is stalled once Date.now() is STALL_MS (3 s) past
  // its last frame, and on a busy machine a test outlasts that. Timers still run.
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(Date.parse('2026-10-13T12:00:00Z'));
  window.location.hash = '#/live';
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.location.hash = '';
});

async function renderWith(
  settings: (client: ReturnType<typeof createApiClient>) => Promise<void> = () => Promise.resolve(),
  fetch?: (plane: Fetch) => Fetch,
) {
  const plane = createMockControlPlane().fetch;
  const client = createApiClient({ fetch: fetch ? fetch(plane) : plane });
  // The settings are set through a client of the plain box, so that a refusal does not stop them.
  await settings(createApiClient({ fetch: plane }));
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  render(
    <ApiContext value={client}>
      <LiveSocketContext value={sockets.create}>
        <WithTopBar>
          <LiveRoute />
        </WithTopBar>
      </LiveSocketContext>
    </ApiContext>,
  );
  const socketOf = async (device: string, stream = 'sub') => {
    const url = `ws://localhost:3000/api/v1/devices/${device}/live/${stream}`;
    return waitFor(() => {
      const socket = sockets.opened.findLast((candidate) => candidate.url === url);
      if (!socket) throw new Error(`no socket to ${url}`);
      return socket;
    });
  };
  const tile = async (name: string) => {
    const grid = await screen.findByRole('list', { name: 'Cameras' });
    return within(grid).getByRole('figure', { name });
  };
  /** Gate plays live; Yard waits for its camera. */
  const play = async () => {
    const gate = await socketOf('gate');
    act(() => {
      gate.open();
      gate.text(INIT);
      gate.binary(initSegment());
      gate.binary(keyframe());
    });
    const yard = await socketOf('yard');
    act(() => {
      yard.open();
      yard.serverCloses(4004);
    });
    await waitFor(async () => {
      expect(await tile('Yard')).toHaveAttribute('data-state', 'waiting');
    });
  };
  return { client, sockets, socketOf, tile, play };
}

const captionOf = (figure: HTMLElement) => {
  const caption = figure.querySelector('figcaption');
  if (!caption) throw new Error('no caption');
  return caption;
};

test('with labels always, every tile shows its name and state', async () => {
  const { play, tile } = await renderWith(async (client) => {
    await client.updateSettings({ values: { 'liveview.labels': 'always' } });
  });
  await play();

  for (const name of ['Gate', 'Yard']) {
    expect(captionOf(await tile(name))).toHaveAttribute('data-visible');
  }
});

test('on hover, a live tile hides its name until pointed at, but keeps it for a screen reader', async () => {
  const user = userEvent.setup();
  const { play, tile } = await renderWith(async (client) => {
    await client.updateSettings({ values: { 'liveview.labels': 'hover' } });
  });
  await play();

  const gate = await tile('Gate');
  await waitFor(() => {
    expect(captionOf(gate)).not.toHaveAttribute('data-visible');
  });
  // Faded, not removed: the name and the state are still in the page.
  expect(within(gate).getByText('Gate')).toBeInTheDocument();
  expect(within(gate).getByText('Live')).toBeInTheDocument();
  expect(screen.getByRole('figure', { name: 'Gate' })).toBe(gate);

  await user.hover(gate);
  expect(captionOf(gate)).toHaveAttribute('data-visible');
  await user.unhover(gate);
  expect(captionOf(gate)).not.toHaveAttribute('data-visible');
});

test('on hover, the keyboard focus on a tile shows its name too', async () => {
  const { play, tile } = await renderWith(async (client) => {
    await client.updateSettings({ values: { 'liveview.labels': 'hover' } });
  });
  await play();
  const gate = await tile('Gate');
  await waitFor(() => {
    expect(captionOf(gate)).not.toHaveAttribute('data-visible');
  });

  // jsdom does not know which focus came by keyboard: this one did.
  // eslint-disable-next-line @typescript-eslint/unbound-method
  const matches = Element.prototype.matches;
  vi.spyOn(Element.prototype, 'matches').mockImplementation(function (this: Element, selector) {
    return selector === ':focus-visible' || matches.call(this, selector);
  });
  act(() => {
    within(gate).getByRole('button', { name: 'Show Gate large' }).focus();
  });
  expect(gate.contains(document.activeElement)).toBe(true);
  expect(captionOf(gate)).toHaveAttribute('data-visible');
  act(() => {
    within(gate).getByRole('button', { name: 'Show Gate large' }).blur();
  });
  expect(captionOf(gate)).not.toHaveAttribute('data-visible');
});

test('on hover, a camera that is not live shows its state and its name without hover', async () => {
  const { play, tile } = await renderWith(async (client) => {
    await client.updateSettings({ values: { 'liveview.labels': 'hover' } });
  });
  await play();

  const yard = await tile('Yard');
  expect(captionOf(yard)).toHaveAttribute('data-visible');
  expect(within(yard).getByText('Waiting for camera')).toBeInTheDocument();
  expect(captionOf(yard).querySelector('[class*="tileName"]')).not.toBeNull();
});

test('off shows a state besides Live as a badge with no name, and nothing for a live tile', async () => {
  const user = userEvent.setup();
  const { play, tile } = await renderWith(async (client) => {
    await client.updateSettings({ values: { 'liveview.labels': 'off' } });
  });
  await play();

  const yard = await tile('Yard');
  expect(captionOf(yard)).toHaveAttribute('data-visible');
  expect(captionOf(yard)).toHaveAttribute('data-badge');
  // The name is for a screen reader only; the state word is seen.
  expect(within(yard).getByText('Yard').parentElement).toHaveClass('sr-only');
  expect(within(yard).getByText('Waiting for camera')).toBeVisible();

  const gate = await tile('Gate');
  await waitFor(() => {
    expect(captionOf(gate)).not.toHaveAttribute('data-visible');
  });
  await user.hover(gate);
  expect(captionOf(gate)).toHaveAttribute('data-visible');
  expect(within(gate).getByText('Gate').parentElement).not.toHaveClass('sr-only');
  // Live is not said, even pointed at.
  expect(within(gate).getByText('Live').parentElement).toHaveClass('sr-only');
});

test('the large view follows the labels setting too, and its heading stays a heading', async () => {
  const { play } = await renderWith(async (client) => {
    await client.updateSettings({ values: { 'liveview.labels': 'off' } });
  });
  await play();
  window.location.hash = '#/live/gate';

  const heading = await screen.findByRole('heading', { name: 'Gate' });
  const caption = heading.closest('figcaption');
  expect(caption).not.toBeNull();
  expect(caption).toHaveAttribute('data-labels', 'off');
});

test('with dimming on, a picture that is not live is dimmed, and off leaves it bright; the state shows either way', async () => {
  const on = await renderWith(async (client) => {
    await client.updateSettings({ values: { 'liveview.dim_when_catching_up': true } });
  });
  await on.play();
  await waitFor(async () => {
    expect(await on.tile('Yard')).not.toHaveAttribute('data-dim');
  });
  expect(within(await on.tile('Yard')).getByText('Waiting for camera')).toBeInTheDocument();
});

test('by default no tile carries the dim, and the state still shows', async () => {
  const off = await renderWith();
  await off.play();
  const yard = await off.tile('Yard');
  await waitFor(() => {
    expect(yard).toHaveAttribute('data-dim', 'off');
  });
  expect(yard).toHaveAttribute('data-state', 'waiting');
  expect(within(yard).getByText('Waiting for camera')).toBeVisible();
});

test('every layer of a tile takes the fit, and a camera’s own beats the global one', async () => {
  const { tile } = await renderWith(async (client) => {
    await client.updateSettings({ values: { 'liveview.fit': 'cover' } });
    await client.updateCameraSettings('yard', { values: { 'liveview.fit': 'stretch' } });
  });

  await waitFor(async () => {
    expect(await tile('Gate')).toHaveAttribute('data-fit', 'cover');
    expect(await tile('Yard')).toHaveAttribute('data-fit', 'stretch');
  });
});

test('the fit is Fit (contain) unless a setting says otherwise', async () => {
  const { tile } = await renderWith();
  expect(await tile('Gate')).toHaveAttribute('data-fit', 'contain');
});

// ---------- The View options popover ----------

async function openOptions(user: ReturnType<typeof userEvent.setup>) {
  const button = await screen.findByRole('button', { name: 'View options' });
  await user.click(button);
  return { button, dialog: await screen.findByRole('dialog', { name: 'View options' }) };
}

const globalValue = async (client: ReturnType<typeof createApiClient>, path: string) =>
  (await client.getSettings()).values.find((entry) => entry.path === path)?.value;

test('the View options button opens the popover and says so, and Escape closes it', async () => {
  const user = userEvent.setup();
  await renderWith();

  const button = await screen.findByRole('button', { name: 'View options' });
  expect(button).toHaveAttribute('aria-expanded', 'false');
  await user.click(button);
  const dialog = await screen.findByRole('dialog', { name: 'View options' });
  expect(button).toHaveAttribute('aria-expanded', 'true');
  expect(dialog).toContainElement(document.activeElement as HTMLElement);

  await user.keyboard('{Escape}');
  await waitFor(() => {
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
  expect(button).toHaveAttribute('aria-expanded', 'false');
  expect(button).toHaveFocus();
});

test('a fresh box shows the built-in defaults in the View options popover', async () => {
  const user = userEvent.setup();
  await renderWith();
  const { dialog } = await openOptions(user);

  expect(within(dialog).getByRole('radio', { name: 'On hover' })).toBeChecked();
  expect(
    within(dialog).getByRole('switch', { name: 'Dim the picture while catching up' }),
  ).not.toBeChecked();
  expect(within(dialog).getByRole('radio', { name: 'Fit (bars)' })).toBeChecked();
  expect(within(dialog).getByRole('switch', { name: 'Seamless tiles' })).toBeChecked();
  expect(within(dialog).getByRole('radio', { name: 'Auto' })).toBeChecked();
});

test('the popover holds the focus: Tab goes round inside it', async () => {
  const user = userEvent.setup();
  await renderWith();
  const { dialog } = await openOptions(user);

  for (let step = 0; step < 12; step += 1) {
    await user.tab();
    expect(dialog).toContainElement(document.activeElement as HTMLElement);
  }
});

test('Labels writes the setting and the grid follows at once', async () => {
  const user = userEvent.setup();
  const { client, play, tile } = await renderWith();
  await play();
  const { dialog } = await openOptions(user);

  await user.click(within(dialog).getByRole('radio', { name: 'On hover' }));

  expect(await globalValue(client, 'liveview.labels')).toBe('hover');
  await waitFor(async () => {
    expect(captionOf(await tile('Gate'))).toHaveAttribute('data-labels', 'hover');
  });
});

test('Dim the picture writes the setting and the grid follows', async () => {
  const user = userEvent.setup();
  const { client, play, tile } = await renderWith();
  await play();
  const { dialog } = await openOptions(user);

  const dim = within(dialog).getByRole('switch', { name: 'Dim the picture while catching up' });
  expect(dim).not.toBeChecked();
  expect(await tile('Yard')).toHaveAttribute('data-dim', 'off');
  await user.click(dim);

  expect(await globalValue(client, 'liveview.dim_when_catching_up')).toBe(true);
  await waitFor(async () => {
    expect(await tile('Yard')).not.toHaveAttribute('data-dim');
  });
});

test('Picture writes the fit, and a camera with its own keeps it, with a note saying so', async () => {
  const user = userEvent.setup();
  const { client, tile } = await renderWith(async (setup) => {
    await setup.updateCameraSettings('yard', { values: { 'liveview.fit': 'stretch' } });
  });
  await waitFor(async () => {
    expect(await tile('Yard')).toHaveAttribute('data-fit', 'stretch');
  });
  const { dialog } = await openOptions(user);

  await user.click(within(dialog).getByRole('radio', { name: 'Fill (crop)' }));

  expect(await globalValue(client, 'liveview.fit')).toBe('cover');
  await waitFor(async () => {
    expect(await tile('Gate')).toHaveAttribute('data-fit', 'cover');
  });
  expect(await tile('Yard')).toHaveAttribute('data-fit', 'stretch');
  expect(within(dialog).getByText(/1 camera has its own/)).toBeInTheDocument();
  expect(within(dialog).getByRole('link', { name: 'Settings' })).toHaveAttribute(
    'href',
    expect.stringContaining('#/settings'),
  );
});

test('Seamless tiles writes the setting and closes the grid up without a reload', async () => {
  const user = userEvent.setup();
  const { client } = await renderWith();
  const grid = await screen.findByRole('list', { name: 'Cameras' });
  const { dialog } = await openOptions(user);

  expect(grid).toHaveAttribute('data-seamless');
  await user.click(within(dialog).getByRole('switch', { name: 'Seamless tiles' }));

  expect(await globalValue(client, 'liveview.seamless_tiles')).toBe(false);
  await waitFor(() => {
    expect(grid).not.toHaveAttribute('data-seamless');
  });
});

test('Live quality writes the global value and counts the cameras with their own', async () => {
  const user = userEvent.setup();
  const { client, streamsOf } = await (async () => {
    const view = await renderWith(async (setup) => {
      await setup.updateCameraSettings('yard', { values: { 'liveview.quality': 'low' } });
      await setup.updateCameraSettings('hall', { values: { 'liveview.quality': 'high' } });
    });
    const streamsOf = (device: string) =>
      new Set(
        view.sockets.opened
          .filter((socket) => socket.url.includes(`/devices/${device}/live/`))
          .map((socket) => socket.url.split('/').at(-1)?.split('?')[0]),
      );
    return { ...view, streamsOf };
  })();
  await waitFor(() => {
    expect(streamsOf('gate').has('sub')).toBe(true);
  });
  const { dialog } = await openOptions(user);
  await waitFor(() => {
    expect(within(dialog).getByText(/2 cameras have their own/)).toBeInTheDocument();
  });

  await user.click(within(dialog).getByRole('radio', { name: 'High' }));

  expect(await globalValue(client, 'liveview.quality')).toBe('high');
  // Gate has none of its own: it switches to main through the live path, without a reload.
  await waitFor(() => {
    expect(streamsOf('gate').has('main')).toBe(true);
  });
  expect(streamsOf('yard').has('main')).toBe(false);
});

test('a change made in Settings is what the popover shows', async () => {
  const user = userEvent.setup();
  const { client } = await renderWith(async (setup) => {
    await setup.updateSettings({
      values: { 'liveview.labels': 'off', 'liveview.fit': 'stretch', 'liveview.quality': 'low' },
    });
  });
  const { dialog } = await openOptions(user);

  expect(
    within(within(dialog).getByRole('group', { name: 'For everyone' })).getByRole('radio', {
      name: 'Off',
    }),
  ).toBeChecked();
  expect(within(dialog).getByRole('radio', { name: 'Stretch' })).toBeChecked();
  expect(within(dialog).getByRole('radio', { name: 'Low' })).toBeChecked();
  expect(await globalValue(client, 'liveview.labels')).toBe('off');
});

test('a viewer who may not change global settings sees them read-only, and nothing changes', async () => {
  const user = userEvent.setup();
  const forbid = (plane: Fetch): Fetch => {
    return (input, init) => {
      if (init?.method === 'PATCH' && /\/settings$/.test(input)) {
        return Promise.resolve(
          new Response(
            JSON.stringify({ type: PROBLEM_FORBIDDEN, title: 'Forbidden', status: 403 }),
            { status: 403, headers: { 'Content-Type': 'application/problem+json' } },
          ),
        );
      }
      return plane(input, init);
    };
  };
  const { tile } = await renderWith(undefined, forbid);
  const { dialog } = await openOptions(user);
  expect(within(dialog).queryByText(READ_ONLY_NOTE)).not.toBeInTheDocument();

  await user.click(
    within(within(dialog).getByRole('group', { name: 'For everyone' })).getByRole('radio', {
      name: 'Off',
    }),
  );

  // The refusal puts the old value back and turns the controls read-only, with the note.
  expect(await within(dialog).findByText(READ_ONLY_NOTE)).toBeInTheDocument();
  // The pressed control is disabled now; the focus is on the panel, not dropped to the page.
  await waitFor(() => {
    expect(dialog).toHaveFocus();
  });
  expect(within(dialog).getByRole('radio', { name: 'On hover' })).toBeChecked();
  expect(
    within(within(dialog).getByRole('group', { name: 'For everyone' })).getByRole('radio', {
      name: 'Off',
    }),
  ).toBeDisabled();
  expect(within(dialog).getByRole('switch', { name: 'Seamless tiles' })).toBeDisabled();
  expect(captionOf(await tile('Gate'))).toHaveAttribute('data-labels', 'hover');
});

test('a change the box could not save goes back, marks its control with why, says it once, and shows no line', async () => {
  const user = userEvent.setup();
  const fail = (plane: Fetch): Fetch => {
    return (input, init) => {
      if (init?.method === 'PATCH' && /\/settings$/.test(input)) {
        return Promise.resolve(
          new Response(
            JSON.stringify({ type: 'about:blank', title: 'Bullseye is busy', status: 503 }),
            { status: 503, headers: { 'Content-Type': 'application/problem+json' } },
          ),
        );
      }
      return plane(input, init);
    };
  };
  await renderWith(undefined, fail);
  const { dialog } = await openOptions(user);
  const tiles = within(dialog).getByRole('switch', { name: 'Seamless tiles' });
  const was = tiles.getAttribute('aria-checked');
  const textBefore = dialog.textContent;

  await user.click(tiles);

  // Back to its old value, with the error ring and why on its tooltip and in its description.
  await waitFor(() => {
    expect(tiles).toHaveAttribute('aria-invalid', 'true');
  });
  expect(tiles).toHaveAttribute('aria-checked', was);
  expect(tiles).toHaveAttribute('title', expect.stringContaining('Bullseye is busy'));
  expect(tiles).toHaveAccessibleDescription(expect.stringContaining('Bullseye is busy'));
  // Said once, out of sight; no line in the popover.
  const said = screen
    .getAllByRole('status')
    .filter((region) => region.textContent.includes('Seamless tiles was not changed'));
  expect(said).toHaveLength(1);
  expect(said[0]).toHaveClass('sr-only');
  expect(dialog.textContent).toBe(textBefore);

  // The mark's time (--motion-save-failed) runs out: it goes.
  // jsdom has no AnimationEvent, so React listens for the prefixed name there.
  fireEvent(tiles, new Event('webkitAnimationEnd', { bubbles: true }));
  await waitFor(() => {
    expect(tiles).not.toHaveAttribute('aria-invalid');
  });
  expect(tiles).not.toHaveAttribute('title');
});

test('on a phone the options open as a sheet', async () => {
  const user = userEvent.setup();
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query.includes('max-width: 599px'),
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
  await renderWith();

  // On a phone View options are in the Live header's "⋯" menu (Task 5a).
  await user.click(await screen.findByRole('button', { name: 'More Live options' }));
  await user.click(screen.getByRole('button', { name: 'View options' }));
  const dialog = await screen.findByRole('dialog', { name: 'View options' });

  expect(screen.getByTestId('sheet-scrim')).toContainElement(dialog);
});

test('a large live picture that is catching up says so in words for the name row, and plain live does not', async () => {
  // The player says "catching up" as soon as it starts: the picture is coming, not live yet.
  vi.spyOn(LivePlayer.prototype, 'start').mockImplementation(function (this: LivePlayer) {
    (this as unknown as { options: { onState: (state: string) => void } }).options.onState(
      'catchingUp',
    );
  });
  window.location.hash = '#/live/gate';
  await renderWith();

  const heading = await screen.findByRole('heading', { name: 'Gate' });
  const caption = heading.closest('figcaption');
  if (!caption) throw new Error('no caption');
  // The tile's own words, the same as everywhere else, once its player has started.
  expect(await within(caption).findByText('Catching up…')).toBeInTheDocument();
  expect(caption).toHaveAttribute('data-words');
});

test('a large picture plainly live, or in Playback, says no state in words', async () => {
  const { play } = await renderWith();
  await play();
  window.location.hash = '#/live/gate';
  const heading = await screen.findByRole('heading', { name: 'Gate' });
  const caption = heading.closest('figcaption');
  if (!caption) throw new Error('no caption');
  await waitFor(() => {
    expect(within(caption).getByText('Live')).toBeInTheDocument();
  });
  expect(caption).not.toHaveAttribute('data-words');

  window.location.hash = `#/live/gate?at=${String(Date.now() - 3_600_000)}`;
  const recorded = () => {
    const now = screen.getByRole('heading', { name: 'Gate' }).closest('figcaption');
    if (!now) throw new Error('no caption');
    return now;
  };
  await waitFor(() => {
    expect(within(recorded()).queryByText('Live')).toBeNull();
  });
  expect(recorded()).not.toHaveAttribute('data-words');
});

function widthAtMost(px: number | null) {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: px !== null && query === `(max-width: ${String(px)}px)`,
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
}

test('at 1300 px or less one camera has the other cameras on the bottom, whatever the option says', async () => {
  widthAtMost(1300);
  const { play } = await renderWith();
  await play();
  window.location.hash = '#/live/gate';
  await screen.findByRole('heading', { name: 'Gate' });
  await waitFor(() => {
    expect(document.querySelector('[data-mode]')).toHaveAttribute('data-thumbs', 'bottom');
  });
});

test('wider than 1300 px the other cameras stay on the left by default', async () => {
  widthAtMost(null);
  const { play } = await renderWith();
  await play();
  window.location.hash = '#/live/gate';
  await screen.findByRole('heading', { name: 'Gate' });
  await waitFor(() => {
    expect(document.querySelector('[data-mode]')).not.toBeNull();
  });
  expect(document.querySelector('[data-mode]')).not.toHaveAttribute('data-thumbs');
});
