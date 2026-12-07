import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { SmartSearchRequest } from '../../api/types';
import { AREAS, type Area } from '../../screens/areas';
import { Events } from '../../screens/events/Events';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { stubViewportWidth } from '../../test/viewport';
import { formatClock } from '../../time/boxTime';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets } from '../../video/fakes';

/*
 * Search with a sentence. The describe field (drawn by Smart search while it is on),
 * its ranked results best first with their reasons, the day and camera words as removable chips,
 * scenes, and a sentence the worker could not read. The mock box's objects and scenes are made up
 * (`modules/smart_search/mock.ts`): a person in a red jacket at Gate then Yard two hours ago, a
 * white car parked on the Dune.
 */

vi.setConfig({ testTimeout: 30_000 });

const NOW = Date.parse('2026-11-15T12:00:00Z');
const HOUR = 3_600_000;
const area = AREAS.find((one) => one.id === 'events') as Area;

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  window.localStorage.clear();
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
  vi.unstubAllGlobals();
  window.location.hash = '';
});

/** The mock box, Smart search on unless `off`, every ranked search noted. */
async function box({ off = false, workerAway = false, modelMissing = false } = {}) {
  const mock = createMockControlPlane(NOW, {
    modelsFor: ['smart_search'],
    smartSearchWorkerAway: workerAway,
    smartSearchModelMissing: modelMissing,
  });
  const ranked: SmartSearchRequest[] = [];
  const fetch: Fetch = async (input, init) => {
    const url = new URL(input, 'https://box.example');
    if (url.pathname.endsWith('/smart-search/search') && typeof init?.body === 'string') {
      ranked.push(JSON.parse(init.body) as SmartSearchRequest);
    }
    return mock.fetch(input, init);
  };
  const api = createApiClient({ fetch });
  if (!off) await api.updateSettings({ values: { 'analysis.smart_search': true } });
  return { api, ranked };
}

function renderEvents(api: ReturnType<typeof createApiClient>, path: string) {
  window.location.hash = `#/events${path}`;
  render(
    <ApiContext value={api}>
      <AsAdmin me={ADMIN_ME}>
        <LiveSocketContext value={fakeSockets().create}>
          <Events area={area} path={path} />
        </LiveSocketContext>
      </AsAdmin>
    </ApiContext>,
  );
  return userEvent.setup();
}

/** The filter column: the page's own on a wide screen, the Filters sheet on a phone. */
async function filters(user: ReturnType<typeof userEvent.setup>, phone: boolean) {
  if (!phone) return document.body;
  // One filter control on a phone: the conditions are the saved filters' menu's last row.
  await user.click(await screen.findByRole('button', { name: /^Saved filter/ }));
  await user.click(await screen.findByRole('menuitem', { name: /^Edit conditions/ }));
  return screen.findByRole('dialog', { name: 'Filters' });
}

/** The ranked results shown, once they are: each its `li` (a card or a row). */
async function rankedResults(): Promise<HTMLElement[]> {
  return waitFor(() => {
    const found = [...document.querySelectorAll<HTMLElement>('li[data-reason]')].filter(
      (one) => one.closest('[role="dialog"]') === null,
    );
    if (found.length === 0) throw new Error('No ranked results yet');
    return found;
  });
}

const address = () => new URLSearchParams(window.location.hash.split('?')[1]);

test('a sentence search that failed says so in Bullseye’s words with Try again, never the box’s own', async () => {
  const mock = createMockControlPlane(NOW, { modelsFor: ['smart_search'] });
  const state = { failing: true };
  const api = createApiClient({
    fetch: (input, init) =>
      state.failing && input.includes('/smart-search/search')
        ? Promise.resolve(
            new Response(
              JSON.stringify({
                type: 'urn:bullseye:problem:internal',
                title: 'Something failed on the server',
                status: 500,
                detail: 'Trace 0af7651916cd43dd8448eb211c80319c.',
              }),
              { status: 500, headers: { 'Content-Type': 'application/problem+json' } },
            ),
          )
        : mock.fetch(input, init),
  });
  await api.updateSettings({ values: { 'analysis.smart_search': true } });
  const user = renderEvents(api, `?show=all&describe=${encodeURIComponent('red jacket')}`);

  const alert = await screen.findByRole('alert');
  await waitFor(() => {
    expect(alert).toHaveTextContent('Bullseye could not run this search.');
  });
  expect(alert).not.toHaveTextContent(/Something failed on the server|Trace/);

  state.failing = false;
  await user.click(within(alert).getByRole('button', { name: 'Try again' }));
  expect((await rankedResults()).length).toBeGreaterThan(0);
}, 120_000);

