import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import type { Fetch } from '../../api/client';
import type { AccessTokenCreated } from '../../api/types';
import { listingOne, openTokenPanel, renderApi, tokenRow } from '../../test/apiSettings';
import { setBoxFormat } from '../../time/boxTime';

/*
 * Making an access token on Settings › API: the form, the key that is shown once, the wait for its first use, a token in the
 * place of another, and a link that fills the form in. A key is compared here and never printed, not by a failing test either.
 */

/** Keeps the key the server answered, as the program that is given it would. */
function keeping() {
  const kept: { created: AccessTokenCreated | null } = { created: null };
  const over =
    (fetch: Fetch): Fetch =>
    async (input, init) => {
      const answer = await fetch(input, init);
      if (init?.method === 'POST' && input.includes('/access-tokens') && answer.ok) {
        kept.created = (await answer.clone().json()) as AccessTokenCreated;
      }
      return answer;
    };
  return { kept, over };
}

const box = (dialog: HTMLElement, name: string) => within(dialog).getByRole('checkbox', { name });
const newToken = async (user = userEvent.setup()) => {
  await user.click(await screen.findByRole('button', { name: 'New token' }));
  return screen.findByRole('dialog', { name: 'New token' });
};
const nameField = (dialog: HTMLElement) => within(dialog).getByRole('textbox', { name: 'Name' });
const create = (dialog: HTMLElement) => within(dialog).getByRole('button', { name: 'Create' });
const choice = (dialog: HTMLElement, group: string, name: string) =>
  within(within(dialog).getByRole('radiogroup', { name: group })).getByRole('radio', { name });
const posted = (sent: { method: string; body: string }[]) =>
  sent.filter((one) => one.method === 'POST').map((one) => JSON.parse(one.body) as unknown);

/** What only the plain address says: the page's own words, wherever they could have been left. */
const everywhere = () =>
  [
    window.location.href,
    ...[window.localStorage, window.sessionStorage].flatMap((storage) =>
      Object.keys(storage).map((key) => `${key}=${storage.getItem(key) ?? ''}`),
    ),
    JSON.stringify(window.history.state),
  ].join(' ');

beforeEach(() => {
  window.location.hash = '#/settings/api';
  setBoxFormat({ zone: 'UTC', clockFormat: '24h', dateFormat: 'dmy' });
});

