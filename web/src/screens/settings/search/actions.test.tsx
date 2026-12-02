import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { beforeEach, describe, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../../api/client';
import { ApiContext } from '../../../api/context';
import { createMockControlPlane } from '../../../api/mock';
import { AsAdmin } from '../../../test/asAdmin';
import { Settings } from '../../Settings';
import { matchActions } from './actions';
import { parseQuery } from './match';

const found = (text: string) => matchActions(parseQuery(text)).map((action) => action.label);

describe('the camera settings the search leads to', () => {
  test.each([
    ['streams', 'Streams'],
    ['resolution', 'Resolution'],
    ['frame rate', 'Frame rate'],
    ['fps', 'Frame rate'],
    ['bitrate', 'Bitrate'],
    ['keyframe interval', 'Keyframe interval'],
    ['gop', 'Keyframe interval'],
    ['codec', 'Streams'],
  ])('"%s" finds %s', (text, label) => {
    expect(found(text)).toContain(label);
  });

  test('words of the global settings find none of them', () => {
    expect(found('disk')).toEqual([]);
    expect(found('retention')).toEqual([]);
    expect(found('')).toEqual([]);
  });

  test('every word has to match', () => {
    expect(found('frame rate bitrate')).toEqual([]);
  });
});

describe('what follows one person: the search leads to Preferences', () => {
  const where = (text: string) =>
    matchActions(parseQuery(text)).map(
      (action) => `${action.place ?? 'Cameras'} › ${action.label}`,
    );

  test.each([
    ['theme', 'Preferences › Theme'],
    ['dark', 'Preferences › Theme'],
    ['microphone', 'Preferences › Talk'],
  ])('"%s" lands on %s', (text, place) => {
    expect(where(text)).toContain(place);
    expect(
      matchActions(parseQuery(text)).find((action) => action.label === place.split(' › ')[1])?.href,
    ).toBe('#/preferences');
  });
});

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
  window.location.hash = '#/settings/general';
});

test('a search for a stream setting lists it, and choosing it opens the cameras page', async () => {
  const user = userEvent.setup();
  render(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane().fetch })}>
      <Routed />
    </ApiContext>,
  );
  await screen.findByRole('form', { name: 'General' });

  await user.type(screen.getByRole('searchbox', { name: 'Search settings' }), 'frame rate');
  const list = await screen.findByRole('list', { name: 'Other settings found' });
  await user.click(within(list).getByRole('link', { name: /Cameras › Frame rate/ }));

  expect(window.location.hash).toBe('#/settings/cameras');
});

/*
 * A module's hits (module settings tabs, Task 4): its tab is the card, and opening a hit lands on
 * the tab with the row focused. The Save bar's refusal links lead to the same tab and row.
 */
describe("a module's hits open its tab at the row", () => {
  /** The settings with plates on; `answerWrite` may answer a write instead of the mock. */
  async function renderPlates(
    answerWrite?: (method: string, input: string) => Response | undefined,
  ) {
    const box = createMockControlPlane(Date.now());
    await createApiClient({ fetch: box.fetch }).updateSettings({
      values: { 'analysis.plates': true },
    });
    const fetch: Fetch = async (input, init) => {
      const method = init?.method ?? 'GET';
      const own = method === 'GET' ? undefined : answerWrite?.(method, input);
      return own ?? box.fetch(input, init);
    };
    const api = createApiClient({ fetch });
    render(
      <ApiContext value={api}>
        <AsAdmin>
          <Routed />
        </AsAdmin>
      </ApiContext>,
    );
  }

  const platesRow = () => document.querySelector('[data-setting-row="plates.min_height"]');

  async function openHit(user: ReturnType<typeof userEvent.setup>, text: string) {
    await screen.findByRole('form', { name: 'General' });
    await user.type(screen.getByRole('searchbox', { name: 'Search settings' }), text);
    const list = await screen.findByRole('list', { name: 'Settings found' });
    const link = await within(list).findByRole('link', { name: 'Intelligence › Licence plates' });
    expect(link).toHaveAttribute('href', '#/settings/intelligence/plates');
    await user.click(link);
    expect(window.location.hash).toBe('#/settings/intelligence/plates');
    return screen.findByRole('tabpanel', { name: 'Licence plates' });
  }

  /** The switch's row, as drawn now. */
  const switchRow = () =>
    screen.queryByRole('switch', { name: 'Licence plates' })?.closest('[data-setting-row]') ?? null;

  /**
   * The focus is in `row` and stays there once the tab has settled (every camera's layer read, the
   * switch enabled): a focus lost to the tab drawn anew fails here.
   */
  async function focusStaysIn(row: () => Element | null) {
    await waitFor(() => {
      expect(row()).toContainElement(document.activeElement as HTMLElement);
    });
    await waitFor(() => {
      expect(screen.getByRole('switch', { name: 'Licence plates' })).toBeEnabled();
    });
    expect(row()).toContainElement(document.activeElement as HTMLElement);
  }

  test('opening a hit focuses the row', async () => {
    const user = userEvent.setup();
    await renderPlates();
    await openHit(user, 'plate height');
    await focusStaysIn(platesRow);
  });

  test("the switch's hit lands on the switch", async () => {
    const user = userEvent.setup();
    await renderPlates();
    await openHit(user, 'licence plates module');
    await focusStaysIn(switchRow);
  });

  test('a Save bar refusal links to the tab and row', async () => {
    const user = userEvent.setup();
    window.location.hash = '#/settings/intelligence/plates';
    await renderPlates((method, input) =>
      method === 'PATCH' && /settings$/.test(input)
        ? Response.json(
            {
              type: 'urn:bullseye:problem:validation',
              title: 'No',
              status: 422,
              errors: [{ path: 'plates.min_height', message: 'Too small for this server.' }],
            },
            { status: 422 },
          )
        : undefined,
    );
    const panel = await screen.findByRole('tabpanel', { name: 'Licence plates' });
    const height = await within(panel).findByRole('spinbutton', { name: 'Minimum plate height' });
    await user.clear(height);
    await user.type(height, '30');
    await user.click(
      within(await screen.findByRole('tablist', { name: 'Intelligence' })).getByRole('tab', {
        name: 'Detection',
      }),
    );
    await user.click(await screen.findByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Refused on another page:')).toBeInTheDocument();
    const link = screen.getByRole('link', {
      name: 'Minimum plate height, in Intelligence › Licence plates',
    });
    expect(link).toHaveAttribute('href', '#/settings/intelligence/plates');
    await user.click(link);
    await screen.findByRole('tabpanel', { name: 'Licence plates' });
    await focusStaysIn(platesRow);
  });
});
