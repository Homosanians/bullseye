import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ConnectionContext, type Connection, type ConnectionState } from '../api/connection';
import { ApiContext } from '../api/context';
import { seedUpdates } from '../api/mockUpdates';
import type { Me, Updates } from '../api/types';
import { ADMIN_ME, AsAdmin } from '../test/asAdmin';
import { UpdateNotice } from './UpdateNotice';

const at = (offsetMs: number) => new Date(Date.now() + offsetMs).toISOString();

beforeEach(() => {
  window.localStorage.clear();
});

afterEach(() => {
  window.localStorage.clear();
});

function connectionOf(state: ConnectionState): Connection {
  return {
    getState: () => state,
    subscribe: () => () => undefined,
    report: () => undefined,
    retryNow: () => undefined,
    reload: () => undefined,
    onRecovered: () => () => undefined,
  } as unknown as Connection;
}

function renderNotice(updates: Updates, options: { me?: Me; connection?: ConnectionState } = {}) {
  const asked: string[] = [];
  const fetch: Fetch = (input) => {
    const url = input;
    asked.push(url);
    return Promise.resolve(
      new Response(JSON.stringify(updates), {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
      }),
    );
  };
  const tree = (
    <ApiContext value={createApiClient({ fetch })}>
      <ConnectionContext
        value={connectionOf(options.connection ?? { reachable: true, updated: false })}
      >
        <AsAdmin {...(options.me ? { me: options.me } : {})}>
          <UpdateNotice />
        </AsAdmin>
      </ConnectionContext>
    </ApiContext>
  );
  const view = render(tree);
  return { asked, view };
}

test('an admin sees the newer release with its notes and the way to Settings, in the shell strip', async () => {
  renderNotice(seedUpdates('available', at));
  const notice = await screen.findByTestId('update-notice');
  expect(notice).toHaveTextContent('Bullseye 0.2.0 is available.');
  expect(notice).toHaveAttribute('data-shell-notice');
  const notes = screen.getByRole('link', { name: 'Release notes' });
  expect(notes).toHaveAttribute(
    'href',
    'https://github.com/Homosanians/bullseye/releases/tag/v0.2.0',
  );
  expect(screen.getByRole('link', { name: 'Details' })).toHaveAttribute(
    'href',
    '#/settings/system',
  );
});

test('notice hidden for non-admin', async () => {
  const viewer = {
    id: 'ann',
    name: 'Ann',
    email: null,
    level: 'view',
    permissions: [],
    isAdmin: false,
    mustChangePassword: false,
  } as unknown as Me;
  const { asked } = renderNotice(seedUpdates('available', at), { me: viewer });
  await act(async () => {
    await Promise.resolve();
  });
  expect(screen.queryByTestId('update-notice')).not.toBeInTheDocument();
  // Not even asked: `GET updates` is for admins.
  expect(asked).toEqual([]);
});

test('notice dismissed for one version returns for next', async () => {
  const user = userEvent.setup();
  const first = renderNotice(seedUpdates('available', at));
  await screen.findByTestId('update-notice');
  await user.click(screen.getByRole('button', { name: 'Hide until the next release' }));
  expect(screen.queryByTestId('update-notice')).not.toBeInTheDocument();
  first.view.unmount();

  // The same version stays hidden after a reload.
  const again = renderNotice(seedUpdates('available', at));
  await act(async () => {
    await Promise.resolve();
  });
  await waitFor(() => {
    expect(again.asked.length).toBeGreaterThan(0);
  });
  expect(screen.queryByTestId('update-notice')).not.toBeInTheDocument();
  again.view.unmount();

  // The next one shows.
  const next = seedUpdates('available', at);
  renderNotice({
    ...next,
    available: next.available && {
      ...next.available,
      version: '0.3.0',
      notes: 'https://github.com/Homosanians/bullseye/releases/tag/v0.3.0',
    },
  });
  expect(await screen.findByTestId('update-notice')).toHaveTextContent(
    'Bullseye 0.3.0 is available.',
  );
});

test('nothing while Bullseye cannot be reached or came back updated: the connection has the strip', async () => {
  renderNotice(seedUpdates('available', at), {
    connection: { reachable: false, updated: false },
  });
  await act(async () => {
    await Promise.resolve();
  });
  expect(screen.queryByTestId('update-notice')).not.toBeInTheDocument();
});