afterEach(() => {
  setBoxFormat(null);
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

test('a new token may only read at first, on every camera, for a year, and needs a name', async () => {
  const user = userEvent.setup();
  const { sent } = renderApi({});
  const dialog = await newToken(user);

  expect(box(dialog, 'Read cameras and events')).toBeChecked();
  for (const name of ['Images', 'Names', 'See the mode', 'Switch the mode']) {
    expect(box(dialog, name)).not.toBeChecked();
  }
  expect(choice(dialog, 'Cameras', 'All')).toBeChecked();
  expect(choice(dialog, 'Expires', '1 year')).toBeChecked();
  expect(create(dialog)).toBeDisabled();

  await user.type(nameField(dialog), '  Porch light ');
  await user.click(create(dialog));
  await screen.findByRole('dialog', { name: 'Token for Porch light' });
  expect(posted(sent)).toEqual([
    { name: 'Porch light', rights: ['read'], cameras: null, expiresInDays: 365 },
  ]);
});

test('ticking a right ticks what it needs, and Read taken away takes Images and Names with it', async () => {
  const user = userEvent.setup();
  renderApi({});
  const dialog = await newToken(user);

  await user.click(box(dialog, 'Read cameras and events'));
  expect(box(dialog, 'Read cameras and events')).not.toBeChecked();
  await user.click(box(dialog, 'Images'));
  expect(box(dialog, 'Read cameras and events')).toBeChecked();
  await user.click(box(dialog, 'Names'));
  await user.click(box(dialog, 'Switch the mode'));
  expect(box(dialog, 'See the mode')).toBeChecked();

  await user.click(box(dialog, 'Read cameras and events'));
  expect(box(dialog, 'Images')).not.toBeChecked();
  expect(box(dialog, 'Names')).not.toBeChecked();
  expect(box(dialog, 'Switch the mode')).toBeChecked();
});

test('the form says that pictures show faces and plates without Names, and that All takes in later cameras', async () => {
  renderApi({});
  const dialog = await newToken();

  expect(dialog).toHaveTextContent(
    'Pictures of the cameras and events. Faces and licence plates can be seen in them, without Names too.',
  );
  expect(dialog).toHaveTextContent('All includes cameras added later.');
});

test('a token of the mode alone is asked for no camera', async () => {
  const user = userEvent.setup();
  const { sent } = renderApi({});
  const dialog = await newToken(user);

  await user.click(box(dialog, 'Read cameras and events'));
  expect(create(dialog)).toBeDisabled();
  await user.click(box(dialog, 'Switch the mode'));
  expect(within(dialog).queryByRole('radiogroup', { name: 'Cameras' })).not.toBeInTheDocument();

  await user.type(nameField(dialog), 'Keypad');
  await user.click(choice(dialog, 'Expires', 'Never'));
  await user.click(create(dialog));
  await screen.findByRole('dialog', { name: 'Token for Keypad' });
  expect(posted(sent)).toEqual([
    { name: 'Keypad', rights: ['see_mode', 'switch_mode'], cameras: null, expiresInDays: null },
  ]);
});

test('Chosen cameras are ticked by name, and at least one of them', async () => {
  const user = userEvent.setup();
  const { sent } = renderApi({});
  const dialog = await newToken(user);
  await user.type(nameField(dialog), 'Porch light');

  await user.click(choice(dialog, 'Cameras', 'Chosen'));
  expect(create(dialog)).toBeDisabled();
  await user.click(within(dialog).getByRole('checkbox', { name: 'Gate' }));
  await user.click(create(dialog));

  await screen.findByRole('dialog', { name: 'Token for Porch light' });
  expect(posted(sent)).toMatchObject([{ cameras: ['gate'] }]);
});

test('over plain HTTP the form warns that the token can be read, before there is one', async () => {
  vi.stubGlobal('isSecureContext', false);
  renderApi({});
  expect(await newToken()).toHaveTextContent('anyone on the network can read the token');
});

test('over a safe connection there is no such warning', async () => {
  vi.stubGlobal('isSecureContext', true);
  renderApi({});
  expect(await newToken()).not.toHaveTextContent('anyone on the network');
});

test('a name that is taken is said at the name, and the form keeps what was typed', async () => {
  const user = userEvent.setup();
  renderApi();
  const dialog = await newToken(user);
  await user.type(nameField(dialog), 'Gate opener');
  await user.click(create(dialog));

  expect(
    await within(dialog).findByText('A token with this name exists. Choose another name.'),
  ).toBeVisible();
  expect(nameField(dialog)).toHaveValue('Gate opener');
  await user.type(nameField(dialog), ' 2');
  expect(within(dialog).queryByText(/with this name exists/)).not.toBeInTheDocument();
});

test('an answer that is lost is said on the button, and the list is read again for what was made', async () => {
  const user = userEvent.setup();
  const { sent } = renderApi({}, (fetch) => async (input, init) => {
    const answer = await fetch(input, init);
    if (init?.method === 'POST') throw new TypeError('lost');
    return answer;
  });
  const dialog = await newToken(user);
  await user.type(nameField(dialog), 'Porch light');
  const before = sent.filter((one) => one.url.endsWith('/access-tokens')).length;
  await user.click(create(dialog));

  await waitFor(() => {
    expect(create(dialog)).toHaveAccessibleDescription();
  });
  expect(sent.filter((one) => one.url.endsWith('/access-tokens')).length).toBe(before + 2);
  await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
  expect(await tokenRow('Porch light')).toBeInTheDocument();
});

test('the key stands whole, once, with Copy, and is left nowhere', async () => {
  const user = userEvent.setup();
  const { kept, over } = keeping();
  const { unmount } = renderApi({}, over);
  const form = await newToken(user);
  await user.type(nameField(form), 'Porch light');
  await user.click(create(form));
  const dialog = await screen.findByRole('dialog', { name: 'Token for Porch light' });
  const key = kept.created?.key ?? '';

  expect(key.length > 40).toBe(true);
  expect(dialog).toHaveTextContent('Copy it now. It is shown only once.');
  const codes = Array.from(dialog.querySelectorAll('code'), (code) => code.textContent);
  expect(codes.filter((code) => code === key).length).toBe(1);

  await user.click(within(dialog).getByRole('button', { name: 'Copy token' }));
  expect((await navigator.clipboard.readText()) === key).toBe(true);
  // The command is for pasting into a chat or a script as well: it names the key and does not hold it.
  await user.click(within(dialog).getByRole('button', { name: 'Copy command' }));
  const command = await navigator.clipboard.readText();
  expect(command.includes(key)).toBe(false);
  expect(command).toBe(
    `curl -H "Authorization: Bearer TOKEN" ${new URL('api/integration/v1/me', document.baseURI).href}`,
  );

  await user.click(within(dialog).getByRole('button', { name: 'Done' }));
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(await tokenRow('Porch light')).toBeInTheDocument();
  expect(document.documentElement.outerHTML.includes(key)).toBe(false);
  expect(everywhere().includes(key)).toBe(false);
  unmount();
});

/** Makes a token with the clock in the test's hands, and stops at its key's dialog. */
async function madeWithClock(over?: (fetch: Fetch) => Fetch) {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
  const { kept, over: keep } = keeping();
  const drawn = renderApi({}, (fetch) => keep(over?.(fetch) ?? fetch));
  const form = await newToken(user);
  await user.type(nameField(form), 'Porch light');
  await user.click(create(form));
  const dialog = await screen.findByRole('dialog', { name: 'Token for Porch light' });
  const reads = () =>
    drawn.sent.filter((one) => one.method === 'GET' && one.url.endsWith('/access-tokens')).length;
  const pass = (ms: number) => act(() => vi.advanceTimersByTimeAsync(ms));
  return { ...drawn, user, dialog, reads, pass, id: kept.created?.token.id ?? '' };
}

test('the dialog waits for the first use, asking every 2 seconds, and says when it works', async () => {
  const { box: server, dialog, reads, pass, id } = await madeWithClock();
  expect(dialog).toHaveTextContent('Waiting for its first use');

  const before = reads();
  await pass(6000);
  const asked = reads() - before;
  expect(asked).toBeGreaterThanOrEqual(2);
  expect(asked).toBeLessThanOrEqual(4);
  expect(dialog).toHaveTextContent('Waiting for its first use');

  server.useAccessToken(id);
  await pass(2100);
  expect(dialog).toHaveTextContent('It works');
  expect(dialog).not.toHaveTextContent('Waiting for its first use');

  // It has its answer: nothing more is asked.
  const done = reads();
  await pass(6000);
  expect(reads()).toBe(done);
});

test('closed, the dialog asks no more', async () => {
  const { user, dialog, reads, pass } = await madeWithClock();
  await user.click(within(dialog).getByRole('button', { name: 'Done' }));
  await pass(100);
  const before = reads();
  await pass(6000);
  expect(reads()).toBe(before);
});

test('a read that fails while it waits is no answer: it goes on waiting', async () => {
  let down = false;
  const {
    box: server,
    dialog,
    pass,
    id,
  } = await madeWithClock((fetch) => (input, init) => {
    if (down && (init?.method ?? 'GET') === 'GET') return Promise.reject(new TypeError('down'));
    return fetch(input, init);
  });
  down = true;
  await pass(4100);
  expect(dialog).toHaveTextContent('Waiting for its first use');
  down = false;
  server.useAccessToken(id);
  await pass(2100);
  expect(dialog).toHaveTextContent('It works');
});

test('Replace is the same form filled in, and asks when the old token stops: in 24 hours at first', async () => {
  const user = userEvent.setup();
  const { sent } = renderApi();
  const panel = await openTokenPanel('Gate opener', user);
  await user.click(within(panel).getByRole('button', { name: 'Replace' }));
  const dialog = await screen.findByRole('dialog', { name: 'Replace Gate opener' });

  expect(nameField(dialog)).toHaveValue('Gate opener');
  for (const name of ['Read cameras and events', 'Images', 'Names']) {
    expect(box(dialog, name)).toBeChecked();
  }
  expect(box(dialog, 'See the mode')).not.toBeChecked();
  expect(choice(dialog, 'Cameras', 'Chosen')).toBeChecked();
  expect(await within(dialog).findByRole('checkbox', { name: 'Gate' })).toBeChecked();
  expect(choice(dialog, 'Expires', '1 year')).toBeChecked();
  expect(choice(dialog, 'The old token stops', 'In 24 hours')).toBeChecked();

  // What was refused is why it is replaced.
  await user.click(box(dialog, 'See the mode'));
  await user.click(within(dialog).getByRole('button', { name: 'Replace' }));

  await user.click(
    within(await screen.findByRole('dialog', { name: 'Token for Gate opener' })).getByRole(
      'button',
      { name: 'Done' },
    ),
  );
  expect(posted(sent)).toEqual([
    {
      name: 'Gate opener',
      rights: ['read', 'images', 'names', 'see_mode'],
      cameras: ['gate'],
      expiresInDays: 365,
      oldStops: 'in24Hours',
    },
  ]);
  expect(await tokenRow('Gate opener \\(old\\)')).toBeInTheDocument();
  expect(screen.queryByRole('complementary')).not.toBeInTheDocument();
});

test('the old token can be stopped now, and is gone from the list', async () => {
  const user = userEvent.setup();
  renderApi();
  const panel = await openTokenPanel('Home automation', user);
  await user.click(within(panel).getByRole('button', { name: 'Replace' }));
  const dialog = await screen.findByRole('dialog', { name: 'Replace Home automation' });
  await user.click(choice(dialog, 'The old token stops', 'Now'));
  await user.click(within(dialog).getByRole('button', { name: 'Replace' }));

  const key = await screen.findByRole('dialog', { name: 'Token for Home automation' });
  await user.click(within(key).getByRole('button', { name: 'Done' }));
  await waitFor(() => {
    expect(screen.getAllByRole('button', { name: /^Home automation/ })).toHaveLength(1);
  });
  expect(screen.queryByText(/\(old\)/)).not.toBeInTheDocument();
});

test('an expired token has stopped already: its replacement does not ask when', async () => {
  const user = userEvent.setup();
  const { sent } = renderApi();
  const panel = await openTokenPanel('Old dashboard', user);
  await user.click(within(panel).getByRole('button', { name: 'Replace' }));
  const dialog = await screen.findByRole('dialog', { name: 'Replace Old dashboard' });

  expect(choice(dialog, 'Expires', '30 days')).toBeChecked();
  expect(within(dialog).queryByText('The old token stops')).not.toBeInTheDocument();
  await user.click(within(dialog).getByRole('button', { name: 'Replace' }));
  await screen.findByRole('dialog', { name: 'Token for Old dashboard' });
  expect(posted(sent)).toMatchObject([{ oldStops: 'now' }]);
});

test('a token whose cameras are gone is replaced with none ticked, never with all', async () => {
  const user = userEvent.setup();
  renderApi(undefined, listingOne({ cameras: [] }));
  const panel = await openTokenPanel('Home automation', user);
  await user.click(within(panel).getByRole('button', { name: 'Replace' }));
  const dialog = await screen.findByRole('dialog', { name: 'Replace Home automation' });

  expect(choice(dialog, 'Cameras', 'Chosen')).toBeChecked();
  expect(within(dialog).getByRole('button', { name: 'Replace' })).toBeDisabled();
});

test('a link fills in the name and what is asked for, and makes nothing', async () => {
  window.location.hash =
    '#/settings/api?new=1&name=Porch%20light&rights=images,switch_mode,delete_footage&cameras=gate&expires=never';
  const { sent } = renderApi({});
  const dialog = await screen.findByRole('dialog', { name: 'New token' });

  expect(nameField(dialog)).toHaveValue('Porch light');
  // Each with what it needs; the right there is not is left out.
  for (const name of ['Read cameras and events', 'Images', 'See the mode', 'Switch the mode']) {
    expect(box(dialog, name)).toBeChecked();
  }
  expect(box(dialog, 'Names')).not.toBeChecked();
  // Which cameras and how long are the administrator's to say.
  expect(choice(dialog, 'Cameras', 'All')).toBeChecked();
  expect(choice(dialog, 'Expires', '1 year')).toBeChecked();
  expect(posted(sent)).toEqual([]);
  // Used once: a reload or a press on Back does not open it again.
  expect(window.location.hash).toBe('#/settings/api');
});

test('a link that asks for nothing known begins as the form does', async () => {
  window.location.hash = `#/settings/api?new=1&name=${'x'.repeat(80)}&rights=delete_footage`;
  renderApi({});
  const dialog = await screen.findByRole('dialog', { name: 'New token' });

  expect(nameField(dialog)).toHaveValue('x'.repeat(60));
  expect(box(dialog, 'Read cameras and events')).toBeChecked();
  expect(box(dialog, 'Images')).not.toBeChecked();
});

test('a link opens the form on a page that is open already, and closed it stays closed', async () => {
  const user = userEvent.setup();
  renderApi();
  await tokenRow('Gate opener');
  act(() => {
    window.location.hash = '#/settings/api?new=1&name=Porch%20light&rights=read';
  });
  const dialog = await screen.findByRole('dialog', { name: 'New token' });
  expect(nameField(dialog)).toHaveValue('Porch light');

  await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  // And the next form is an empty one.
  expect(nameField(await newToken(user))).toHaveValue('');
});

test('a link opens no form for anyone but an administrator', async () => {
  window.location.hash = '#/settings/api?new=1&name=Porch%20light&rights=read';
  renderApi({ as: 'view' });
  await screen.findByRole('navigation', { name: 'Settings' });
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 50));
  });
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});
