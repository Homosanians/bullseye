import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test } from 'vitest';
import { PLATES_MODULE } from '../api/mockPhase1f';
import type { ModuleInfo } from '../api/types';
import {
  cameraContributedPaths,
  contributedPaths,
  contributedPlaces,
  contributionsAt,
  filterConditionsOn,
  sectionContributedPaths,
} from './contributions';
import { fieldOf, specsByModule } from './fieldSpecs';
import { moduleSearch } from './search';
import { SETTINGS_TARGETS } from './targets';

/*
 * The settings contribution point is additive: modules contribute side by side without breaking
 * Bullseye or each other. A fake second module, demo, lives in this test only, beside plates.
 */

const plates = (on: boolean): ModuleInfo => ({
  ...PLATES_MODULE,
  on,
  onCameras: [],
  state: on ? 'on' : 'off',
});

const demo = (order: number, on = true): ModuleInfo => ({
  ...PLATES_MODULE,
  id: 'demo',
  name: 'Demo',
  switch: 'analysis.demo',
  settings: ['analysis.demo', 'demo.level', 'demo.worker'],
  screens: [],
  searchFilters: [],
  eventKinds: [],
  apiPrefix: '/api/v1/demo',
  contributes: {
    settings: [
      { target: 'intelligence', title: 'Demo', order, rows: ['demo.level'] },
      { target: 'modules', title: 'Worker', order: 100, rows: ['demo.worker'] },
    ],
  },
  tables: [],
  on,
  onCameras: [],
  state: on ? 'on' : 'off',
});

test('two modules at one target sit side by side, by order and then by module id', () => {
  const before = contributionsAt([plates(true), demo(50)], 'intelligence');
  const tie = contributionsAt([plates(true), demo(100)], 'intelligence');
  const after = contributionsAt([demo(200), plates(true)], 'intelligence');

  expect(before.map((entry) => entry.module.id)).toEqual(['demo', 'plates']);
  expect(tie.map((entry) => entry.module.id)).toEqual(['demo', 'plates']);
  expect(after.map((entry) => entry.module.id)).toEqual(['plates', 'demo']);
  expect(after.map((entry) => entry.contribution.title)).toEqual(['Licence plates', 'Demo']);
});

test('a module that is off contributes nothing, and its rows join no page', () => {
  expect(contributionsAt([plates(false), demo(50, false)], 'intelligence')).toEqual([]);
  expect(sectionContributedPaths([plates(false)], 'intelligence')).toEqual([]);
  expect(cameraContributedPaths([plates(false)])).toEqual([]);
});

test('the list_match and text_match conditions are offered only while plates are on', () => {
  expect(filterConditionsOn([plates(true), demo(50)])).toEqual(['list_match', 'text_match']);
  expect(filterConditionsOn([plates(false), demo(50)])).toEqual([]);
});

test("a page's paths are its own plus what each module that is on contributes, and only rows a spec draws", () => {
  // Demo has no folder of its own here, so no field spec: its rows are not drawn, and not owned.
  expect(sectionContributedPaths([plates(true), demo(50)], 'intelligence')).toEqual([
    'plates.min_confidence',
    'plates.min_height',
    'plates.formats',
    'plates.own_formats',
  ]);
  expect(cameraContributedPaths([plates(true)])).toEqual([
    'analysis.plates',
    'plates.min_confidence',
    'plates.min_height',
    'plates.formats',
  ]);
  expect(contributedPaths([plates(true), demo(50)], ['modules'])).toEqual([]);
});

test('removing demo leaves no trace in any target, path, place or search entry', () => {
  const without = [plates(true)];
  for (const target of SETTINGS_TARGETS) {
    expect(contributionsAt(without, target.id).some((entry) => entry.module.id === 'demo')).toBe(
      false,
    );
  }
  const search = moduleSearch(without);
  expect(search.cards.some((card) => card.module === 'demo')).toBe(false);
  expect(search.entries.some((entry) => entry.key.startsWith('demo.'))).toBe(false);
  expect(Object.keys(contributedPlaces(without)).some((path) => path.startsWith('demo.'))).toBe(
    false,
  );
});

test("a contributed row's place is where its manifest puts it, so a move moves the link too", () => {
  expect(contributedPlaces([plates(true)])['plates.min_height']).toEqual({
    label: 'Minimum plate height',
    where: 'Intelligence › Licence plates',
    section: 'intelligence',
  });
  const moved: ModuleInfo = {
    ...plates(true),
    contributes: {
      settings: [
        {
          target: 'intelligence.detection',
          title: 'Licence plates',
          order: 100,
          rows: ['plates.min_height'],
        },
      ],
    },
  };
  expect(contributedPlaces([moved])['plates.min_height']?.where).toBe('Intelligence › Detection');
  expect(moduleSearch([moved]).entries).toContainEqual(
    expect.objectContaining({ key: 'plates.min_height', card: 'intelligence.detection' }),
  );
});

test("a module's field specs are its own: another module's folder cannot describe or replace its rows", () => {
  expect(fieldOf('plates', 'plates.min_confidence')).toMatchObject({
    control: 'number',
    min: 50,
    max: 99,
  });
  // The plate formats are an ordered preference (their choices: the plates module's own test).
  expect(fieldOf('plates', 'plates.own_formats')).toMatchObject({ control: 'custom' });
  expect(fieldOf('plates', 'plates.formats')).toMatchObject({ control: 'ranked' });
  expect(fieldOf('plates', 'detection.model')).toBeUndefined();
  const specs = specsByModule({
    './plates/fields.ts': {
      FIELDS: { 'plates.min_height': { control: 'onoff', label: 'Plates', keywords: [] } },
    },
    './demo/fields.ts': {
      FIELDS: { 'plates.min_height': { control: 'onoff', label: 'Hijacked', keywords: [] } },
    },
  });
  expect(specs.get('plates')?.['plates.min_height']?.label).toBe('Plates');
  expect(specs.get('demo')?.['plates.min_height']?.label).toBe('Hijacked');
  // Demo's spec draws nothing of plates: plates' rows are looked up in plates' folder.
  expect(fieldOf('demo', 'plates.min_height')).toBeUndefined();
});

/** Every source file under a folder. */
function sources(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) return sources(path);
    return /\.tsx?$/.test(name) && !/\.test\.tsx?$/.test(name) ? [path] : [];
  });
}

test('a slot is drawn at every target of the shared list, and at no other', () => {
  const mounted = new Set(
    sources(join(__dirname, '..')).flatMap((file) =>
      Array.from(readFileSync(file, 'utf8').matchAll(/<ModuleSettings\s+target="([^"]+)"/g)).map(
        (match) => match[1],
      ),
    ),
  );
  expect([...mounted].sort()).toEqual(SETTINGS_TARGETS.map((target) => target.id).sort());
});
