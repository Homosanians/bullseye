import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { AccessTokenCreated, Device } from '../../api/types';
import { listingOne, openTokenPanel, renderApi, tokenRow } from '../../test/apiSettings';
import { setBoxFormat } from '../../time/boxTime';
import { draftOf } from './api/tokenDraft';
import { TokenKeyDialog } from './api/TokenKeyDialog';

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
  vi.restoreAllMocks();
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
  // The key again, last: it is what must be on the clipboard when the dialog goes.
  await user.click(within(dialog).getByRole('button', { name: 'Copy token' }));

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
  await user.click(within(dialog).getByRole('button', { name: 'Copy token' }));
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

  const key = await screen.findByRole('dialog', { name: 'Token for Gate opener' });
  await user.click(within(key).getByRole('button', { name: 'Copy token' }));
  await user.click(within(key).getByRole('button', { name: 'Done' }));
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
  await user.click(within(key).getByRole('button', { name: 'Copy token' }));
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

/*
 * The dialog holds the only copy of the key. Until it was copied, or its program has called, nothing closes it or leaves the page
 * without a question.
 */

const KEY_DIALOG = 'Token for Porch light';
const CLOSE_QUESTION = 'Close without copying the token?';
const LEAVE_QUESTION = 'Leave without the token?';

/** Makes a token and stops at its key's dialog. */
async function made(user = userEvent.setup(), over?: (fetch: Fetch) => Fetch) {
  const drawn = renderApi({}, over);
  const form = await newToken(user);
  await user.type(nameField(form), 'Porch light');
  await user.click(create(form));
  return { ...drawn, user, dialog: await screen.findByRole('dialog', { name: KEY_DIALOG }) };
}

/** Presses Copy, and waits until the browser has it on the clipboard. */
async function copyKey(user: ReturnType<typeof userEvent.setup>, dialog: HTMLElement) {
  await user.click(within(dialog).getByRole('button', { name: 'Copy token' }));
  await within(dialog).findByText('Copied', { ignore: '[aria-hidden]' });
}

/** A press beside the dialog that is on top, as the pointer's first click or as the second half of a double one. */
const pressBeside = (detail = 1) => {
  fireEvent.mouseDown(screen.getAllByTestId('scrim').at(-1) as HTMLElement, { detail });
};

/** Holds the answer to a POST back until the test lets it go. */
function holding() {
  let release: () => void = () => undefined;
  const held = new Promise<void>((resolve) => {
    release = resolve;
  });
  const over =
    (fetch: Fetch): Fetch =>
    async (input, init) => {
      const answer = await fetch(input, init);
      if (init?.method === 'POST') await held;
      return answer;
    };
  return {
    over,
    release: () =>
      act(async () => {
        release();
        await held;
      }),
  };
}

const go = (hash: string) =>
  act(async () => {
    window.location.hash = hash;
    await new Promise((resolve) => setTimeout(resolve, 0));
  });

const unload = () => {
  const event = new Event('beforeunload', { cancelable: true });
  window.dispatchEvent(event);
  return event.defaultPrevented;
};

test.each([
  [
    'a press beside it',
    () => {
      pressBeside();
      return Promise.resolve();
    },
  ],
  ['Escape', (user: ReturnType<typeof userEvent.setup>) => user.keyboard('{Escape}')],
  [
    'the ×',
    (user: ReturnType<typeof userEvent.setup>, dialog: HTMLElement) =>
      user.click(within(dialog).getByRole('button', { name: 'Close' })),
  ],
  [
    'Done',
    (user: ReturnType<typeof userEvent.setup>, dialog: HTMLElement) =>
      user.click(within(dialog).getByRole('button', { name: 'Done' })),
  ],
])('a key nobody copied is not closed by %s without a question', async (_way, close) => {
  const { user, dialog } = await made();
  await close(user, dialog);

  const question = screen.getByRole('dialog', { name: CLOSE_QUESTION });
  expect(question).toHaveTextContent('It is shown only once.');
  expect(within(question).getByRole('button', { name: 'Keep open' })).toHaveFocus();
  // The way out of the question that takes no thought keeps the key.
  await user.keyboard('{Escape}');
  expect(screen.queryByRole('dialog', { name: CLOSE_QUESTION })).not.toBeInTheDocument();
  expect(dialog).toBeInTheDocument();

  await close(user, dialog);
  pressBeside();
  expect(screen.queryByRole('dialog', { name: CLOSE_QUESTION })).not.toBeInTheDocument();
  expect(dialog).toBeInTheDocument();

  // Who copied it by hand gets out through the question.
  await close(user, dialog);
  await user.click(
    within(screen.getByRole('dialog', { name: CLOSE_QUESTION })).getByRole('button', {
      name: 'Close without it',
    }),
  );
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});

