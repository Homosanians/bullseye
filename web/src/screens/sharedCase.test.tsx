import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { App } from '../App';
import { createApiClient, createShareClient, type Fetch } from '../api/client';
import { ApiContext, ShareClientContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { SHARE_HEADER } from '../api/types';
import { Root } from '../Root';
import { FetchBytesContext } from '../video/context';
import { fakeSourceClass, recordedFile } from '../video/fakes';
import type { FetchBytes } from '../video/recordedPlayer';
import { SessionGate } from './SessionGate';
import { SharedCase } from './SharedCase';

/*
 * The public page behind a share link, `#/share/<token>`: no sign-in, no frame. The token is read
 * from the address once and goes to the box in the `X-Bullseye-Share` header only.
 */

beforeEach(() => {
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.location.hash = '';
});

/** One request the page made: what, where, and with which share header. */
interface Sent {
  method: string;
  url: string;
  share: string | null;
}

function renderShared(
  token: string,
  options: {
    box?: ReturnType<typeof createMockControlPlane>;
    hold?: Promise<void>;
    bytes?: FetchBytes;
  } = {},
) {
  const box = options.box ?? createMockControlPlane(Date.now(), {});
  const sent: Sent[] = [];
  const fetch: Fetch = async (input, init) => {
    const method = init?.method ?? 'GET';
    sent.push({ method, url: input, share: new Headers(init?.headers).get(SHARE_HEADER) });
    if (options.hold && method === 'GET' && input.endsWith('/shared')) await options.hold;
    return box.fetch(input, init);
  };
  const fetchBytes: FetchBytes = (url, init) => {
    sent.push({ method: 'GET', url, share: init.headers?.[SHARE_HEADER] ?? null });
    return options.bytes ? options.bytes(url, init) : Promise.resolve(recordedFile([0, 2]));
  };
  const follow = vi.fn<(url: string) => void>();
  if (window.location.hash !== `#/share/${token}`) window.location.hash = `#/share/${token}`;
  render(
    <ShareClientContext value={(given) => createShareClient(given, { fetch })}>
      <FetchBytesContext value={fetchBytes}>
        <SharedCase follow={follow} />
      </FetchBytesContext>
    </ShareClientContext>,
  );
  return { sent, follow, box };
}

/** A share link of the demo box's case, made as its owner would; its token is unlike any path. */
async function newToken(box: ReturnType<typeof createMockControlPlane>): Promise<string> {
  const created = await createApiClient({ fetch: box.fetch }).createShare('shed-break-in', '1d', 3);
  return created.link.split('/#/share/')[1] ?? '';
}

test('the shared page shows the case and plays a clip with the share header on every request', async () => {
  const { sent } = renderShared('good');

  expect(await screen.findByRole('heading', { level: 1, name: 'Shed break-in' })).toBeVisible();
  expect(
    screen.getByText('The shed door was forced at night. Two cameras saw the person leave.'),
  ).toBeInTheDocument();
  expect(screen.getByText(/^This link works until .+\.$/)).toBeInTheDocument();
  expect(screen.getByRole('banner')).toHaveTextContent('Bullseye');
  expect(screen.getByRole('banner')).toHaveTextContent('Shared case');

  const clips = within(screen.getByRole('list', { name: 'Clips' })).getAllByRole('listitem');
  expect(clips).toHaveLength(3);
  expect(clips[0]).toHaveTextContent('Shed');
  expect(clips[0]).toHaveTextContent('3 min');
  expect(clips[0]).toHaveTextContent('The door opens.');
  expect(clips[2]).toHaveTextContent('Gate');

  // The first clip is in the player: its segments are listed, and its first file is fetched.
  await waitFor(() => {
    expect(sent.some((request) => request.url.includes('/recordings/'))).toBe(true);
  });
  expect(sent.some((request) => request.url === 'api/v1/shared/clips/clip-1/segments')).toBe(true);
  expect(sent.find((request) => request.url.includes('/recordings/'))?.url).toMatch(
    /^api\/v1\/shared\/clips\/clip-1\/recordings\/\d+\.mp4$/,
  );

  // Another clip plays from its own start.
  const user = userEvent.setup();
  await user.click(within(clips[2] as HTMLElement).getByRole('button', { name: /^Play / }));
  await waitFor(() => {
    expect(sent.some((request) => request.url.includes('/clips/clip-3/recordings/'))).toBe(true);
  });

  expect(sent.length).toBeGreaterThan(0);
  expect(sent.filter((request) => request.share !== 'good')).toEqual([]);
});

test('the play toggle always answers while the clip loads; the wait is the spinner over the picture', async () => {
  // The recording never comes: the player waits on the box for the whole test.
  renderShared('good', { bytes: () => new Promise(() => undefined) });
  await screen.findByRole('heading', { level: 1, name: 'Shed break-in' });
  const toggle = () => screen.getByRole('button', { name: /^(Play|Pause)$/ });
  const mark = await waitFor(() => {
    const found = document.querySelector<HTMLElement>('[data-picture-busy]');
    expect(found).not.toBeNull();
    return found as HTMLElement;
  });
  // --motion-busy-delay runs out (jsdom has no AnimationEvent; React hears the prefixed name).
  act(() => {
    fireEvent(mark, new Event('webkitAnimationEnd', { bubbles: true }));
  });
  expect(mark.parentElement).toHaveAttribute('aria-busy', 'true');
  expect(mark.querySelector('[data-spinner]')).not.toBeNull();
  // Never on the toggle: it is not busy, and a click goes through, both ways.
  expect(toggle()).not.toHaveAttribute('aria-busy');
  const before = toggle().getAttribute('aria-label');
  const user = userEvent.setup();
  await user.click(toggle());
  expect(toggle().getAttribute('aria-label')).not.toBe(before);
  await user.click(toggle());
  expect(toggle().getAttribute('aria-label')).toBe(before);
  expect(screen.queryByText(/Loading|Waiting for footage/)).toBeNull();
});

test('an expired link says so', async () => {
  renderShared('expired');

  expect(await screen.findByText('This link has expired or was withdrawn.')).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Download all' })).not.toBeInTheDocument();
});

test('a mangled link says it does not work, and nothing is asked', async () => {
  const { sent } = renderShared('%E0%A4%A');

  expect(await screen.findByText('This link has expired or was withdrawn.')).toBeInTheDocument();
  expect(window.location.hash).toBe('#/share');
  expect(sent).toEqual([]);
});

test('a clip is named by what it shows: its camera, length, time and note', async () => {
  renderShared('good');

  const clips = within(await screen.findByRole('list', { name: 'Clips' })).getAllByRole('button');
  expect(clips[0]).toHaveAccessibleName(/^Play Shed\s*3 min\s*.+The door opens\.$/);
});

test('a full link says so', async () => {
  renderShared('full');

  expect(
    await screen.findByText('This link has already been opened on as many devices as it allows.'),
  ).toBeInTheDocument();
});

test('any other failure says the case cannot be shown', async () => {
  const fetch: Fetch = () => Promise.reject(new TypeError('offline'));
  window.location.hash = '#/share/good';
  render(
    <ShareClientContext value={(given) => createShareClient(given, { fetch })}>
      <SharedCase />
    </ShareClientContext>,
  );

  expect(await screen.findByText('This case cannot be shown right now.')).toBeInTheDocument();
});

test('the token never appears in a request url', async () => {
  const box = createMockControlPlane(Date.now(), {});
  const token = await newToken(box);
  const { sent, follow } = renderShared(token, { box });
  const user = userEvent.setup();

  await screen.findByRole('heading', { level: 1, name: 'Shed break-in' });
  await waitFor(() => {
    expect(sent.some((request) => request.url.includes('/recordings/'))).toBe(true);
  });
  await user.click(screen.getByRole('button', { name: 'Download all' }));
  await waitFor(() => {
    expect(follow).toHaveBeenCalledTimes(1);
  });

  expect(sent.length).toBeGreaterThan(3);
  expect(sent.filter((request) => request.url.includes(token))).toEqual([]);
  expect(sent.filter((request) => request.share !== token)).toEqual([]);
  expect(follow.mock.calls[0]?.[0]).not.toContain(token);
});

test('the token leaves the address bar after it is read', async () => {
  const box = createMockControlPlane(Date.now(), {});
  const token = await newToken(box);
  window.location.hash = `#/share/${token}`;
  const length = window.history.length;
  renderShared(token, { box });

  await screen.findByRole('heading', { level: 1, name: 'Shed break-in' });
  expect(window.location.hash).toBe('#/share');
  expect(window.location.href).not.toContain(token);
  expect(JSON.stringify(window.history.state ?? null)).not.toContain(token);
  // Replaced, not pushed: no new history entry holds it.
  expect(window.history.length).toBe(length);
});

test('download asks for a ticket and follows it', async () => {
  const { sent, follow } = renderShared('good');
  const user = userEvent.setup();

  await user.click(await screen.findByRole('button', { name: 'Download all' }));

  await waitFor(() => {
    expect(follow).toHaveBeenCalledTimes(1);
  });
  expect(follow.mock.calls[0]?.[0]).toMatch(/^api\/v1\/shared\/download\?ticket=.+/);
  expect(
    sent.filter((request) => request.method === 'POST' && request.url.endsWith('/shared/download')),
  ).toEqual([{ method: 'POST', url: 'api/v1/shared/download', share: 'good' }]);
});

test('no other share request starts before the shared case has answered', async () => {
  let release: () => void = () => undefined;
  const hold = new Promise<void>((resolve) => {
    release = resolve;
  });
  const { sent } = renderShared('good', { hold });

  await waitFor(() => {
    expect(sent).toHaveLength(1);
  });
  // A moment for anything else to start: nothing does while the first answer is held.
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(sent).toEqual([{ method: 'GET', url: 'api/v1/shared', share: 'good' }]);

  release();
  await screen.findByRole('heading', { level: 1, name: 'Shed break-in' });
  await waitFor(() => {
    expect(sent.length).toBeGreaterThan(1);
  });
  expect(sent.filter((request) => request.url === 'api/v1/shared')).toHaveLength(1);
});

test('the shared page shows no rail and no user menu', async () => {
  const box = createMockControlPlane(Date.now(), {});
  const asked: string[] = [];
  const sessionFetch: Fetch = (input, init) => {
    asked.push(input);
    return box.fetch(input, init);
  };
  window.location.hash = '#/share/good';
  render(
    <ApiContext value={createApiClient({ fetch: sessionFetch })}>
      <ShareClientContext value={(given) => createShareClient(given, { fetch: box.fetch })}>
        <FetchBytesContext value={() => Promise.resolve(recordedFile([0, 2]))}>
          <Root>
            <SessionGate>
              {(session, signOut) => <App session={session} onSignOut={signOut} />}
            </SessionGate>
          </Root>
        </FetchBytesContext>
      </ShareClientContext>
    </ApiContext>,
  );

  expect(await screen.findByRole('heading', { level: 1, name: 'Shed break-in' })).toBeVisible();
  expect(screen.queryByRole('navigation')).not.toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /^Signed in as / })).not.toBeInTheDocument();
  expect(screen.queryByRole('heading', { name: 'Sign in' })).not.toBeInTheDocument();
  // Nothing of the signed-in app was mounted: the session's client was never asked anything.
  expect(asked).toEqual([]);
});
