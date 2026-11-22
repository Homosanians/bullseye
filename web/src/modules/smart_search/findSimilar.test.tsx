import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import { ApiError, createApiClient, type ApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { SmartSearchObject, SmartSearchRequest } from '../../api/types';
import { AREAS, type Area } from '../../screens/areas';
import { Events } from '../../screens/events/Events';
import { eventsHref, LIST_AS_IS, parseEvents } from '../../screens/events/eventsAddress';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { stubViewportWidth } from '../../test/viewport';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets } from '../../video/fakes';
import { EVENT_ACTION } from './eventActions';
import { RankedResults } from './RankedResults';
import { READ } from './reads';

/*
 * "Find similar": the action in an event's details, Search in ranked mode with
 * the source as a removable chip, and the address that keeps it. The mock's objects are made up
 * (`mock.ts`): `ss-object-1`, a person in a red jacket at Gate; `ss-object-4` has no vectors.
 */

vi.setConfig({ testTimeout: 30_000 });

const NOW = Date.parse('2026-11-15T12:00:00Z');
const area = AREAS.find((one) => one.id === 'events') as Area;

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  window.localStorage.clear();
  stubViewportWidth(1600);
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
  vi.unstubAllGlobals();
  window.location.hash = '';
});

async function box({ off = false } = {}) {
  const mock = createMockControlPlane(NOW, { modelsFor: ['smart_search'] });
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

function renderEvents(api: ApiClient, path: string) {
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

const address = () => new URLSearchParams(window.location.hash.split('?')[1]);

const results = () =>
  waitFor(() => {
    const found = [...document.querySelectorAll<HTMLElement>('li[data-reason]')];
    if (found.length === 0) throw new Error('No ranked results yet');
    return found;
  });

describe('Search by an example', () => {
  test('the address opens ranked results with the source as a chip, and no source among them', async () => {
    const { api, ranked } = await box();
    renderEvents(api, '?show=detections&similar=ss-object-1');

    const found = await results();
    expect(ranked.at(-1)?.similarTo).toBe('ss-object-1');
    expect(ranked.at(-1)?.text).toBeUndefined();
    const chips = screen.getByRole('list', { name: 'Searching by example' });
    expect(within(chips).getByText(/^Similar to Person, Gate, /)).toBeInTheDocument();
    expect(screen.getByText('Best matches first')).toBeInTheDocument();
    expect(found.length).toBeGreaterThan(0);
    expect(found[0]).toHaveTextContent(/Looks similar, strong 0\.\d\d/);
    for (const one of found) {
      expect(one.textContent).not.toMatch(/%|·/);
    }
    expect(address().get('similar')).toBe('ss-object-1');
  });

  test('removing the chip leaves the address and the ranked results', async () => {
    const { api } = await box();
    const user = renderEvents(api, '?show=detections&similar=ss-object-1');
    await results();

    await user.click(screen.getByRole('button', { name: /^Remove Similar to Person/ }));

    await waitFor(() => {
      expect(address().has('similar')).toBe(false);
    });
    expect(screen.queryByRole('list', { name: 'Searching by example' })).toBeNull();
    expect(document.querySelector('li[data-reason]')).toBeNull();
  });

  test('a sentence asked takes the place of the example', async () => {
    const { api, ranked } = await box();
    const user = renderEvents(api, '?show=detections&similar=ss-object-1');
    await results();

    const field = await screen.findByRole('searchbox', {
      name: 'Describe what you are looking for',
    });
    await user.type(field, 'white car{Enter}');

    await waitFor(() => {
      expect(ranked.at(-1)?.text).toBe('white car');
    });
    expect(ranked.at(-1)?.similarTo).toBeUndefined();
    expect(address().has('similar')).toBe(false);
  });

  test('a source without vectors says why, in words, and lists nothing', async () => {
    const { api } = await box();
    renderEvents(api, '?show=detections&similar=ss-object-4');

    expect(await screen.findByText(/has not been described by the current model/)).toBeVisible();
    expect(document.querySelector('li[data-reason]')).toBeNull();
    expect(screen.queryByText('no_vectors')).toBeNull();
  });

  test('results keep the source label until All kinds is pressed, and the address keeps that', async () => {
    const { api, ranked } = await box();
    const user = renderEvents(api, '?show=detections&similar=ss-object-1');
    const labelled = await results();
    expect(labelled.some((one) => /Vehicle/i.test(one.textContent))).toBe(false);

    await user.click(screen.getByRole('button', { name: 'All kinds' }));

    await waitFor(() => {
      expect(ranked.at(-1)?.anyLabel).toBe(true);
    });
    await waitFor(() => {
      expect(address().get('anyLabel')).toBe('1');
    });
    await waitFor(() => {
      expect(document.body.textContent).toMatch(/Dune/);
    });
    expect(screen.getByRole('button', { name: 'All kinds' })).toHaveAttribute(
      'aria-pressed',
      'true',
    );
  });

  test('finding nothing says so and offers only what can help', async () => {
    const { api, ranked } = await box();
    const user = renderEvents(api, '?show=detections&similar=ss-object-3');

    expect(await screen.findByText('Nothing looked similar enough')).toBeVisible();
    expect(screen.getByText('Only the same kind of object was compared.')).toBeVisible();
    expect(document.body.textContent).not.toMatch(/time range|fewer filters/);

    await user.click(screen.getByRole('button', { name: 'Search all kinds' }));

    await waitFor(() => {
      expect(ranked.at(-1)?.anyLabel).toBe(true);
    });
    expect(
      await screen.findByText('No other event came close enough to this one to show.'),
    ).toBeVisible();
    expect(screen.queryByRole('button', { name: 'Search all kinds' })).toBeNull();
  });

  test('a saved filter that is gone is not said to be the event', async () => {
    const problem = { type: 'about:blank', title: 'The filter was not found', status: 404 };
    const stub = {
      smartSearch: vi.fn(() => Promise.reject(new ApiError(problem))),
      getSmartSearchObject: vi.fn(() =>
        Promise.resolve({ attributes: [], vector: null, canFindSimilar: true }),
      ),
      // The results ask how far a reindex has come (PR 390): none runs.
      listReindex: vi.fn(() => Promise.resolve([])),
    };
    render(
      <ApiContext value={stub as unknown as ApiClient}>
        <RankedResults
          search={{ similar: 'o-1' }}
          onSearchChange={() => undefined}
          query={{ to: new Date(NOW).toISOString(), cameras: [], types: [], filter: 'f-1' }}
          view="grid"
          cameraName={(id) => id}
          mayPlay
          selectedId={null}
          onOpen={() => undefined}
          onShown={() => undefined}
        />
      </ApiContext>,
    );

    expect(await screen.findByText(/saved filter chosen is no longer available/)).toBeVisible();
    expect(screen.queryByText(/This event is no longer available/)).toBeNull();
  });

  test('a source that is gone, or on a hidden camera, is said once and can be removed', async () => {
    const { api } = await box();
    const user = renderEvents(api, '?show=detections&similar=no-such-object');

    expect(await screen.findByText(/This event is no longer available/)).toBeVisible();
    await user.click(screen.getByRole('button', { name: /^Remove / }));
    await waitFor(() => {
      expect(address().has('similar')).toBe(false);
    });
  });

  test("on a phone a new search closes the player's sheet, so its results show", async () => {
    stubViewportWidth(375);
    const { api } = await box();
    const page = (path: string) => (
      <ApiContext value={api}>
        <AsAdmin me={ADMIN_ME}>
          <LiveSocketContext value={fakeSockets().create}>
            <Events area={area} path={path} />
          </LiveSocketContext>
        </AsAdmin>
      </ApiContext>
    );
    window.location.hash = '#/events?show=detections&describe=red+jacket';
    const { rerender } = render(page('?show=detections&describe=red+jacket'));
    const user = userEvent.setup();
    const [first] = await results();
    await user.click(within(first as HTMLElement).getAllByRole('button')[0] as HTMLElement);
    const link = await screen.findByRole('link', { name: 'Find similar' });
    expect(screen.getByRole('dialog')).toBeInTheDocument();

    // As the router hands the page the link's address.
    const href = link.getAttribute('href') ?? '';
    window.location.hash = href;
    rerender(page(href.slice('#/events'.length)));

    await screen.findByRole('list', { name: 'Searching by example' });
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  test('while the module is off nothing is asked and the address keeps it', async () => {
    const { api, ranked } = await box({ off: true });
    renderEvents(api, '?show=detections&similar=ss-object-1');

    await screen.findAllByRole('heading');
    expect(ranked).toEqual([]);
    expect(screen.queryByRole('list', { name: 'Searching by example' })).toBeNull();
    expect(address().get('similar')).toBe('ss-object-1');
  });
});

describe('the address', () => {
  test('keeps the source through a round trip', () => {
    const href = eventsHref('detections', { ...LIST_AS_IS, similar: 'o-1' });
    expect(href).toBe('#/events?show=detections&similar=o-1');
    expect(parseEvents(href.slice('#/events'.length)).conditions.similar).toBe('o-1');
  });

  test('keeps All kinds only beside a source', () => {
    const href = eventsHref('detections', { ...LIST_AS_IS, similar: 'o-1', anyLabel: true });
    expect(href).toBe('#/events?show=detections&similar=o-1&anyLabel=1');
    expect(parseEvents(href.slice('#/events'.length)).conditions.anyLabel).toBe(true);
    expect(parseEvents('?anyLabel=1').conditions.anyLabel).toBeUndefined();
  });

  test('an example wins over a sentence, and an id too long is no example', () => {
    const both = parseEvents('?similar=o-1&describe=a+red+car&keep=red').conditions;
    expect(both.similar).toBe('o-1');
    expect(both.describe).toBeUndefined();
    expect(both.keep).toBeUndefined();
    expect(parseEvents(`?similar=${'a'.repeat(65)}`).conditions.similar).toBeUndefined();
  });
});

describe('the action in the details', () => {
  const object = (canFindSimilar: boolean): SmartSearchObject => ({
    attributes: [],
    vector: canFindSimilar ? { model: 'm', modelVersion: '1' } : null,
    canFindSimilar,
  });

  function draw(answer: SmartSearchObject, label = 'person') {
    const api = { getSmartSearchObject: vi.fn(() => Promise.resolve(answer)) };
    render(
      <ApiContext.Provider value={api as unknown as ApiClient}>
        <EVENT_ACTION.Action objectId="o-1" label={label} />
      </ApiContext.Provider>,
    );
    return api;
  }

  test('links to the search by this object, even with nothing read to list', async () => {
    draw(object(true));
    const link = await screen.findByRole('link', { name: 'Find similar' });
    expect(link).toHaveAttribute('href', '#/events?show=detections&similar=o-1');
  });

  test('is hidden when the object has no vector of the model in use', async () => {
    const api = draw(object(false));
    await waitFor(() => {
      expect(api.getSmartSearchObject).toHaveBeenCalled();
    });
    await Promise.resolve();
    expect(screen.queryByRole('link', { name: 'Find similar' })).toBeNull();
  });

  test('is not asked for a track the module does not describe', () => {
    const api = draw(object(true), 'animal');
    expect(api.getSmartSearchObject).not.toHaveBeenCalled();
    expect(screen.queryByRole('link', { name: 'Find similar' })).toBeNull();
  });

  test('is no part of what was read', async () => {
    const api = { getSmartSearchObject: vi.fn(() => Promise.resolve(object(true))) };
    render(
      <ApiContext.Provider value={api as unknown as ApiClient}>
        <READ.Read
          objectId="o-1"
          label="person"
          source="server_analytics"
          kind="person"
          cameraName="Gate"
          place="details"
        />
      </ApiContext.Provider>,
    );
    await waitFor(() => {
      expect(api.getSmartSearchObject).toHaveBeenCalled();
    });
    await Promise.resolve();
    expect(screen.queryByRole('link', { name: 'Find similar' })).toBeNull();
  });
});