test('with automatic updates off, a newer release is not said in the strip; a failed update still is', async () => {
  const off = { ...seedUpdates('available', at), auto: 'off' as const };
  const { view, asked } = renderNotice(off);
  await waitFor(() => {
    expect(asked.length).toBeGreaterThan(0);
  });
  await act(async () => {
    await Promise.resolve();
  });
  expect(screen.queryByTestId('update-notice')).not.toBeInTheDocument();
  view.unmount();
  renderNotice({ ...seedUpdates('failed', at), auto: 'off' });
  expect(await screen.findByTestId('update-notice')).toHaveTextContent(/failed/);
});

test('nothing while an update runs, on a development build, or with nothing newer', async () => {
  for (const state of ['busy', 'dev', 'uptodate'] as const) {
    const { view, asked } = renderNotice(seedUpdates(state, at));
    await waitFor(() => {
      expect(asked.length).toBeGreaterThan(0);
    });
    await act(async () => {
      await Promise.resolve();
    });
    expect(screen.queryByTestId('update-notice')).not.toBeInTheDocument();
    view.unmount();
  }
});

test('a failed update is said in the strip to admins, links to the Updates card, and is hidden per attempt', async () => {
  const user = userEvent.setup();
  const failed = seedUpdates('failed', at);
  const first = renderNotice(failed);
  const notice = await screen.findByTestId('update-notice');
  // The failure comes before the release offered: one strip, one message.
  expect(notice).toHaveTextContent('The update to Bullseye 0.2.0 failed.');
  expect(notice).not.toHaveTextContent('is available');
  expect(screen.getByRole('link', { name: 'Details' })).toHaveAttribute(
    'href',
    '#/settings/system',
  );
  expect(screen.queryByRole('link', { name: 'Release notes' })).not.toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Hide this message' }));
  // Hidden, the release offered shows again in its place.
  expect(await screen.findByTestId('update-notice')).toHaveTextContent(
    'Bullseye 0.2.0 is available.',
  );
  first.view.unmount();

  // The same attempt stays hidden after a reload.
  const again = renderNotice(failed);
  expect(await screen.findByTestId('update-notice')).not.toHaveTextContent('failed');
  again.view.unmount();

  // Another attempt that failed is said again.
  renderNotice({
    ...failed,
    lastResult: failed.lastResult && { ...failed.lastResult, at: at(-60_000) },
  });
  expect(await screen.findByTestId('update-notice')).toHaveTextContent(
    'The update to Bullseye 0.2.0 failed.',
  );
});

test('one admin hiding the notice in a browser does not hide it for another admin in that browser', async () => {
  const user = userEvent.setup();
  const other = { ...ADMIN_ME, id: 'other-admin', name: 'Other' };
  const first = renderNotice(seedUpdates('available', at));
  await screen.findByTestId('update-notice');
  await user.click(screen.getByRole('button', { name: 'Hide until the next release' }));
  expect(screen.queryByTestId('update-notice')).not.toBeInTheDocument();
  first.view.unmount();

  const theirs = renderNotice(seedUpdates('available', at), { me: other });
  expect(await screen.findByTestId('update-notice')).toHaveTextContent(
    'Bullseye 0.2.0 is available.',
  );
  theirs.view.unmount();

  // A failed attempt one admin hid is still said to the other.
  const failed = seedUpdates('failed', at);
  const mine = renderNotice(failed);
  await screen.findByTestId('update-notice');
  await user.click(screen.getByRole('button', { name: 'Hide this message' }));
  mine.view.unmount();
  renderNotice(failed, { me: other });
  expect(await screen.findByTestId('update-notice')).toHaveTextContent(
    'The update to Bullseye 0.2.0 failed.',
  );
});

test('two failed attempts that ended at no known time are still two attempts', async () => {
  const user = userEvent.setup();
  const failed = seedUpdates('failed', at);
  const withoutTime = (error: string): Updates => ({
    ...failed,
    lastResult: failed.lastResult && { ...failed.lastResult, at: null, error },
  });
  const first = renderNotice(withoutTime('The backup could not be checked.'));
  await screen.findByTestId('update-notice');
  await user.click(screen.getByRole('button', { name: 'Hide this message' }));
  first.view.unmount();
  renderNotice(withoutTime('Bullseye 0.1.0 did not record again.'));
  expect(await screen.findByTestId('update-notice')).toHaveTextContent(
    'The update to Bullseye 0.2.0 failed.',
  );
});

test('a failed update is not said to anyone but an admin', async () => {
  const viewer = { isAdmin: false, permissions: [] } as unknown as Me;
  const { asked } = renderNotice(seedUpdates('failed', at), { me: viewer });
  await act(async () => {
    await Promise.resolve();
  });
  expect(screen.queryByTestId('update-notice')).not.toBeInTheDocument();
  expect(asked).toEqual([]);
});
