import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../../api/client';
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
 * Settings › Intelligence's section tabs (module settings tabs, Task 1): Detection, Analysis budget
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
  const tabs = intelligenceTabs(MODULES, { detecting: true, admin: true });
  expect(tabs.map((tab) => tab.label)).toEqual([
    'Detection',
    'Analysis budget',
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

test('hides Detection when detection is reported off', () => {
  const tabs = intelligenceTabs(MODULES, { detecting: false, admin: true });
  expect(values(tabs)).not.toContain('detection');
  expect(values(tabs)[0]).toBe('budget');
});

test('hides Analysis budget for a non-admin or with no tier2 module on', () => {
  expect(values(intelligenceTabs(MODULES, { detecting: true, admin: false }))).not.toContain(
    'budget',
  );
  const allOff = MODULES.map((module) =>
    module.id === 'detection' ? module : { ...module, on: false, state: 'off' as const },
  );
  expect(values(intelligenceTabs(allOff, { detecting: true, admin: true }))).toEqual([
    'detection',
    'models',
    'plates',
    'faces',
    'smart_search',
  ]);
});

test('the chosen tab is scrolled into view in its own track', () => {
  const tabs = intelligenceTabs(MODULES, { detecting: true, admin: true });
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

function renderPage() {
  const box = createMockControlPlane(Date.now());
  render(
    <ApiContext value={createApiClient({ fetch: box.fetch })}>
      <AsAdmin>
        <Routed />
      </AsAdmin>
    </ApiContext>,
  );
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