test('a copy that did not work does not count as one', async () => {
  const { user, dialog } = await made();
  // As over plain HTTP: no clipboard, and the browser copies nothing either.
  vi.spyOn(navigator.clipboard, 'writeText').mockRejectedValue(new Error('no'));
  await user.click(within(dialog).getByRole('button', { name: 'Copy token' }));
  await user.click(within(dialog).getByRole('button', { name: 'Done' }));
  expect(screen.getByRole('dialog', { name: CLOSE_QUESTION })).toBeInTheDocument();
});

test('copying the command is not copying the key', async () => {
  const { user, dialog } = await made();
  await user.click(within(dialog).getByRole('button', { name: 'Copy command' }));
  await user.click(within(dialog).getByRole('button', { name: 'Done' }));
  expect(screen.getByRole('dialog', { name: CLOSE_QUESTION })).toBeInTheDocument();
});

test('once copied, it closes at once', async () => {
  const { user, dialog } = await made();
  await copyKey(user, dialog);
  pressBeside();
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});

test('once its program has called, it closes at once', async () => {
  const { box: server, user, dialog, pass, id } = await madeWithClock();
  server.useAccessToken(id);
  await pass(2100);
  expect(dialog).toHaveTextContent('It works');
  await user.keyboard('{Escape}');
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});

test('the second half of a double-click on Create closes nothing and asks nothing', async () => {
  const { dialog } = await made();
  pressBeside(2);
  expect(dialog).toBeInTheDocument();
  expect(screen.getAllByRole('dialog')).toHaveLength(1);
});

test('nor does that of a double-click on Replace', async () => {
  const user = userEvent.setup();
  renderApi();
  const panel = await openTokenPanel('Gate opener', user);
  await user.click(within(panel).getByRole('button', { name: 'Replace' }));
  const form = await screen.findByRole('dialog', { name: 'Replace Gate opener' });
  await user.click(within(form).getByRole('button', { name: 'Replace' }));
  const dialog = await screen.findByRole('dialog', { name: 'Token for Gate opener' });
  pressBeside(2);
  expect(dialog).toBeInTheDocument();
  expect(screen.getAllByRole('dialog')).toHaveLength(1);
});

test('leaving the section with a key nobody copied asks, and Stay keeps it', async () => {
  const { user, dialog } = await made();
  expect(unload()).toBe(true);
  await go('#/settings/users');

  const question = await screen.findByRole('dialog', { name: LEAVE_QUESTION });
  expect(question).toHaveTextContent('It is shown only once.');
  expect(window.location.hash).toBe('#/settings/api');
  expect(within(question).getByRole('button', { name: 'Stay' })).toHaveFocus();
  await user.click(within(question).getByRole('button', { name: 'Stay' }));
  expect(dialog).toBeInTheDocument();

  await go('#/live');
  await user.click(
    within(await screen.findByRole('dialog', { name: LEAVE_QUESTION })).getByRole('button', {
      name: 'Leave without it',
    }),
  );
  await waitFor(() => {
    expect(window.location.hash).toBe('#/live');
  });
});

test('a key that was copied holds nobody on the page', async () => {
  const { user, dialog } = await made();
  await copyKey(user, dialog);
  await waitFor(() => {
    expect(unload()).toBe(false);
  });
  await go('#/settings/users');
  expect(window.location.hash).toBe('#/settings/users');
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});

test('leaving while the token is being made asks, and Stay brings the key', async () => {
  const user = userEvent.setup();
  const { over, release } = holding();
  renderApi({}, over);
  const form = await newToken(user);
  await user.type(nameField(form), 'Porch light');
  await user.click(create(form));
  // Closed, it is being made all the same.
  await user.click(within(form).getByRole('button', { name: 'Cancel' }));
  expect(unload()).toBe(true);
  await go('#/settings/users');
  await user.click(
    within(await screen.findByRole('dialog', { name: LEAVE_QUESTION })).getByRole('button', {
      name: 'Stay',
    }),
  );
  await release();
  expect(await screen.findByRole('dialog', { name: KEY_DIALOG })).toBeInTheDocument();
});

