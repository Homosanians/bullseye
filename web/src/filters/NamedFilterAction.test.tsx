import { cleanup, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import type { FilterCondition, SavedFilter } from '../api/types';
import { ADMIN_ME, AsAdmin } from '../test/asAdmin';
import { NamedFilterAction } from './NamedFilterAction';

/*
 * New filter where a person or a vehicle is shown: it opens the editor with them ticked, or the
 * filter I already have of them.
 */

afterEach(() => {
  cleanup();
  window.location.hash = '';
});

const VAN: FilterCondition = { kind: 'identity_match', identities: ['van'] };

const filter = (
  id: string,
  all: FilterCondition[],
  extra: Partial<SavedFilter> = {},
): SavedFilter => ({
  id,
  name: id,
  visibility: 'private',
  builtIn: null,
  ownerUserId: ADMIN_ME.id,
  createdBy: ADMIN_ME.id,
  conditions: { version: 1, all },
  revision: 1,
  created: '',
  updated: '',
  hiddenCameras: 0,
  ...extra,
});

function renderAction(filters: SavedFilter[] | 'broken' | 'slow', others: SavedFilter[] = []) {
  const api = createApiClient({
    fetch: (input) => {
      if (filters === 'slow') return new Promise(() => undefined);
      if (filters === 'broken')
        return Promise.resolve(
          Response.json({ type: 'about:blank', title: 'Broken', status: 500 }, { status: 500 }),
        );
      return Promise.resolve(
        Response.json(/filters$/.test(input) ? { filters, others, groups: [] } : { places: [] }),
      );
    },
  });
  render(
    <ApiContext value={api}>
      <AsAdmin>
        <NamedFilterAction id="van" name="Grey van" />
      </AsAdmin>
    </ApiContext>,
  );
  return userEvent.setup();
}

test('New filter opens the editor with the thing and its name', async () => {
  const user = renderAction([
    // Each of these asks for more than the van, for another, or is not one I would open for it.
    filter('two', [{ kind: 'identity_match', identities: ['van', 'person-a'] }]),
    filter('other', [{ kind: 'identity_match', identities: ['person-a'] }]),
    filter('or', [{ kind: 'any_of', groups: [[VAN], [{ kind: 'unknown_face' }]] }]),
    filter('listed', [VAN, { kind: 'list_match', lists: ['l'] }]),
    filter('module', [VAN], { module: 'plates', visibility: 'public', ownerUserId: null }),
  ]);
  await user.click(await screen.findByRole('button', { name: 'New filter for Grey van' }));
  expect(window.location.hash).toBe('#/events?newFilterFor=van&newFilterName=Grey+van');
});

test('a filter of mine that names only this thing is opened instead, and mine before a shared one', async () => {
  const user = renderAction([
    filter('shared', [VAN], { visibility: 'public', ownerUserId: 'someone' }),
    filter('mine', [VAN, { kind: 'mode', modes: ['away'] } as unknown as FilterCondition]),
  ]);
  await user.click(await screen.findByRole('button', { name: 'Open filter for Grey van' }));
  expect(window.location.hash).toBe('#/events?filter=mine');
  expect(screen.queryByRole('button', { name: /^New filter/ })).toBeNull();
});

test("another user's private filter is not mine to open", async () => {
  renderAction([], [filter('theirs', [VAN], { ownerUserId: 'someone' })]);
  expect(await screen.findByRole('button', { name: 'New filter for Grey van' })).toBeVisible();
});

test('nothing is offered until my filters are read, and New filter when they cannot be', async () => {
  renderAction('slow');
  await new Promise((resolve) => setTimeout(resolve, 20));
  expect(screen.queryByRole('button')).toBeNull();
  cleanup();
  renderAction('broken');
  await waitFor(() => {
    expect(screen.getByRole('button', { name: 'New filter for Grey van' })).toBeInTheDocument();
  });
});
