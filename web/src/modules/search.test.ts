import { expect, test } from 'vitest';
import { PLATES_MODULE } from '../api/mockPhase1f';
import type { ModuleInfo } from '../api/types';
import { searchCardOf } from '../screens/settings/search/catalog';
import { moduleCardId, moduleSearch } from './search';

/*
 * What the settings search finds of a module (module settings tabs, Task 4): its tab is one card,
 * `module:<id>`, holding its switch and every global row it draws there.
 */

const platesOn: ModuleInfo = { ...PLATES_MODULE, on: true, onCameras: [], state: 'on' };

test("a module's rows are hits of its tab card", () => {
  const { cards, entries } = moduleSearch([platesOn]);
  expect(entries).toContainEqual(
    expect.objectContaining({ key: 'plates.min_height', card: 'module:plates' }),
  );
  expect(cards.filter((card) => card.module === 'plates')).toEqual([
    {
      id: 'module:plates',
      page: ['Intelligence', 'Licence plates'],
      title: null,
      href: '#/settings/intelligence/plates',
      module: 'plates',
      target: 'module',
    },
  ]);
  expect(searchCardOf('module:plates', [platesOn])).toMatchObject({
    page: ['Intelligence', 'Licence plates'],
    href: '#/settings/intelligence/plates',
  });
});

test('the switch is a hit of the same card', () => {
  expect(moduleSearch([platesOn]).entries).toContainEqual(
    expect.objectContaining({
      key: 'analysis.plates',
      card: 'module:plates',
      label: 'Licence plates',
    }),
  );
});

test("a module that is off keeps its switch's hit, not its rows", () => {
  const off: ModuleInfo = { ...platesOn, on: false, state: 'off' };
  const keys = moduleSearch([off]).entries.map((entry) => entry.key);
  expect(keys).toEqual(['analysis.plates']);
});

test("the tab card's id before the move, `module:<id>:module`, still names the same card", () => {
  expect(moduleCardId('plates')).toBe('module:plates');
  expect(searchCardOf('module:plates:module', [platesOn])).toMatchObject({
    id: 'module:plates',
    href: '#/settings/intelligence/plates',
  });
});