test('a search in the settings while the token is being made does not lose the key', async () => {
  const user = userEvent.setup();
  const { over, release } = holding();
  renderApi({}, over);
  const form = await newToken(user);
  await user.type(nameField(form), 'Porch light');
  await user.click(create(form));
  await user.click(within(form).getByRole('button', { name: 'Cancel' }));
  await user.type(screen.getByRole('searchbox', { name: 'Search settings' }), 'disk');
  await screen.findByRole('heading', { name: 'Search results' });
  await release();
  expect(await screen.findByRole('dialog', { name: KEY_DIALOG })).toBeInTheDocument();
});

test('two tokens made at once show their keys one after the other', async () => {
  const user = userEvent.setup();
  const { over, release } = holding();
  renderApi({}, over);
  for (const name of ['Porch light', 'Hall light']) {
    const form = await newToken(user);
    await user.type(nameField(form), name);
    await user.click(create(form));
    await user.click(within(form).getByRole('button', { name: 'Cancel' }));
  }
  await release();
  for (const name of ['Porch light', 'Hall light']) {
    const key = await screen.findByRole('dialog', { name: `Token for ${name}` });
    await copyKey(user, key);
    await user.click(within(key).getByRole('button', { name: 'Done' }));
  }
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});

test('once the token could not be made, nothing holds the page', async () => {
  const user = userEvent.setup();
  renderApi();
  const form = await newToken(user);
  await user.type(nameField(form), 'Gate opener');
  await user.click(create(form));
  await within(form).findByText(/with this name exists/);
  await waitFor(() => {
    expect(unload()).toBe(false);
  });
});

test.each([
  ['a year, its end counted a moment before it was made', 365 * 86_400_000 - 40, 365],
  ['a year', 365 * 86_400_000, 365],
  ['what an extension left of it', 700 * 86_400_000, 365],
  ['a day less than a year', 364 * 86_400_000, 30],
  ['60 days', 60 * 86_400_000, 30],
  ['30 days', 30 * 86_400_000, 30],
])('Replace of a token for %s fills in no longer time than it had', (_what, span, days) => {
  const created = Date.parse('2026-10-13T08:00:00Z');
  expect(
    draftOf({
      id: 'one',
      name: 'Porch light',
      rights: ['read'],
      cameras: null,
      createdBy: 'Admin',
      createdById: 'you',
      makerActive: true,
      created: new Date(created).toISOString(),
      expires: new Date(created + span).toISOString(),
      lastUsed: null,
      replacedBy: null,
      refused: null,
    }).expiresInDays,
  ).toBe(days);
});

test('a camera deleted meanwhile is offered no more once the server refused it', async () => {
  const user = userEvent.setup();
  let deleted = false;
  renderApi({}, (fetch) => async (input, init) => {
    if (init?.method === 'POST') {
      deleted = true;
      return Response.json(
        {
          type: 'urn:bullseye:problem:validation',
          title: 'Some values are not valid',
          status: 422,
          errors: [{ path: 'cameras', message: 'One of these cameras does not exist.' }],
        },
        { status: 422, headers: { 'content-type': 'application/problem+json' } },
      );
    }
    const answer = await fetch(input, init);
    if (!deleted || !input.endsWith('/devices')) return answer;
    const { items, ...rest } = (await answer.json()) as { items: Device[] };
    return Response.json({ ...rest, items: items.filter((device) => device.id !== 'gate') });
  });
  const dialog = await newToken(user);
  await user.type(nameField(dialog), 'Porch light');
  await user.click(choice(dialog, 'Cameras', 'Chosen'));
  await user.click(within(dialog).getByRole('checkbox', { name: 'Gate' }));
  await user.click(create(dialog));

  await waitFor(() => {
    expect(within(dialog).queryByRole('checkbox', { name: 'Gate' })).not.toBeInTheDocument();
  });
  expect(within(dialog).getByRole('checkbox', { name: 'Yard' })).toBeInTheDocument();
  // What was ticked is gone with it, so there is nothing to make a token of yet.
  expect(create(dialog)).toBeDisabled();
});

test('a program that is refused while the dialog waits is said there, in the words of the panel', async () => {
  const { box: server, user, dialog, pass, id } = await madeWithClock();
  server.refuseAccessToken(id, 'see_mode');
  await pass(2100);
  expect(dialog).toHaveTextContent('Refused');
  expect(dialog).toHaveTextContent('See the mode, today');
  expect(dialog).not.toHaveTextContent('Waiting for its first use');

  // It goes on looking: the program may ask for what it may have next.
  server.useAccessToken(id);
  await pass(2100);
  expect(dialog).toHaveTextContent('It works');
  expect(dialog).toHaveTextContent('See the mode, today');
  await user.click(within(dialog).getByRole('button', { name: 'Done' }));
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});

