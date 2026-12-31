import { cleanup, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, test } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import type { FilterCondition, FilterSubscription, SavedFilter } from '../api/types';
import { ADMIN_ME, AsAdmin } from '../test/asAdmin';
import { NamedFilterAction, freeName } from './NamedFilterAction';
import { NamedFiltersStay } from './NamedFiltersStay';

/*
 * New filter where a person or a vehicle is shown: it opens the editor with them ticked, or the
 * filter I already have of them.
 */

afterEach(() => {
  cleanup();
  window.location.hash = '';
});

const asked: string[] = [];

const subscription = (filterId: string): FilterSubscription => ({
  id: `sub-${filterId}`,
  userId: ADMIN_ME.id,
  filterId,
  channels: ['push'],
  level: 'normal',
  breakSeconds: null,
  quietHours: null,
  setBy: 'self',
  setByUserId: null,
  policy: 'may_leave',
  pausedUntil: null,
  mayLeave: true,
  followsLevel: true,
  nudge: 0,
  urgency: 'normal',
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
  created: '2026-01-02T03:04:05Z',
  updated: '2026-01-02T03:04:05Z',
  hiddenCameras: 0,
  ...extra,
});

/** `followed`: the filters that notify me; 'broken' when that cannot be read. */
function renderAction(
  filters: SavedFilter[] | 'broken' | 'slow',
  others: SavedFilter[] = [],
  followed: readonly string[] | 'broken' = [],
  me = ADMIN_ME,
) {
  asked.length = 0;
  const api = createApiClient({
    fetch: (input) => {
      asked.push(input.replace(/^.*api\/v1\//, ''));
      if (input.endsWith('subscriptions/mine'))
        return Promise.resolve(
          followed === 'broken'
            ? Response.json({ type: 'about:blank', title: 'Broken', status: 500 }, { status: 500 })
            : Response.json(followed.map(subscription)),
        );
      if (filters === 'slow') return new Promise(() => undefined);
      if (filters === 'broken')
        return Promise.resolve(
          Response.json({ type: 'about:blank', title: 'Broken', status: 500 }, { status: 500 }),
        );
      return Promise.resolve(
        Response.json(/filters$/.test(input) ? { filters, others, groups: [] } : []),
      );
    },
  });
  render(
    <ApiContext value={api}>
      <AsAdmin me={me}>
        <NamedFilterAction id="van" name="Grey van" />
        <NamedFiltersStay id="van" name="Grey van" />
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
  // None of them is the van's own, so what notifies me is not asked for each card.
  expect(asked).not.toContain('subscriptions/mine');
});

test('a filter that names only this thing and notifies me is opened in its editor, mine before a shared one', async () => {
  const user = renderAction(
    [
      filter('quiet', [VAN]),
      filter('shared', [VAN], { visibility: 'public', ownerUserId: 'someone' }),
      filter('mine-away', [VAN, { kind: 'mode', include: ['away'] }]),
      filter('mine', [VAN]),
    ],
    [],
    ['shared', 'mine-away', 'mine'],
  );
  await user.click(await screen.findByRole('button', { name: 'Open filter for Grey van' }));
  expect(window.location.hash).toBe('#/events?filter=mine&edit=1');
  expect(screen.queryByRole('button', { name: /^New filter/ })).toBeNull();
});

test('a filter of the thing kept to a camera, hours or a mode leaves New filter, though it notifies me', async () => {
  const limits: FilterCondition[] = [
    { kind: 'camera', include: ['gate'], leaveOut: [] },
    { kind: 'mode', include: ['away'] },
  ];
  for (const limit of limits) {
    renderAction([filter('limited', [VAN, limit])], [], ['limited']);
    expect(await screen.findByRole('button', { name: 'New filter for Grey van' })).toBeVisible();
    cleanup();
  }
});

test('one that does not notify me, or where that cannot be read, leaves New filter in its place', async () => {
  const shared = filter('shared', [VAN], { visibility: 'public', ownerUserId: 'someone' });
  for (const followed of [[], 'broken'] as const) {
    renderAction([shared, filter('mine', [VAN])], [], followed);
    expect(await screen.findByRole('button', { name: 'New filter for Grey van' })).toBeVisible();
    expect(screen.queryByRole('button', { name: /^Open filter/ })).toBeNull();
    cleanup();
  }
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

test('a second New filter for the same thing takes a free name of mine, whatever the letters', async () => {
  const camera: FilterCondition = { kind: 'camera', include: ['gate'], leaveOut: [] };
  const named = (name: string, extra: Partial<SavedFilter> = {}) =>
    filter(name, [VAN, camera], { name, ...extra });
  const nameAsked = async (filters: SavedFilter[], others: SavedFilter[] = []) => {
    const user = renderAction(filters, others);
    await user.click(await screen.findByRole('button', { name: 'New filter for Grey van' }));
    cleanup();
    return new URLSearchParams(window.location.hash.split('?')[1]).get('newFilterName');
  };
  expect(await nameAsked([named('grey VAN')])).toBe('Grey van 2');
  expect(await nameAsked([named('Grey van'), named('Grey van 2'), named('Grey van 4')])).toBe(
    'Grey van 3',
  );
  // A shared one, a list's own and another user's take no name of mine.
  expect(
    await nameAsked(
      [
        named('Grey van', { visibility: 'public', ownerUserId: null }),
        named('Grey van', { visibility: 'public', ownerUserId: null, module: 'plates' }),
      ],
      [named('Grey van', { ownerUserId: 'someone' })],
    ),
  ).toBe('Grey van');
});

test('a free name of a long one is no longer than a name may be', () => {
  const long = 'Grey van '.repeat(9).trim().slice(0, 60).trimEnd();
  const free = freeName(long, [filter('long', [VAN], { name: long })], ADMIN_ME.id);
  expect(free).toHaveLength(60);
  expect(free).toMatch(/ 2$/);
});

/** What the question before a deletion says of the filters that name the thing. */
async function staySaid(
  filters: Parameters<typeof renderAction>[0],
  others: SavedFilter[] = [],
  me = ADMIN_ME,
) {
  renderAction(filters, others, [], me);
  await screen.findByRole('button', { name: /filter for Grey van$/ });
  const said = screen.queryByText(
    'Filters that name Grey van stay, and find nothing new for that name.',
  );
  cleanup();
  return said !== null;
}

test('before a deletion the filters that name the thing are said, or that there may be some', async () => {
  const both: FilterCondition = { kind: 'identity_match', identities: ['van', 'person-a'] };
  expect(await staySaid([filter('mine', [both])])).toBe(true);
  expect(await staySaid([], [filter('theirs', [VAN], { ownerUserId: 'someone' })])).toBe(true);
  // An administrator sees every filter, so none means none.
  expect(await staySaid([filter('other', [{ kind: 'list_match', lists: ['l'] }])])).toBe(false);
  // Someone else cannot know of other users' own filters, nor anyone of what was not read.
  expect(await staySaid([], [], { ...ADMIN_ME, isAdmin: false })).toBe(true);
  expect(await staySaid('broken')).toBe(true);
});
