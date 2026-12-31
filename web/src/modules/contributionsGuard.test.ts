import { expect, test } from 'vitest';
import { moduleFromManifest } from '../api/mockPhase1f';
import type { ModuleInfo } from '../api/types';
import { conditionsOn } from './conditions';

/*
 * What a module's manifest declares is there for the user. Every module's manifest is read from its
 * folder, so a new module is checked without a line here.
 */

type Manifest = Parameters<typeof moduleFromManifest>[0] & {
  contributes?: { filterGroup?: { label: string; route: string } };
};

const MANIFESTS = Object.values(
  import.meta.glob<Manifest>('./*/manifest.json', { eager: true, import: 'default' }),
);
const SOURCES = import.meta.glob<string>('./*/*.tsx', {
  eager: true,
  query: '?raw',
  import: 'default',
});

const on = (manifest: Manifest): ModuleInfo => ({
  ...moduleFromManifest(manifest),
  on: true,
  onCameras: [],
  state: 'on',
});

test('there are modules to check', () => {
  expect(MANIFESTS.map((manifest) => manifest.id)).toEqual(
    expect.arrayContaining(['faces', 'plates', 'smart_search']),
  );
});

test.each(MANIFESTS.map((manifest) => [manifest.id, manifest] as const))(
  'every filter condition %s declares has a card in the filter editor',
  (id, manifest) => {
    // Alone, so that a card another module brings does not hide that this one has none.
    const drawn = conditionsOn([on(manifest)]).map((placed) => placed.kind);
    const missing = (manifest.contributes?.filterConditions ?? []).filter(
      (kind) => !drawn.includes(kind),
    );
    expect(
      missing,
      `${id} declares ${missing.join(', ')} in contributes.filterConditions, but the filter editor has no card for it, so a filter that holds it cannot be edited. Export it from CONDITIONS in web/src/modules/${id}/conditions.tsx, or, for a kind several modules share, add it to SHARED in web/src/modules/conditions.ts.`,
    ).toEqual([]);
  },
);

test.each(
  MANIFESTS.flatMap((manifest) =>
    manifest.contributes?.filterGroup === undefined
      ? []
      : ([[manifest.id, manifest.contributes.filterGroup.route]] as const),
  ),
)(
  '%s draws its lists with the shared list card, and its filterGroup leads to one of its screens',
  (id, route) => {
    const own = Object.entries(SOURCES).filter(
      ([file]) => file.startsWith(`./${id}/`) && !file.endsWith('.test.tsx'),
    );
    expect(
      own.some(([, source]) => /<ListCard[\s/>]/.test(source)),
      `${id} declares a filterGroup, so its lists notify through filters of their own. Draw each list with ListCard (web/src/filters/ListCard.tsx), which has Notify me and the way to its filter.`,
    ).toBe(true);
    expect(
      MANIFESTS.find((manifest) => manifest.id === id)?.screens.some((screen) =>
        route.startsWith(screen.route),
      ),
      `${id}'s filterGroup leads to ${route}, which is on none of its screens.`,
    ).toBe(true);
  },
);