test('a program that was refused has the key: the dialog closes at once', async () => {
  const { box: server, user, dialog, pass, id } = await madeWithClock();
  server.refuseAccessToken(id, 'see_mode');
  await pass(2100);
  await user.click(within(dialog).getByRole('button', { name: 'Done' }));
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});

test('a list that cannot be read again after a token was made says so, and keeps what it shows', async () => {
  const user = userEvent.setup();
  let down = false;
  renderApi(undefined, (fetch) => (input, init) => {
    if (init?.method === 'POST') down = true;
    else if (down && input.endsWith('/access-tokens')) return Promise.reject(new TypeError('down'));
    return fetch(input, init);
  });
  await tokenRow('Gate opener');
  const form = await newToken(user);
  await user.type(nameField(form), 'Porch light');
  await user.click(create(form));
  const dialog = await screen.findByRole('dialog', { name: KEY_DIALOG });
  await copyKey(user, dialog);
  await user.click(within(dialog).getByRole('button', { name: 'Done' }));

  expect(await screen.findByText('The tokens could not be read')).toBeVisible();
  expect(await tokenRow('Gate opener')).toBeInTheDocument();
  down = false;
  await user.click(screen.getByRole('button', { name: 'Try again' }));
  expect(await tokenRow('Porch light')).toBeInTheDocument();
  expect(screen.queryByText('The tokens could not be read')).not.toBeInTheDocument();
});

test('the cameras ticked are there again after a look at All and at a token that does not read', async () => {
  const user = userEvent.setup();
  renderApi({});
  const dialog = await newToken(user);
  await user.click(choice(dialog, 'Cameras', 'Chosen'));
  await user.click(within(dialog).getByRole('checkbox', { name: 'Gate' }));
  await user.click(choice(dialog, 'Cameras', 'All'));
  await user.click(box(dialog, 'Read cameras and events'));
  await user.click(box(dialog, 'Read cameras and events'));

  expect(choice(dialog, 'Cameras', 'All')).toBeChecked();
  await user.click(choice(dialog, 'Cameras', 'Chosen'));
  expect(within(dialog).getByRole('checkbox', { name: 'Gate' })).toBeChecked();
  expect(within(dialog).getByRole('checkbox', { name: 'Yard' })).not.toBeChecked();
});

/** The key's dialog of a server at another address than the test's own page. */
async function keyDialogAt(address: string) {
  const api = createApiClient({ fetch: createMockControlPlane(Date.now(), {}).fetch });
  const created = await api.createAccessToken({
    name: 'Porch light',
    rights: ['read'],
    cameras: null,
    expiresInDays: null,
  });
  render(
    <ApiContext value={api}>
      <TokenKeyDialog
        created={created}
        address={address}
        now={Date.now()}
        safe={false}
        onCopied={() => undefined}
        onSeen={() => undefined}
        onClose={() => undefined}
      />
    </ApiContext>,
  );
  return screen.getByRole('dialog', { name: KEY_DIALOG });
}

test('over HTTPS the dialog says what to do when curl refuses the certificate', async () => {
  const dialog = await keyDialogAt('https://bullseye.example/api/integration/v1');
  expect(dialog).toHaveTextContent('Does curl refuse the certificate?');
  expect(within(dialog).getByRole('link', { name: "Give it the server's own" })).toHaveAttribute(
    'href',
    'https://homosanians.github.io/bullseye/api/#when-the-certificate-is-refused',
  );
});

test('over plain HTTP there is no certificate to speak of', async () => {
  const dialog = await keyDialogAt('http://192.0.2.20/api/integration/v1');
  expect(dialog).not.toHaveTextContent('certificate');
});

test.each([
  ['Mozilla/5.0 (Windows NT 10.0; Win64; x64)', 'curl.exe -H'],
  ['Mozilla/5.0 (X11; Linux x86_64)', 'curl -H'],
])('the command runs where the person is: %s', async (agent, begins) => {
  vi.spyOn(window.navigator, 'userAgent', 'get').mockReturnValue(agent);
  const user = userEvent.setup();
  const dialog = await keyDialogAt('https://bullseye.example/api/integration/v1');
  await user.click(within(dialog).getByRole('button', { name: 'Copy command' }));
  const command = await navigator.clipboard.readText();
  expect(command.startsWith(begins)).toBe(true);
  expect(command).not.toContain('-k');
  expect(dialog.textContent.includes(command)).toBe(true);
});

