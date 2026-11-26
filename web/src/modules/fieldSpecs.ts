import type { TFunction } from 'i18next';
import type { ComponentType, ReactNode } from 'react';
import type { SettingData } from '../api/types';
import type { SettingsScope } from '../screens/settings/useSettingsScope';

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
  /**
   * A short state under the row, on the module's tab (the global layer) only, read by the module
   * itself: the row's `note` (faces: "Not calibrated yet", "Calibrated on 20/11/2026", "Raise to
   * 35% suggested") and an action on its line (Accept 35%), never read out with the field. Null
   * says nothing. Never help text, which is the (i). A hook: the row calls it on every draw, with
   * the layer's scope and the row's setting, so the action can wait for the row's unsaved edit and
   * have the layer read again after it.
   */
  useGlobalNote?: (scope: SettingsScope, path: string) => GlobalNote | null;
}

/** A module row's own state under it: its words, and an action on their line. */
export interface GlobalNote {
  words: ReactNode;
  action?: ReactNode;
}

/**
 * A length of time (`DurationSetting`): a number and sec, min or hours, stored in seconds, from
 * `min` to `max` seconds as the server takes it. Every setting that is a length of time uses it.
 */
export interface DurationFieldSpec extends FieldBase {
  control: 'duration';
  min: number;
  max: number;
}

/**
 * One of a few values (`ChoiceSetting`, its segmented capsule): each value with the words it is
 * shown by, in the order they are offered. A list to pick one of many is not this.
 */
export interface ChoiceFieldSpec extends FieldBase {
  control: 'choice';
  options: (words: FieldWords) => readonly { value: string; label: string }[];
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
  /**
   * The values, said in the UI's language (its catalog and `language` for `Intl`). A value that
   * cannot be picked is `disabled`, its words saying why ("Mongolia, car (needs a Cyrillic reader)").
   */
  choices: (words: FieldWords) => readonly { value: string; label: string; disabled?: boolean }[];
  /** What an empty list means, in the UI's language, said on the control's line, never an error. */
  empty: (words: FieldWords) => string;
}

/**
 * A setting no core control draws (a list of a module's own records, such as the plates module's
 * own formats): the module's own row, drawn at the place the manifest gives, with the same scope,
 * layer and path as any other. It is a `SettingRow` like every setting, and edits the draft the
 * page's Save bar saves.
 */
export interface CustomFieldSpec extends FieldBase {
  control: 'custom';
  Row: ComponentType<{
    scope: SettingsScope;
    layer: 'global' | 'camera';
    path: string;
    label: string;
  }>;
}

/**
 * What a spec's words are made with: the `core` catalog's `t`, the UI's language, and the value a
 * setting holds on the page (its edit, else what the box sent), so one row's choices can follow
 * another's (the plate formats offer the own formats being written).
 */
export interface FieldWords {
  t: TFunction;
  language: string;
  value?: (path: string) => SettingData | null;
}

export type FieldSpec =
  | NumberFieldSpec
  | DurationFieldSpec
  | ChoiceFieldSpec
  | OnOffFieldSpec
  | RankedFieldSpec
  | CustomFieldSpec;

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
