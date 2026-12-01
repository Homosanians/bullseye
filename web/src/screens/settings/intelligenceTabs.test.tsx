import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import {
  DETECTION_MODULE,
  FACES_MODULE,
  PLATES_MODULE,
  SMART_SEARCH_MODULE,
} from '../../api/mockPhase1f';
import type { ModuleInfo } from '../../api/types';
import { Tabs } from '../../components/Tabs';
import { AsAdmin } from '../../test/asAdmin';
import { Settings } from '../Settings';
import { intelligenceTabHref, intelligenceTabs } from './intelligenceTabs';

/*
 * Settings › Intelligence's section tabs (module settings tabs, Task 1): Detection, Background analysis
 * and Models, then one tab per module, as Storage & Retention has its tabs.
 */

const on = (module: Omit<ModuleInfo, 'on' | 'onCameras' | 'state'>, isOn = true): ModuleInfo => ({
  ...module,
  on: isOn,
  onCameras: [],
  state: isOn ? 'on' : 'off',
});

const MODULES: readonly ModuleInfo[] = [
  on(PLATES_MODULE),
  on(FACES_MODULE, false),
  on(SMART_SEARCH_MODULE, false),
  on(DETECTION_MODULE),
];

const values = (tabs: { value: string }[]) => tabs.map((tab) => tab.value);

test('lists core tabs then modules', () => {
  const tabs = intelligenceTabs(MODULES, { admin: true });
  expect(tabs.map((tab) => tab.label)).toEqual([
    'Detection',
    'Background analysis',
    'Models',
    'Licence plates',
    'Face recognition',
    'Smart search',
  ]);
  expect(values(tabs)).toEqual([
    'detection',
    'budget',
    'models',
    'plates',
    'faces',
    'smart_search',
  ]);
  // The detection module is the Detection tab, never a module tab of its own.
  expect(tabs.filter((tab) => tab.module === 'detection')).toEqual([]);
  expect(tabs.find((tab) => tab.value === 'plates')?.module).toBe('plates');
  expect(intelligenceTabHref('plates')).toBe('#/settings/intelligence/plates');
});

test('keeps Detection when detection is reported off: it is where detection is switched back on', () => {
  const off = MODULES.map((module) =>
    module.id === 'detection' ? { ...module, on: false, state: 'off' as const } : module,
  );
  const tabs = intelligenceTabs(off, { admin: true });
  expect(values(tabs)[0]).toBe('detection');
  expect(values(tabs).filter((value) => value === 'detection')).toHaveLength(1);
});

test('hides Background analysis for a non-admin or with no tier2 module on', () => {
  expect(values(intelligenceTabs(MODULES, { admin: false }))).not.toContain('budget');
  const allOff = MODULES.map((module) =>
    module.id === 'detection' ? module : { ...module, on: false, state: 'off' as const },
  );
  expect(values(intelligenceTabs(allOff, { admin: true }))).toEqual([
    'detection',
    'models',
    'plates',
    'faces',
    'smart_search',
  ]);
});