test('the command copied after the key takes its place on the clipboard, so closing asks again', async () => {
  const { user, dialog } = await made();
  await copyKey(user, dialog);
  await user.click(within(dialog).getByRole('button', { name: 'Copy command' }));
  await user.click(within(dialog).getByRole('button', { name: 'Done' }));
  expect(await screen.findByRole('dialog', { name: CLOSE_QUESTION })).toBeInTheDocument();
});

test('but not once the program has called: then it has the key', async () => {
  const { box: server, user, dialog, pass, id } = await madeWithClock();
  server.useAccessToken(id);
  await pass(2100);
  await user.click(within(dialog).getByRole('button', { name: 'Copy command' }));
  await user.click(within(dialog).getByRole('button', { name: 'Done' }));
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});

test('a question that was answered by a copy does not come back with the next token', async () => {
  const user = userEvent.setup();
  const { over, release } = holding();
  renderApi({}, over);
  const form = await newToken(user);
  await user.type(nameField(form), 'Porch light');
  await user.click(create(form));
  await user.click(within(form).getByRole('button', { name: 'Cancel' }));
  await go('#/settings/users');
  await screen.findByRole('dialog', { name: LEAVE_QUESTION });
  // The answer comes while the question is open, and the key's dialog stands over it.
  await release();
  const key = await screen.findByRole('dialog', { name: KEY_DIALOG });
  await copyKey(user, key);
  await user.click(within(key).getByRole('button', { name: 'Done' }));
  await waitFor(() => {
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  const next = await newToken(user);
  await user.type(nameField(next), 'Hall light');
  await user.click(create(next));
  await screen.findByRole('dialog', { name: 'Token for Hall light' });
  expect(screen.queryByRole('dialog', { name: LEAVE_QUESTION })).not.toBeInTheDocument();
});

test('a question answered by the program itself does not come back when the clipboard is overwritten', async () => {
  const { user, dialog } = await made();
  await user.click(within(dialog).getByRole('button', { name: 'Done' }));
  await screen.findByRole('dialog', { name: CLOSE_QUESTION });
  // The copy that was still on its way when Done was pressed ends now.
  await act(async () => {
    within(dialog).getByRole('button', { name: 'Copy token', hidden: true }).click();
    await new Promise((resolve) => setTimeout(resolve, 20));
  });
  expect(screen.queryByRole('dialog', { name: CLOSE_QUESTION })).not.toBeInTheDocument();
  await user.click(within(dialog).getByRole('button', { name: 'Copy command' }));
  expect(screen.queryByRole('dialog', { name: CLOSE_QUESTION })).not.toBeInTheDocument();
});

test('a refusal in the dialog says that Replace gives the token more', async () => {
  const { box: server, dialog, pass, id } = await madeWithClock();
  expect(dialog).not.toHaveTextContent('Replace the token to give it more.');
  server.refuseAccessToken(id, 'see_mode');
  await pass(2100);
  expect(dialog).toHaveTextContent('Replace the token to give it more.');
});

test('a form a link filled in says so, and one opened here does not', async () => {
  window.location.hash = '#/settings/api?new=1&name=Porch%20light&rights=read,names';
  const user = userEvent.setup();
  renderApi({});
  const linked = await screen.findByRole('dialog', { name: 'New token' });
  expect(linked).toHaveTextContent('Filled in by a link. Check the rights.');
  await user.click(within(linked).getByRole('button', { name: 'Cancel' }));
  expect(await newToken(user)).not.toHaveTextContent('Filled in by a link');
});

test('cameras that could not be read are read again from the form', async () => {
  const user = userEvent.setup();
  let down = true;
  renderApi(
    {},
    (fetch) => (input, init) =>
      down && input.endsWith('/devices')
        ? Promise.reject(new TypeError('down'))
        : fetch(input, init),
  );
  const dialog = await newToken(user);
  await user.click(choice(dialog, 'Cameras', 'Chosen'));
  const again = await within(dialog).findByRole('button', { name: 'Try again' });
  await user.click(again);
  // It failed again: it is said again.
  await within(dialog).findByRole('button', { name: 'Try again' });
  down = false;
  await user.click(within(dialog).getByRole('button', { name: 'Try again' }));
  expect(await within(dialog).findByRole('checkbox', { name: 'Gate' })).toBeInTheDocument();
  expect(within(dialog).queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
});
