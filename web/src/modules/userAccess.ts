import type { TFunction } from 'i18next';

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
