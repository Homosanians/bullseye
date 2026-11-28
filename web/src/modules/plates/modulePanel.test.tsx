import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import i18next from 'i18next';
import { afterEach, expect, test } from 'vitest';
import { createApiClient, type ApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { ModuleInfo } from '../../api/types';
import { AsAdmin } from '../../test/asAdmin';
import { modulePanelOf } from '../modulePanels';
import { ModulePanel } from './modulePanel';

/*
 * Plates precision, Task 5: the Licence plates tab's "On-screen text" panel (Settings ›
 * Intelligence), against the mock, whose Dune has two learned places and whose Gate has a
 * spot a real plate blocked. Only learned places are listed, by camera, each with Forget.
 */

const NOW = Date.now();

afterEach(() => {
  cleanup();
});

/** The mock with plates on; `hold` keeps a Forget waiting until it is let go. */
async function box(options: { empty?: boolean; hold?: Promise<void> } = {}) {
  const mock = createMockControlPlane(NOW);
  const fetch: Fetch = async (input, init) => {
    const method = init?.method ?? 'GET';
    const url = String(input);
    if (options.empty && method === 'GET' && url.includes('plates/static-places')) {
      return Response.json({ items: [] });
    }
    if (options.hold && method === 'DELETE' && url.includes('plates/static-places/')) {
      await options.hold;
    }
    return mock.fetch(input, init);
  };
  const api = createApiClient({ fetch });
  await api.updateSettings({ values: { 'analysis.plates': true } });
  const plates = (await api.listModules()).find((one) => one.id === 'plates');
  if (!plates) throw new Error('the mock has no plates module');
  return { api, plates };
}

function renderPanel(api: ApiClient, module: ModuleInfo) {
  const user = userEvent.setup();
  const view = render(
    <ApiContext value={api}>
      <AsAdmin>
        <ModulePanel module={module} />
      </AsAdmin>
    </ApiContext>,
  );
  return { user, view };
}

const forgetButtons = () => screen.queryAllByRole('button', { name: /^Forget/ });

test('the plates folder gives the module tab its panel through the core hook', () => {
  expect(modulePanelOf('plates')).toBe(ModulePanel);
  expect(modulePanelOf('faces')).toBeNull();
});

test('The_plates_tab_lists_places_by_camera_with_Forget', async () => {
  const { api, plates } = await box();
  renderPanel(api, plates);

  expect(
    await screen.findByText('Ignored as on-screen text: 2 places, Dune'),
  ).toBeInTheDocument();
  expect(forgetButtons()).toHaveLength(2);
  // Each place says where it is in words.
  expect(screen.getByText('Top right, about 20% wide')).toBeInTheDocument();
  expect(screen.getByText('Bottom left, about 12% wide')).toBeInTheDocument();
  // The spot a real plate blocked on Gate is no learned place.
  expect(screen.queryByText(/Gate/)).toBeNull();
});

test('Forget_shows_a_busy_button_then_drops_the_row', async () => {
  let release = () => undefined as void;
  const hold = new Promise<void>((resolve) => {
    release = resolve;
  });
  const { api, plates } = await box({ hold });
  const { user } = renderPanel(api, plates);
  await screen.findByText('Ignored as on-screen text: 2 places, Dune');
  const [first] = forgetButtons();
  if (!first) throw new Error('no Forget button');

  await user.click(first);

  await waitFor(() => {
    expect(first).toHaveAttribute('aria-busy', 'true');
  });
  expect(first).toBeDisabled();
  // Busy on the button only: no status text beside it.
  expect(screen.queryByText(/Forgetting|Forgot/)).toBeNull();

  release();

  expect(
    await screen.findByText('Ignored as on-screen text: 1 place, Dune'),
  ).toBeInTheDocument();
  expect(forgetButtons()).toHaveLength(1);
  expect(screen.queryByText('Top right, about 20% wide')).toBeNull();
  expect((await api.listStaticPlaces()).filter((one) => one.state === 'learned')).toHaveLength(1);
});

test('No_places_draws_nothing', async () => {
  const { api, plates } = await box({ empty: true });
  const { view } = renderPanel(api, plates);
  // Let the read settle, then nothing is drawn.
  await waitFor(async () => {
    expect(await api.listStaticPlaces()).toEqual([]);
  });
  await new Promise((resolve) => setTimeout(resolve, 0));
  expect(view.container).toBeEmptyDOMElement();
});

test('No text holds a middle dot or "the box"', async () => {
  const { api, plates } = await box();
  const { view } = renderPanel(api, plates);
  const group = (await screen.findByText('Ignored as on-screen text: 2 places, Dune')).closest(
    'section',
  ) as HTMLElement;
  expect(within(group).getAllByRole('button', { name: /^Forget/ })).toHaveLength(2);
  const words = JSON.stringify(i18next.getResource('en', 'core', 'plates.staticPlaces'));
  expect(words.length).toBeGreaterThan(10);
  for (const text of [view.container.textContent ?? '', words]) {
    expect(text).not.toContain('·');
    expect(text.toLowerCase()).not.toContain('the box');
  }
});