test('words the box cannot search are said plainly, with Clear the words, never Try again', async () => {
  // An address made elsewhere (a bookmark, a link) can hold more than the field takes: 201 characters.
  const { api } = await box();
  const user = renderEvents(api, `?show=all&describe=${'a'.repeat(201)}`);

  await waitFor(() => {
    expect(screen.getByRole('alert')).toHaveTextContent(
      'These words cannot be searched. Use at most 200 characters.',
    );
  });
  const alert = screen.getByRole('alert');
  // Trying again would be refused again; the box's own words never show.
  expect(within(alert).queryByRole('button', { name: 'Try again' })).toBeNull();
  expect(alert).not.toHaveTextContent(/could not run|At most 200 characters/);

  await user.click(within(alert).getByRole('button', { name: 'Clear the words' }));
  // The search runs again without them: the address drops them, and the results come instead of the alert.
  await waitFor(() => {
    expect(address().has('describe')).toBe(false);
  });
  await waitFor(() => {
    expect(screen.queryByRole('alert')).toBeNull();
  });
}, 120_000);

test('while older footage is reindexed, the results say so with its progress and still show', async () => {
  const { api } = await box();
  renderEvents(api, `?show=all&describe=${encodeURIComponent('red jacket')}`);
  expect((await rankedResults()).length).toBeGreaterThan(0);
  expect(screen.queryByText(/Older footage is searchable by sentence/)).toBeNull();
  cleanup();

  await api.startStaleReindex('smart_search');
  renderEvents(api, `?show=all&describe=${encodeURIComponent('red jacket')}`);
  expect(
    await screen.findByText(
      /^Older footage is searchable by sentence only after reindexing: \d+%$/,
    ),
  ).toBeInTheDocument();
  expect((await rankedResults()).length).toBeGreaterThan(0);
});

test('a user who may not read the reindex runs is told, from the search itself, that some older footage may be missing', async () => {
  const mock = createMockControlPlane(NOW, { modelsFor: ['smart_search'] });
  const fetch: Fetch = async (input, init) => {
    const url = new URL(input, 'https://box.example');
    if (url.pathname.endsWith('/reindex')) {
      return new Response(JSON.stringify({ title: 'Forbidden', status: 403 }), {
        status: 403,
        headers: { 'content-type': 'application/problem+json' },
      });
    }
    const answer = await mock.fetch(input, init);
    if (!url.pathname.endsWith('/smart-search/search')) return answer;
    const body = (await answer.json()) as object;
    return new Response(JSON.stringify({ ...body, reindexing: true }), {
      status: answer.status,
      headers: { 'content-type': 'application/json' },
    });
  };
  const api = createApiClient({ fetch });
  await api.updateSettings({ values: { 'analysis.smart_search': true } });
  renderEvents(api, `?show=all&describe=${encodeURIComponent('red jacket')}`);

  expect(
    await screen.findByText('Some older footage is still being reindexed and may be missing'),
  ).toBeInTheDocument();
  expect((await rankedResults()).length).toBeGreaterThan(0);
  expect(screen.queryByText(/only after reindexing: \d+%/)).toBeNull();
});

