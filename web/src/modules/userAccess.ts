import type { TFunction } from 'i18next';
import { featureLevel, reaches } from '../api/featureAccess';
import type { Me } from '../api/types';

/*
 * A module's words for its feature in the Users panel (permissions layer 1): each module's folder
 * may have an `access.ts` exporting `accessWords`, its name and what view and manage let a user
 * do, from its own catalog keys. The core names no module: the panel asks here by the module's id
 * (its folder) and, for a module with none, shows the words its manifest gives the box.
 */

/** A feature's words: its name, and what each level lets a user do. */
export interface FeatureWords {
  name: string;
  view: string;
  manage: string;
}

interface AccessModule {
  accessWords?: (t: TFunction) => FeatureWords;
}

const WORDS: Readonly<Record<string, (t: TFunction) => FeatureWords>> = Object.fromEntries(
  Object.entries(import.meta.glob<AccessModule>('./*/access.ts', { eager: true })).flatMap(
    ([file, module]) => {
      const id = /^\.\/([^/]+)\//.exec(file)?.[1];
      return id && module.accessWords ? [[id, module.accessWords]] : [];
    },
  ),
);

/** A module's words for its feature; null when its folder gives none. */
export function moduleFeatureWords(module: string, t: TFunction): FeatureWords | null {
  return WORDS[module]?.(t) ?? null;
}

/** Each module's feature for users, by module id, from its manifest's `userAccess`. */
const FEATURES: Readonly<Record<string, string>> = Object.fromEntries(
  Object.entries(
    import.meta.glob<{ default: { id: string; userAccess?: { feature: string } } }>(
      './*/manifest.json',
      { eager: true },
    ),
  ).flatMap(([, { default: manifest }]) =>
    manifest.userAccess === undefined ? [] : [[manifest.id, manifest.userAccess.feature]],
  ),
);

/**
 * Whether the user may see what a module adds to core screens (its search filters, its reads on
 * results): the module's feature at view or above, or always for a module that declares none
 * (permissions layer 1). The box refuses the rest; this keeps the app from asking.
 */
export function moduleViewed(me: Me | null, module: string): boolean {
  const feature = FEATURES[module];
  return feature === undefined || featureLevel(me, feature) !== 'none';
}

/**
 * Whether the user may change what a module keeps (make a list): its feature at manage, or an
 * administrator for a module that declares none, or one the app has no folder for.
 */
export function moduleManaged(me: Me | null, module: string): boolean {
  const feature = FEATURES[module];
  return feature === undefined
    ? me?.isAdmin === true
    : reaches(featureLevel(me, feature), 'manage');
}
