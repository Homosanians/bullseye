import { CASES_FEATURE, featureDefault } from './featureAccess';
import type { AccessLevel, FeatureLevel, Permission, UserFeature } from './types';

/*
 * The mock box's features (permissions layer 1), as the box lists them at `GET users/features`:
 * the core's cases, then each module's manifest `userAccess`, found by file so the mock names no
 * module. The words are the box's English, the same as `UserFeatureModel` gives.
 */

interface UserAccessManifest {
  id: string;
  userAccess?: {
    feature: string;
    name: string;
    levels: { view: string; manage: string };
    defaults: { viewOnly: FeatureLevel; liveOnly: FeatureLevel };
  };
}

const MANIFESTS = import.meta.glob<{ default: UserAccessManifest }>('../modules/*/manifest.json', {
  eager: true,
});

/** Every feature, the core's first, then the modules' in the order of their folders. */
export const MOCK_FEATURES: readonly UserFeature[] = [
  {
    id: CASES_FEATURE,
    name: 'Cases',
    view: 'Their own cases: make them, change them, add clips and notes, share them and delete them.',
    manage: "Every case: see, change and delete anyone's.",
    defaults: { viewOnly: 'view', liveOnly: 'none' },
    module: null,
  },
  ...Object.entries(MANIFESTS)
    .toSorted(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0))
    .flatMap(([, { default: manifest }]): UserFeature[] =>
      manifest.userAccess === undefined
        ? []
        : [
            {
              id: manifest.userAccess.feature,
              name: manifest.userAccess.name,
              view: manifest.userAccess.levels.view,
              manage: manifest.userAccess.levels.manage,
              defaults: manifest.userAccess.defaults,
              module: manifest.id,
            },
          ],
    ),
];

/** A user's level of every feature in effect: the one chosen, else the preset's default. */
export function mockFeatureLevels(
  level: AccessLevel,
  permissions: readonly Permission[],
  chosen: Readonly<Record<string, FeatureLevel>> | undefined,
): Record<string, FeatureLevel> {
  return Object.fromEntries(
    MOCK_FEATURES.map((feature) => [
      feature.id,
      level === 'full'
        ? 'manage'
        : (chosen?.[feature.id] ?? featureDefault(feature, level, permissions)),
    ]),
  );
}