describe.each([
  ['375 px', 375],
  ['desktop', 1600],
])('at %s', (_name, width) => {
  const phone = width < 600;
  beforeEach(() => {
    stubViewportWidth(width);
  });

  test('a sentence shows results best first with their reasons', async () => {
    const { api, ranked } = await box();
    const user = renderEvents(api, '?show=all');

    const column = await filters(user, phone);
    const field = await within(column).findByRole('searchbox', {
      name: 'Describe what you are looking for',
    });
    await user.type(field, 'red jacket{Enter}');
    if (phone) await user.click(screen.getByRole('button', { name: /^Show/ }));

    const results = await rankedResults();
    expect(ranked.at(-1)?.text).toBe('red jacket');
    expect(address().get('describe')).toBe('red jacket');
    expect(screen.getByText('Best matches first')).toBeInTheDocument();
    // One result per object: the red jacket at Gate and at Yard, first, and nothing else.
    expect(results.map((one) => one.dataset.eventId).sort()).toEqual(['ss-event-1', 'ss-event-2']);
    // The surest reason in a word and a score, the others behind the (i).
    const gate = results.find((one) => one.dataset.eventId === 'ss-event-1') as HTMLElement;
    expect(gate).toHaveTextContent('Top colour: red, strong 0.91');
    // The object's own event: it reads Person, as any result of that event.
    expect(gate).toHaveTextContent('Person');
    expect(within(gate).getByRole('button', { name: /Why this result/ })).toBeInTheDocument();
  });

  test('a scene result opens playback at its start', async () => {
    const { api } = await box();
    const user = renderEvents(api, `?show=all&describe=${encodeURIComponent('white car parked')}`);

    const results = await rankedResults();
    const scene = results.find((one) => one.dataset.eventId === 'ss-scene-1');
    if (scene === undefined) throw new Error('No scene result');
    // "Scene" once: the result's kind word, no badge beside it.
    expect(within(scene).getAllByText('Scene')).toHaveLength(1);
    const from = NOW - 5 * HOUR + 60_000;
    expect(scene).toHaveTextContent(`${formatClock(from)} to ${formatClock(NOW - 2.5 * HOUR)}`);

    await user.click(within(scene).getAllByRole('button')[0] as HTMLElement);
    // The player opens on the Dune, the scene's start its moment.
    const player = phone
      ? await screen.findByRole('dialog')
      : await screen.findByRole('complementary', { name: 'Player' });
    await waitFor(() => {
      expect(player).toHaveTextContent('Dune');
    });
    if (!phone) expect(player).toHaveTextContent(formatClock(from, { seconds: true }));
    // What it is in the module's words, never a detector's tag.
    expect(player).toHaveTextContent(`Scene, ${formatClock(from)} to`);
    expect(player).not.toHaveTextContent('Bullseye detections');
  });

  test('yesterday becomes a chip that can be removed', async () => {
    const { api, ranked } = await box();
    const user = renderEvents(
      api,
      `?show=all&describe=${encodeURIComponent('red jacket yesterday')}`,
    );

    const chips = await screen.findByRole('list', { name: 'Taken from your description' });
    expect(within(chips).getByText('yesterday')).toBeInTheDocument();
    // Yesterday holds none of the made-up walk, which was today.
    expect(await screen.findByText('Nothing matches')).toBeInTheDocument();

    await user.click(within(chips).getByRole('button', { name: 'Remove yesterday' }));

    // Kept in the sentence: no chip, the walk is found, and the address keeps the choice.
    await rankedResults();
    expect(screen.queryByRole('list', { name: 'Taken from your description' })).toBeNull();
    expect(ranked.at(-1)?.keep).toEqual(['yesterday']);
    expect(address().getAll('keep')).toEqual(['yesterday']);
  });

  test('the describe field is absent while the module is off', async () => {
    const { api, ranked } = await box({ off: true });
    const user = renderEvents(api, '?show=all');

    const column = await filters(user, phone);
    // The core's own groups are drawn; Smart search adds nothing, not even a disabled field.
    expect(await within(column).findByText('Event type')).toBeInTheDocument();
    expect(within(column).queryByRole('searchbox', { name: /Describe/ })).toBeNull();
    expect(ranked).toEqual([]);
  });

  test('with the worker away the callout names it and attribute results stay', async () => {
    const { api } = await box({ workerAway: true });
    const filter = await api.createFilter({
      name: 'Red tops',
      conditions: {
        version: 1,
        all: [{ kind: 'attribute', attribute: 'upper_color', values: ['red'] }],
      },
    });
    renderEvents(api, `?filter=${filter.id}&describe=${encodeURIComponent('red jacket')}`);

    const callout = await screen.findByText(/the AI worker that reads it is away/);
    expect(callout).toHaveTextContent('These results match your other filters only.');
    // The filter's answer stays, newest first and unranked: never a score of 0.
    const results = await rankedResults();
    expect(screen.getByText('Newest first')).toBeInTheDocument();
    for (const one of results) {
      expect(one).toHaveTextContent('Not ranked: matches your other filters');
      expect(one.textContent).not.toMatch(/\b0\.00\b/);
    }
  });

  test('with its text model not installed the callout says so and links to the model library at its family', async () => {
    const { api } = await box({ modelMissing: true });
    renderEvents(api, `?show=all&describe=${encodeURIComponent('red jacket')}`);

    const callout = await screen.findByText(/Smart search needs its text model/);
    // Never the worker: a fresh install has nothing away, only a model to install.
    expect(screen.queryByText(/the AI worker that reads it is away/)).toBeNull();
    const link = within(callout.closest('[role="status"]') as HTMLElement).getByRole('link', {
      name: 'Install it in the model library',
    });
    expect(link).toHaveAttribute('href', '#/settings/intelligence/models/embed-text');
  });

  test('no reason line contains a middle dot or a bare percentage', async () => {
    const { api } = await box();
    renderEvents(api, `?show=all&describe=${encodeURIComponent('red jacket white car')}`);

    const results = await rankedResults();
    for (const one of results) {
      const line = one.querySelector('[data-reason] > div, li > div:last-child');
      const text = line?.textContent ?? '';
      expect(text).not.toBe('');
      expect(text).not.toContain('·');
      expect(text).not.toMatch(/\d\s*%/);
      // A strength is a word and a score, never a code such as upper_color.
      expect(text).not.toMatch(/[a-z]+_[a-z]+/);
    }
  });
});
