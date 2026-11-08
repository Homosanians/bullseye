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

export type FieldSpec = NumberFieldSpec | OnOffFieldSpec;

/** What a module's `fields.ts` exports. */
export interface FieldsModule {
  FIELDS: Readonly<Record<string, FieldSpec>>;
}

const found = import.meta.glob<FieldsModule>('./*/fields.ts', { eager: true });

/** Every module's field specs, by setting path. A path is a module's own (`<id>.*`), so none collide. */
const FIELDS: ReadonlyMap<string, FieldSpec> = new Map(
  Object.values(found).flatMap((module) => Object.entries(module.FIELDS)),
);

/** The spec of a module's setting, or undefined when no module describes it (the row is not drawn). */
export const fieldOf = (path: string): FieldSpec | undefined => FIELDS.get(path);
