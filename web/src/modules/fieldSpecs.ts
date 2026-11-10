import type { TFunction } from 'i18next';

/*
 * How a module's setting draws, by its path: a field spec. Each module keeps its own in its folder,
 * `web/src/modules/<id>/fields.ts`, exporting `FIELDS`; they are found here by file, so adding a
 * module adds no import to the core. Placement is never here: where a row goes is the manifest's
 * `contributes`, so moving a card does not touch its spec. Plugins (Phase 3) will carry the same
 * spec in their manifest.
 */

interface FieldBase {
  /** The row's label, as the page draws it and the search finds it. */
  label: string;
  /** Words people may search with, beside the label. */
  keywords: readonly string[];
}

/** A number box (`NumberSetting`): its unit, bounds, and the scale of the shown number to the stored one. */
export interface NumberFieldSpec extends FieldBase {
  control: 'number';
  unit: string;
  min?: number;
  max?: number;
  /** Stored = shown × scale: a share stored as 0.8 is shown as 80 %. */
  scale?: number;
}

/** A switch (`OnOffSetting`). */
export interface OnOffFieldSpec extends FieldBase {
  control: 'onoff';
}

/**
 * An ordered preference, first preferred (`RankedListSetting`, its control `RankedList`): the
 * values the list may hold, each with the words it is shown by, and the words for the empty list,
 * which is a value of its own.
 */
export interface RankedFieldSpec extends FieldBase {
  control: 'ranked';
  /** The values, said in the UI's language (its catalog and `language` for `Intl`). */
  choices: (words: FieldWords) => readonly { value: string; label: string }[];
  /** What an empty list means, in the UI's language, said on the control's line, never an error. */
  empty: (words: FieldWords) => string;
}

/** What a spec's words are made with: the `core` catalog's `t` and the UI's language. */
export interface FieldWords {
  t: TFunction;
  language: string;
}

export type FieldSpec = NumberFieldSpec | OnOffFieldSpec | RankedFieldSpec;

/** What a module's `fields.ts` exports. */
export interface FieldsModule {
  FIELDS: Readonly<Record<string, FieldSpec>>;
}

/**
 * The specs by module id, the folder's name: `./<id>/fields.ts` is that module's. Each module's are
 * its own, so one module's file can never describe, or replace, another module's row.
 */
export function specsByModule(
  found: Readonly<Record<string, FieldsModule>>,
): ReadonlyMap<string, Readonly<Record<string, FieldSpec>>> {
  return new Map(
    Object.entries(found).flatMap(([file, module]) => {
      const folder = /^\.\/([^/]+)\/fields\.ts$/.exec(file)?.[1];
      return folder === undefined ? [] : [[folder, module.FIELDS] as const];
    }),
  );
}

const SPECS = specsByModule(import.meta.glob<FieldsModule>('./*/fields.ts', { eager: true }));

/** The spec of one module's setting, or undefined when that module does not describe it (the row is not drawn). */
export const fieldOf = (module: string, path: string): FieldSpec | undefined =>
  SPECS.get(module)?.[path];