test('the chosen tab is scrolled into view in its own track', () => {
  const tabs = intelligenceTabs(MODULES, { admin: true });
  // A 320 px track of 120 px tabs: Smart search, the sixth, ends at 720 px.
  const rect = (left: number, width: number) =>
    ({ left, right: left + width, top: 0, bottom: 40, width, height: 40 }) as DOMRect;
  const measure = vi
    .spyOn(HTMLElement.prototype, 'getBoundingClientRect')
    .mockImplementation(function (this: HTMLElement) {
      if (this.getAttribute('role') === 'tablist') return rect(0, 320);
      const index = tabs.findIndex((tab) => this.id.endsWith(`-tab-${tab.value}`));
      return rect(index * 120 - (this.parentElement?.scrollLeft ?? 0), 120);
    });
  try {
    const { rerender } = render(
      <Tabs label="Intelligence" idBase="t" tabs={tabs} value="smart_search" onChange={() => {}} />,
    );
    const track = screen.getByRole('tablist');
    expect(track.scrollLeft).toBe(400);
    rerender(
      <Tabs label="Intelligence" idBase="t" tabs={tabs} value="detection" onChange={() => {}} />,
    );
    expect(track.scrollLeft).toBe(0);
  } finally {
    measure.mockRestore();
  }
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

const route = (input: string) => input.replace(/^api\/v1\//, '');

/** The page on the mock; every write is kept, and `answerWrite` may answer one instead. */
function renderPage(answerWrite?: (target: string) => Response | undefined) {
  const box = createMockControlPlane(Date.now());
  const writes: string[] = [];
  const fetch: Fetch = async (input, init) => {
    const method = init?.method ?? 'GET';
    if (method !== 'GET') {
      writes.push(`${method} ${route(input)} ${typeof init?.body === 'string' ? init.body : ''}`);
      const own = answerWrite?.(`${method} ${route(input)}`);
      if (own) return own;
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
  return { writes };
}

/** Frames a second on the Detection tab's card, set to `value`. */
async function editRate(user: ReturnType<typeof userEvent.setup>, value: string) {
  const panel = await screen.findByRole('tabpanel', { name: 'Detection' });
  const card = await within(panel).findByRole('region', { name: 'Detection' });
  const rate = await within(card).findByRole('spinbutton', { name: 'Frames a second, at most' });
  await user.clear(rate);
  await user.type(rate, value);
  expect(await screen.findByText('1 unsaved change')).toBeInTheDocument();
}

async function openTab(user: ReturnType<typeof userEvent.setup>, name: string) {
  await user.click(within(await tabs()).getByRole('tab', { name }));
  return screen.findByRole('tabpanel', { name });
}

const tabs = () => screen.findByRole('tablist', { name: 'Intelligence' });

beforeEach(() => {
  window.location.hash = '#/settings/intelligence';
});

test('opens the first tab', async () => {
  renderPage();
  const list = await tabs();
  expect(await within(list).findByRole('tab', { name: 'Detection' })).toHaveAttribute(
    'aria-selected',
    'true',
  );
  const panel = await screen.findByRole('tabpanel', { name: 'Detection' });
  expect(await within(panel).findByRole('region', { name: 'Detection' })).toBeInTheDocument();
  // The model library is the Models tab's.
  expect(within(panel).queryByRole('region', { name: 'Models' })).toBeNull();
});

test('opens the tab its address names', async () => {
  window.location.hash = '#/settings/intelligence/models';
  renderPage();
  const panel = await screen.findByRole('tabpanel', { name: 'Models' });
  expect(await within(panel).findByRole('region', { name: 'Models' })).toBeInTheDocument();
  expect(within(panel).queryByRole('region', { name: 'Detection' })).toBeNull();
});

test('keeps a draft across tabs', async () => {
  const user = userEvent.setup();
  renderPage();
  const panel = await screen.findByRole('tabpanel', { name: 'Detection' });
  const card = await within(panel).findByRole('region', { name: 'Detection' });
  const rate = await within(card).findByRole('spinbutton', { name: 'Frames a second, at most' });
  await user.clear(rate);
  await user.type(rate, '3');
  expect(await screen.findByText('1 unsaved change')).toBeInTheDocument();
  await user.click(within(await tabs()).getByRole('tab', { name: 'Models' }));
  await waitFor(() => {
    expect(window.location.hash).toBe('#/settings/intelligence/models');
  });
  await screen.findByRole('tabpanel', { name: 'Models' });
  expect(screen.getByText('1 unsaved change')).toBeInTheDocument();
  await user.click(within(await tabs()).getByRole('tab', { name: 'Detection' }));
  const back = await screen.findByRole('tabpanel', { name: 'Detection' });
  expect(
    await within(back).findByRole('spinbutton', { name: 'Frames a second, at most' }),
  ).toHaveValue(3);
});

test('an unknown tab opens the first', async () => {
  window.location.hash = '#/settings/intelligence/nothing-here';
  renderPage();
  const list = await tabs();
  expect(within(list).getByRole('tab', { name: 'Detection' })).toHaveAttribute(
    'aria-selected',
    'true',
  );
  const panel = await screen.findByRole('tabpanel', { name: 'Detection' });
  expect(await within(panel).findByRole('region', { name: 'Detection' })).toBeInTheDocument();
});

test('saving from another tab writes the draft', async () => {
  const user = userEvent.setup();
  const { writes } = renderPage();
  await editRate(user, '3');
  await openTab(user, 'Models');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(writes.some((write) => write.startsWith('PATCH settings'))).toBe(true);
  });
  expect(writes.find((write) => write.startsWith('PATCH settings'))).toContain(
    '"detection.rate_fps":3',
  );
  await waitFor(() => {
    expect(screen.queryByText(/unsaved change/)).toBeNull();
  });
});

test("a refusal of another tab's row links to that tab and its row", async () => {
  const user = userEvent.setup();
  renderPage((target) =>
    target.startsWith('PATCH settings')
      ? Response.json(
          {
            type: 'urn:bullseye:problem:validation',
            title: 'No',
            status: 422,
            errors: [{ path: 'detection.rate_fps', message: 'Too fast for this server.' }],
          },
          { status: 422 },
        )
      : undefined,
  );
  await editRate(user, '3');
  await openTab(user, 'Models');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(await screen.findByText('Refused on another page:')).toBeInTheDocument();
  const link = screen.getByRole('link', { name: 'Frames a second, at most, in Intelligence' });
  expect(link).toHaveAttribute('href', '#/settings/intelligence/detection');
  await user.click(link);
  const panel = await screen.findByRole('tabpanel', { name: 'Detection' });
  const row = await waitFor(() => {
    const drawn = panel.querySelector('[data-setting-path="detection.rate_fps"]');
    if (!drawn) throw new Error('no row');
    return drawn;
  });
  expect(within(row as HTMLElement).getByText('Too fast for this server.')).toBeInTheDocument();
  await waitFor(() => {
    expect(row).toContainElement(document.activeElement as HTMLElement);
  });
});

test('a camera table draft survives a tab switch', async () => {
  const user = userEvent.setup();
  renderPage();
  const table = await screen.findByRole('table', { name: 'Cameras' });
  const toggle = await within(table).findByRole('switch', { name: 'Detection on Gate' });
  const was = toggle.getAttribute('aria-checked');
  await user.click(toggle);
  expect(await screen.findByText('1 unsaved change')).toBeInTheDocument();
  await openTab(user, 'Models');
  expect(screen.getByText('1 unsaved change')).toBeInTheDocument();
  await openTab(user, 'Detection');
  const again = await within(await screen.findByRole('table', { name: 'Cameras' })).findByRole(
    'switch',
    { name: 'Detection on Gate' },
  );
  expect(again.getAttribute('aria-checked')).not.toBe(was);
  expect(screen.getByText('1 unsaved change')).toBeInTheDocument();
});

test('a search hit opens its tab at the row', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings/intelligence/models';
  renderPage();
  await screen.findByRole('tabpanel', { name: 'Models' });
  const field = screen.getByRole('searchbox', { name: 'Search settings' });
  await user.type(field, 'frames a second at most');
  await screen.findByText('Search results');
  await user.keyboard('{Enter}');
  await waitFor(() => {
    expect(window.location.hash).toBe('#/settings/intelligence/detection');
  });
  const panel = await screen.findByRole('tabpanel', { name: 'Detection' });
  await waitFor(() => {
    expect(panel.querySelector('[data-setting-path="detection.rate_fps"]')).toContainElement(
      document.activeElement as HTMLElement,
    );
  });
});
