import { cleanup, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { AREAS, type Area } from '../screens/areas';
import { Events } from '../screens/events/Events';
import { ADMIN_ME, AsAdmin } from '../test/asAdmin';
import { stubViewportWidth } from '../test/viewport';
import { LiveSocketContext } from '../video/context';
import { fakeSockets } from '../video/fakes';

/*
 * Each field of the modules' part of a search is asked only while the module that owns it is on
 * (`SearchFilterSpec.fields`): a plate's text by plates, a sentence by Smart search. One module off
 * never drops, nor sends, the other's.
 */

vi.setConfig({ testTimeout: 30_000 });

const NOW = Date.parse('2026-11-15T12:00:00Z');
const area = AREAS.find((one) => one.id === 'events') as Area;
const PATH = `?show=all&text=A12&describe=${encodeURIComponent('red jacket')}`;

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  stubViewportWidth(1600);
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
  vi.unstubAllGlobals();
  window.location.hash = '';
});

async function open({ plates, smartSearch }: { plates: boolean; smartSearch: boolean }) {
  const mock = createMockControlPlane(NOW, { modelsFor: ['smart_search'] });
  const searched: URL[] = [];
  const ranked: string[] = [];
  const fetch: Fetch = async (input, init) => {
    const url = new URL(input, 'https://box.example');
    if (url.pathname.endsWith('/search/events')) searched.push(url);
    if (url.pathname.endsWith('/smart-search/search'))
      ranked.push(typeof init?.body === 'string' ? init.body : '');
    return mock.fetch(input, init);
  };
  const api = createApiClient({ fetch });
  await api.updateSettings({
    values: { 'analysis.plates': plates, 'analysis.smart_search': smartSearch },
  });
  window.location.hash = `#/events${PATH}`;
  render(
    <ApiContext value={api}>
      <AsAdmin me={ADMIN_ME}>
        <LiveSocketContext value={fakeSockets().create}>
          <Events area={area} path={PATH} />
        </LiveSocketContext>
      </AsAdmin>
    </ApiContext>,
  );
  return { searched, ranked };
}

const address = () => new URLSearchParams(window.location.hash.split('?')[1]);

test('plates on and Smart search off: the plate is asked, the sentence is not, and both stay in the address', async () => {
  const { searched, ranked } = await open({ plates: true, smartSearch: false });
  await waitFor(() => {
    expect(searched.some((url) => url.searchParams.get('text') === 'A12')).toBe(true);
  });
  expect(ranked).toEqual([]);
  expect(address().get('describe')).toBe('red jacket');
});

test('plates off and Smart search on: the sentence is ranked, the plate is not asked', async () => {
  const { searched, ranked } = await open({ plates: false, smartSearch: true });
  await waitFor(() => {
    expect(ranked.some((body) => body.includes('"text":"red jacket"'))).toBe(true);
  });
  expect(searched.every((url) => url.searchParams.get('text') === null)).toBe(true);
  expect(address().get('text')).toBe('A12');
});

test('both on: the sentence takes the results, ranked', async () => {
  const { ranked } = await open({ plates: true, smartSearch: true });
  await waitFor(() => {
    expect(ranked.some((body) => body.includes('"text":"red jacket"'))).toBe(true);
  });
});

test('both off: neither is asked, and the address keeps both', async () => {
  const { searched, ranked } = await open({ plates: false, smartSearch: false });
  // The list as it is: the feed's results, newest first.
  expect(await screen.findByText(/^[\d,]+\+? results?$/)).toBeInTheDocument();
  expect(searched.every((url) => url.searchParams.get('text') === null)).toBe(true);
  expect(ranked).toEqual([]);
  expect(address().get('text')).toBe('A12');
  expect(address().get('describe')).toBe('red jacket');
});
