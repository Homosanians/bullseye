import { Activity } from 'lucide-react';
import { expect, test } from 'vitest';
import { AREAS } from '../screens/areas';
import { panelsFrom } from './modulePanels';
import { moduleAreas, type ModuleScreen } from './screens';

/*
 * The screen contribution point: a module's screen is its manifest's entry drawn by its own folder,
 * at a route of its own. Fake modules, demo and other, live in this test only.
 */

const Screen = () => null;
const drawn = (id: string): ModuleScreen => ({ label: id, icon: Activity, screen: Screen });

const manifest = (id: string, screens: { id: string; route: string; menu: string }[]) => ({
  [`./${id}/manifest.json`]: { default: { id, screens } },
});

test("a module's screen takes no route that is taken: a core area's, an old address's or an earlier module's", () => {
  const manifests = {
    ...manifest('demo', [
      { id: 'own', route: '/demo', menu: 'main' },
      { id: 'live', route: '/live', menu: 'main' },
      { id: 'rules', route: '/rules', menu: 'main' },
    ]),
    ...manifest('other', [
      { id: 'clash', route: '/demo', menu: 'main' },
      { id: 'mine', route: '/other', menu: 'footer' },
    ]),
  };
  const screens = {
    './demo/screens.ts': {
      SCREENS: { own: drawn('own'), live: drawn('live'), rules: drawn('rules') },
    },
    './other/screens.ts': { SCREENS: { clash: drawn('clash'), mine: drawn('mine') } },
  };

  const areas = moduleAreas(manifests, screens, new Set(['live', 'rules']));

  expect(areas.map((area) => [area.id, area.module, area.label, area.group])).toEqual([
    ['demo', 'demo', 'own', 'main'],
    ['other', 'other', 'mine', 'footer'],
  ]);
});

test('a listed screen its folder does not draw is no area, and a folder draws only its own', () => {
  const areas = moduleAreas(manifest('demo', [{ id: 'own', route: '/demo', menu: 'main' }]), {
    './other/screens.ts': { SCREENS: { own: drawn('own') } },
  });
  expect(areas).toEqual([]);
});

test('every area, core or module, has an address of its own', () => {
  const ids = AREAS.map((area) => area.id);
  expect(new Set(ids).size).toBe(ids.length);
  expect(ids).toContain('plates');
});

test("a module's panel is its folder's modulePanel.tsx, found by the folder's name", () => {
  const Panel = () => null;
  const panels = panelsFrom({
    './demo/modulePanel.tsx': { ModulePanel: Panel },
    './other/modulePanel.tsx': {},
    './deep/inner/modulePanel.tsx': { ModulePanel: Panel },
  });
  expect(Object.keys(panels)).toEqual(['demo']);
  expect(panels.demo).toBe(Panel);
});
