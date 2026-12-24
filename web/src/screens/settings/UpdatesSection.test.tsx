import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { seedUpdates, type UpdatesDemoState } from '../../api/mockUpdates';
import type { Updates } from '../../api/types';
import { AsAdmin } from '../../test/asAdmin';
import { Settings } from '../Settings';

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function Routed() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Settings path={hash.replace(/^#\/settings\/?/, '')} />;
}

beforeEach(() => {
  window.location.hash = '#/settings/system';
});

afterEach(() => {
  window.location.hash = '';
});

const at = (offsetMs: number) => new Date(Date.now() + offsetMs).toISOString();

const json = (status: number, body: unknown) =>
  Promise.resolve(
    new Response(JSON.stringify(body), {
      status,
      headers: { 'Content-Type': status >= 400 ? 'application/problem+json' : 'application/json' },
    }),
  );

interface Calls {
  installs: string[];
  checks: number;
  patches: string[];
}

/**
 * Settings › System with `GET updates` answering `state` (the demo's states, mockUpdates.ts); Check now and
 * Update now answer `onCheck` / `onInstall` when given, and the demo box everything else.
 */
function renderUpdates(
  state: UpdatesDemoState | Updates,
  options: {
    onCheck?: () => Promise<Response>;
    onInstall?: (target: string) => Promise<Response>;
  } = {},
) {
  const box = createMockControlPlane(Date.now());
  let updates: Updates = typeof state === 'string' ? seedUpdates(state, at) : state;
  const calls: Calls = { installs: [], checks: 0, patches: [] };
  const fetch: Fetch = (input, init) => {
    const url = input.split('?')[0] ?? '';
    const method = init?.method ?? 'GET';
    if (method === 'PATCH' && typeof init?.body === 'string') calls.patches.push(init.body);
    if (url.endsWith('/updates') && method === 'GET') return json(200, updates);
    if (url.endsWith('/updates/check') && method === 'POST') {
      calls.checks += 1;
      return options.onCheck ? options.onCheck() : json(200, updates);
    }
    if (url.endsWith('/updates/install') && method === 'POST') {
      const target = (
        JSON.parse(typeof init?.body === 'string' ? init.body : '{}') as { target: string }
      ).target;
      calls.installs.push(target);
      if (options.onInstall) return options.onInstall(target);
      updates = { ...updates, updater: 'busy', updaterStep: 'requested' };
      return json(200, updates);
    }
    return box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin>
        <Routed />
      </AsAdmin>
    </ApiContext>,
  );
  return calls;
}

const card = async () => {
  const heading = await screen.findByRole('heading', { name: 'Updates' });
  const section = heading.closest('section');
  if (!section) throw new Error('no Updates card');
  return section;
};

test('shows manual steps when updater absent', async () => {
  renderUpdates('manual');
  const updates = await card();
  expect(await within(updates).findByText(/BULLSEYE_VERSION=0\.2\.0/)).toBeInTheDocument();
  expect(within(updates).getByRole('button', { name: 'Copy the steps' })).toBeInTheDocument();
  expect(within(updates).getByText(/The updater is not running/)).toBeInTheDocument();
  expect(within(updates).queryByRole('button', { name: 'Update now' })).not.toBeInTheDocument();
});

test('update now disabled and busy while updater busy', async () => {
  renderUpdates('busy');
  const updates = await card();
  const button = await within(updates).findByRole('button', { name: 'Update now' });
  expect(button).toHaveAttribute('aria-busy', 'true');
  expect(button).toBeDisabled();
});

test('breaking release shows manual steps not update now', async () => {
  renderUpdates('breaking');
  const updates = await card();
  expect(await within(updates).findByText(/Follow the Upgrade notes/)).toBeInTheDocument();
  expect(within(updates).getByText(/breaking release/i)).toBeInTheDocument();
  expect(within(updates).queryByRole('button', { name: 'Update now' })).not.toBeInTheDocument();
});

test('the release offered links to its notes on GitHub', async () => {
  renderUpdates('available');
  const updates = await card();
  const notes = await within(updates).findByRole('link', { name: 'Release notes' });
  expect(notes).toHaveAttribute(
    'href',
    'https://github.com/Homosanians/bullseye/releases/tag/v0.2.0',
  );
  expect(notes).toHaveAttribute('target', '_blank');
  expect(within(updates).getByText('0.2.0')).toBeInTheDocument();
});

test('check now button busy then enabled, no status text', async () => {
  const user = userEvent.setup();
  let answer: (response: Response) => void = () => undefined;
  const before = seedUpdates('uptodate', at);
  const calls = renderUpdates(before, {
    onCheck: () =>
      new Promise((resolve) => {
        answer = resolve;
      }),
  });
  const updates = await card();
  const button = await within(updates).findByRole('button', { name: 'Check now' });
  const text = updates.textContent;
  await user.click(button);
  expect(calls.checks).toBe(1);
  expect(button).toHaveAttribute('aria-busy', 'true');
  answer(
    new Response(JSON.stringify({ ...before, lastCheck: at(0) }), {
      status: 200,
      headers: { 'Content-Type': 'application/json' },
    }),
  );
  await waitFor(() => {
    expect(button).not.toHaveAttribute('aria-busy', 'true');
  });
  expect(button).toBeEnabled();
  // The new time is the only change: no "Checked" or "Checking…" words.
  expect(within(updates).getByText('Just now')).toBeInTheDocument();
  expect(text).not.toMatch(/checked|checking/i);
  expect(updates.textContent).not.toMatch(/checked|checking/i);
});

test('check now is disabled while the version check is off', async () => {
  renderUpdates('off');
  const updates = await card();
  expect(await within(updates).findByRole('button', { name: 'Check now' })).toBeDisabled();
});

test('a failed check is the last check’s muted second line, never a colon after the time', async () => {
  renderUpdates('check-failed');
  const updates = await card();
  const detail = await within(updates).findByText("Couldn't check for updates");
  expect(detail.tagName).toBe('DD');
  expect(updates.textContent).not.toMatch(/ago: Couldn't|: Couldn't/);
});

test('update now asks first, says recording pauses, sends the version and closes on success', async () => {
  const user = userEvent.setup();
  const calls = renderUpdates('available');
  const updates = await card();
  await user.click(await within(updates).findByRole('button', { name: 'Update now' }));
  const dialog = await screen.findByRole('dialog', { name: 'Update Bullseye to 0.2.0?' });
  expect(dialog).toHaveTextContent(/Recording pauses for a short time/);
  expect(calls.installs).toEqual([]);
  await user.click(within(dialog).getByRole('button', { name: 'Update now' }));
  await waitFor(() => {
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
  expect(calls.installs).toEqual(['0.2.0']);
  const button = within(updates).getByRole('button', { name: 'Update now' });
  expect(button).toHaveAttribute('aria-busy', 'true');
});

test('a refused update keeps the dialog open with the reason on its button', async () => {
  const user = userEvent.setup();
  renderUpdates('available', {
    onInstall: () =>
      json(409, {
        type: 'urn:bullseye:problem:update',
        title: 'An update is already asked for',
        status: 409,
        reason: 'pending',
      }),
  });
  const updates = await card();
  await user.click(await within(updates).findByRole('button', { name: 'Update now' }));
  const dialog = await screen.findByRole('dialog');
  const confirm = within(dialog).getByRole('button', { name: 'Update now' });
  await user.click(confirm);
  await waitFor(() => {
    expect(confirm).toHaveAttribute('aria-description', 'An update is already asked for');
  });
  expect(screen.getByRole('dialog')).toBeInTheDocument();
});

test('updated says from which version to which', async () => {
  renderUpdates('updated');
  const updates = await card();
  expect(
    await within(updates).findByText('Bullseye was updated from 0.1.0 to 0.2.0.'),
  ).toBeInTheDocument();
});

test('rolled back says the earlier version is back and the backup is kept, with the reason', async () => {
  renderUpdates('rolled-back');
  const updates = await card();
  const said = await within(updates).findByText(/The update to 0\.2\.0 was undone/);
  expect(said).toHaveTextContent(
    'The update to 0.2.0 was undone, and 0.1.0 is back. The backup made before the update is kept. Camera Gate did not record again within 300 seconds.',
  );
});

test('interrupted offers Try again in place of Update now, through the same question', async () => {
  const user = userEvent.setup();
  const calls = renderUpdates('interrupted');
  const updates = await card();
  expect(
    await within(updates).findByText(
      /The update to 0\.2\.0 stopped before the switch, so nothing changed\./,
    ),
  ).toBeInTheDocument();
  expect(within(updates).queryByRole('button', { name: 'Update now' })).not.toBeInTheDocument();
  await user.click(within(updates).getByRole('button', { name: 'Try again' }));
  const dialog = await screen.findByRole('dialog', { name: 'Update Bullseye to 0.2.0?' });
  await user.click(within(dialog).getByRole('button', { name: 'Update now' }));
  await waitFor(() => {
    expect(calls.installs).toEqual(['0.2.0']);
  });
});

test('failed says going back failed too and the backup is kept', async () => {
  renderUpdates('failed');
  const updates = await card();
  expect(
    await within(updates).findByText(
      /The update to 0\.2\.0 failed, and going back to 0\.1\.0 failed too\./,
    ),
  ).toHaveTextContent(/The backup made before the update is kept\./);
});

test('refused says nothing stopped and recording never paused', async () => {
  renderUpdates('refused');
  const updates = await card();
  expect(
    await within(updates).findByText(
      /Bullseye did not update to 0\.2\.0\. Nothing stopped, so recording never paused\./,
    ),
  ).toBeInTheDocument();
});

test('a development build says so and offers no button', async () => {
  renderUpdates('dev');
  const updates = await card();
  expect(
    await within(updates).findByText('Development build. Updates come from its own deploy.'),
  ).toBeInTheDocument();
  expect(within(updates).queryByRole('button', { name: 'Check now' })).not.toBeInTheDocument();
  expect(within(updates).queryByRole('button', { name: 'Update now' })).not.toBeInTheDocument();
  // The server's own lower-case note is never drawn as it is.
  expect(updates.textContent).not.toContain('development build: updates');
});

test('the version check, its channel and how often it asks are settings of the card, saved with the page', async () => {
  const user = userEvent.setup();
  const calls = renderUpdates('uptodate');
  const updates = await card();
  // The settings are drawn again under the version once the updater's state is in.
  await within(updates).findByRole('button', { name: 'Check now' });
  expect(within(updates).getByRole('switch', { name: 'Check for updates' })).toBeChecked();
  const channel = within(updates).getByRole('radiogroup', { name: 'Channel' });
  expect(within(channel).getAllByRole('radio')).toHaveLength(2);
  expect(within(channel).getByRole('radio', { name: 'Stable' })).toBeChecked();
  expect(within(updates).getByRole('spinbutton', { name: 'Check every' })).toHaveValue(1);
  await user.click(within(channel).getByRole('radio', { name: 'Staging' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(calls.patches.at(-1)).toContain('"updates.channel":"staging"');
  });
});

test('automatic updates notify by default; Install asks for the window and the wait, saved with the page', async () => {
  const user = userEvent.setup();
  const calls = renderUpdates('available');
  const updates = await card();
  // The settings are drawn again under the release once the updater's state is in.
  await within(updates).findByRole('button', { name: 'Update now' });
  const auto = within(updates).getByRole('radiogroup', { name: 'Automatic updates' });
  expect(within(auto).getAllByRole('radio')).toEqual(
    ['Off', 'Notify', 'Install'].map((name) => within(auto).getByRole('radio', { name })),
  );
  expect(within(auto).getByRole('radio', { name: 'Notify' })).toBeChecked();
  // Install is offered once the updater's state is in.
  await waitFor(() => {
    expect(within(auto).getByRole('radio', { name: 'Install' })).toBeEnabled();
  });
  expect(within(updates).queryByRole('textbox', { name: /Window starts at/ })).toBeNull();
  expect(within(updates).queryByRole('spinbutton', { name: /Wait after a release/ })).toBeNull();
  await user.click(within(auto).getByRole('radio', { name: 'Install' }));
  // 03:00, as the server's clock format shows it (3:00 AM on a 12-hour clock).
  expect(
    within(updates).getByRole<HTMLInputElement>('textbox', { name: /Window starts at/ }).value,
  ).toMatch(/^0?3:00/);
  expect(within(updates).getByRole('spinbutton', { name: /Wait after a release/ })).toHaveValue(3);
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(calls.patches.at(-1)).toContain('"updates.auto":"install"');
  });
});

test('on Staging automatic updates do not wait, so the wait is not asked for', async () => {
  const user = userEvent.setup();
  renderUpdates('available');
  const updates = await card();
  await within(updates).findByRole('button', { name: 'Update now' });
  const auto = within(updates).getByRole('radiogroup', { name: 'Automatic updates' });
  await waitFor(() => {
    expect(within(auto).getByRole('radio', { name: 'Install' })).toBeEnabled();
  });
  await user.click(within(auto).getByRole('radio', { name: 'Install' }));
  const channel = within(updates).getByRole('radiogroup', { name: 'Channel' });
  await user.click(within(channel).getByRole('radio', { name: 'Staging' }));
  expect(within(updates).queryByRole('spinbutton', { name: /Wait after a release/ })).toBeNull();
  expect(within(updates).getByRole('textbox', { name: /Window starts at/ })).toBeInTheDocument();
  await user.click(within(channel).getByRole('radio', { name: 'Stable' }));
  expect(within(updates).getByRole('spinbutton', { name: /Wait after a release/ })).toHaveValue(3);
});

test('Install needs the updater: unavailable, with the reason beside it', async () => {
  renderUpdates('manual');
  const updates = await card();
  // The settings and the updater's state are two answers: the reason comes with the second.
  await within(updates).findByText('Install needs the updater, which is not running.');
  const auto = within(updates).getByRole('radiogroup', { name: 'Automatic updates' });
  expect(within(auto).getByRole('radio', { name: 'Install' })).toBeDisabled();
  expect(within(auto).getByRole('radio', { name: 'Notify' })).toBeEnabled();
});

test('the last automatic attempt is on the card, with how it ended', async () => {
  renderUpdates('automatic');
  const updates = await card();
  const label = await within(updates).findByText('Last automatic update');
  const row = label.closest('div');
  if (!row) throw new Error('no row');
  expect(row).toHaveTextContent(/Rolled back from 0\.2\.0/);
  expect(updates.textContent).not.toMatch(/·/);
});

test('an outcome the schedule asked for says it was automatic', async () => {
  renderUpdates('automatic');
  const updates = await card();
  expect(await within(updates).findByTestId('update-result')).toHaveTextContent(
    /^Automatic update\. The update to 0\.2\.0 was undone/,
  );
});

test('no middle dot and no "the box" in texts', () => {
  const core = JSON.parse(
    readFileSync(join(import.meta.dirname, '../../../../locales/en/core.json'), 'utf8'),
  ) as Record<string, unknown>;
  const texts = (value: unknown): string[] =>
    typeof value === 'string'
      ? [value]
      : value !== null && typeof value === 'object'
        ? Object.values(value).flatMap(texts)
        : [];
  const ours = [...texts(core.updates), ...texts(core.updateNotice)];
  expect(ours.length).toBeGreaterThan(10);
  expect(ours.filter((text) => /·|the box/i.test(text))).toEqual([]);
});
