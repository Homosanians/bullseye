import type { SettingData, SettingItem } from '../../api/types';
import formats from './plate-formats.json';

/*
 * Plate formats beyond the file's: an admin's own (`plates.own_formats`), the
 * scripts a format's letters are in, and a read shown in its format's script. The rules are the
 * server's (`SettingsValidator.OwnPlateFormats`, `PlateMask`, `PlateFormats.Own`); the box checks
 * them again on Save.
 */

export const SCRIPTS = ['latin', 'cyrillic', 'greek', 'kana', 'other'] as const;
export type Script = (typeof SCRIPTS)[number];

/** One set of an own format: its name, as the mask names it, and its letters, typed in its script. */
export interface OwnSet {
  name: string;
  characters: string;
}

/** An admin's own format, as `plates.own_formats` holds it. */
export interface OwnFormat {
  id: string;
  name: string;
  country?: string;
  script: string;
  mask: string;
  region?: string;
  sets: OwnSet[];
}

/** The limits the box keeps (`SettingLimits`). */
export const LIMITS = {
  formats: 16,
  name: 40,
  sets: 8,
  setLetters: 64,
  mask: 24,
  positions: 10,
  optional: 4,
  /** `plates.formats`: every format the formats file may hold (48) and every own one. */
  ranked: 48 + 16,
} as const;

const SEPARATORS = ' -./';

/** Each script's letters that look like a Latin capital, as their twins (the formats file's `scripts`). */
const TWINS: ReadonlyMap<string, ReadonlyMap<string, string>> = new Map(
  formats.scripts.map((script) => [
    script.id,
    new Map(script.lookAlikes.map((pair) => [pair.from, pair.to])),
  ]),
);

/** The reader's characters (the formats file's `reader`). */
const READER = new Set(formats.reader.alphabet);

/** The own formats a setting's value holds; entries of another shape are passed over. */
export function ownFormatsOf(value: SettingData | null | undefined): OwnFormat[] {
  if (!Array.isArray(value)) return [];
  return value.flatMap((entry) => {
    if (typeof entry === 'string') return [];
    const record = entry as Record<string, unknown>;
    const text = (key: string) => (typeof record[key] === 'string' ? record[key] : undefined);
    const id = text('id');
    const name = text('name');
    const script = text('script');
    const mask = text('mask');
    if (id === undefined || name === undefined || script === undefined || mask === undefined)
      return [];
    const sets = Array.isArray(record.sets)
      ? record.sets.flatMap((set: unknown) => {
          if (typeof set !== 'object' || set === null) return [];
          const { name: setName, characters } = set as Record<string, unknown>;
          return typeof setName === 'string' && typeof characters === 'string'
            ? [{ name: setName, characters }]
            : [];
        })
      : [];
    const country = text('country');
    const region = text('region');
    return [
      {
        id,
        name,
        script,
        mask,
        sets,
        ...(country !== undefined && { country }),
        ...(region !== undefined && { region }),
      },
    ];
  });
}

/** An own format as the wire writes it: no empty country or region. */
export function wireOf(format: OwnFormat): SettingItem {
  return {
    id: format.id,
    name: format.name,
    ...(format.country ? { country: format.country } : {}),
    script: format.script,
    mask: format.mask,
    ...(format.region ? { region: format.region } : {}),
    sets: format.sets.map((set) => ({ name: set.name, characters: set.characters })),
  };
}

/** A new own format's id: `own-`, then its name's letters and digits, made unique among `taken`. */
export function newId(name: string, taken: readonly string[]): string {
  const stem =
    name
      .toLowerCase()
      .normalize('NFKD')
      .replace(/[^a-z0-9]+/g, '-')
      .replace(/^-+|-+$/g, '')
      .slice(0, 20) || 'format';
  let id = `own-${stem}`;
  for (let n = 2; taken.includes(id); n++) id = `own-${stem}-${n}`;
  return id;
}

/** A set's letters as the reader writes them: upper case, a letter with a Latin twin as the twin. */
export function readerLetters(characters: string, script: string): string {
  const twins = TWINS.get(script);
  const seen = new Set<string>();
  for (const c of characters) {
    if (!/[\p{L}\p{N}]/u.test(c)) continue;
    const upper = c.toLocaleUpperCase('und');
    seen.add(twins?.get(upper) ?? upper);
  }
  return [...seen].join('');
}

/** The letters of a format the reader can never give: a format with any needs a reader of its script. */
export function unreadable(format: Pick<OwnFormat, 'script' | 'sets'>): string {
  const out = new Set<string>();
  for (const set of format.sets) {
    for (const c of readerLetters(set.characters, format.script)) if (!READER.has(c)) out.add(c);
  }
  return [...out].join('');
}

/** A mask's positions and optional ones; a problem's words when it is not a mask. */
export function maskShape(
  mask: string,
  sets: readonly string[],
): { positions: number; optional: number } | { problem: MaskProblem; character?: string } {
  if (mask.length > LIMITS.mask) return { problem: 'long' };
  let positions = 0;
  let optional = 0;
  let after = false;
  for (const c of mask) {
    if (c === '?' && after) {
      optional++;
      after = false;
    } else if (c === '9' || (/^[A-Z]$/.test(c) && sets.includes(c))) {
      positions++;
      after = true;
    } else if (SEPARATORS.includes(c)) {
      after = false;
    } else {
      return {
        problem: c === '?' ? 'question' : /^[A-Z]$/.test(c) ? 'noSet' : 'character',
        character: c,
      };
    }
  }
  return positions === optional ? { problem: 'nothing' } : { positions, optional };
}

export type MaskProblem = 'long' | 'question' | 'noSet' | 'character' | 'nothing';

/** What is wrong with a format, by field; empty when it is fine. */
export interface FormatProblems {
  name?: 'missing' | 'taken';
  country?: 'code';
  sets?: 'count';
  set?: { index: number; problem: 'name' | 'twice' | 'letters' };
  mask?: { problem: MaskProblem | 'positions' | 'optional'; character?: string };
  region?: { problem: MaskProblem; character?: string };
}

export function problemsOf(format: OwnFormat, others: readonly OwnFormat[]): FormatProblems {
  const problems: FormatProblems = {};
  const name = format.name.trim();
  if (name.length === 0 || name.length > LIMITS.name) problems.name = 'missing';
  else if (
    others.some(
      (other) => other.id !== format.id && other.name.trim().toLowerCase() === name.toLowerCase(),
    )
  )
    problems.name = 'taken';
  if (format.country !== undefined && format.country !== '' && !/^[A-Z]{2}$/.test(format.country))
    problems.country = 'code';
  if (format.sets.length === 0 || format.sets.length > LIMITS.sets) problems.sets = 'count';
  const names: string[] = [];
  format.sets.forEach((set, index) => {
    if (problems.set) return;
    if (!/^[A-Z]$/.test(set.name)) problems.set = { index, problem: 'name' };
    else if (names.includes(set.name)) problems.set = { index, problem: 'twice' };
    else {
      const letters = readerLetters(set.characters, format.script).length;
      if (letters === 0 || letters > LIMITS.setLetters || /[^\p{L}\p{N} ,]/u.test(set.characters))
        problems.set = { index, problem: 'letters' };
    }
    names.push(set.name);
  });
  const main = maskShape(format.mask, names);
  const region =
    format.region === undefined || format.region.trim() === ''
      ? { positions: 0, optional: 0 }
      : maskShape(format.region, names);
  if ('problem' in main) problems.mask = main;
  if ('problem' in region) problems.region = region;
  if (!('problem' in main) && !('problem' in region)) {
    if (main.positions + region.positions > LIMITS.positions)
      problems.mask = { problem: 'positions' };
    else if (main.optional + region.optional > LIMITS.optional)
      problems.mask = { problem: 'optional' };
  }
  return problems;
}

export const hasProblems = (problems: FormatProblems) => Object.keys(problems).length > 0;

/** Every script's look-alikes in one map: a letter is in one script only (the box's search fold). */
const ALL_TWINS: ReadonlyMap<string, string> = new Map(
  [...TWINS.values()].flatMap((twins) => [...twins]),
);

/**
 * A text with each letter that looks like a Latin capital as its Latin twin, upper case first:
 * what the box stores and searches (`EnrichmentText.Normalize`), so a plate typed in its own
 * script finds the reads.
 */
export function latinOf(text: string): string {
  return Array.from(text.toLocaleUpperCase('und'))
    .map((c) => ALL_TWINS.get(c) ?? c)
    .join('');
}

/** A built-in format's script, by its id; undefined for an id the file does not have. */
export function scriptOfFormat(id: string | null | undefined): string | undefined {
  return formats.formats.find((format) => format.id === id)?.script;
}

/**
 * A read's text, kept as the reader gave it, in its format's script: each Latin letter with a twin
 * in that script as the twin (a Russian plate's A as А). Digits and letters without a twin as they are.
 */
export function inScript(text: string, script: string | null | undefined): string {
  const twins = script ? TWINS.get(script) : undefined;
  if (!twins || twins.size === 0) return text;
  const back = new Map([...twins].map(([from, to]) => [to, from]));
  return Array.from(text)
    .map((c) => back.get(c) ?? c)
    .join('');
}

/**
 * The plate formats list after an own format is saved, or null when it stays as it is: a format the
 * reader can read joins it, last, when it is new or an edit made it readable; one the reader cannot
 * read is never listed by itself, and a full list takes no more.
 */
export function rankedAfterSave(
  list: readonly string[],
  before: OwnFormat | null,
  after: OwnFormat,
): string[] | null {
  const readable = unreadable(after).length === 0;
  const joins = before === null || unreadable(before).length > 0;
  return readable && joins && !list.includes(after.id) && list.length < LIMITS.ranked
    ? [...list, after.id]
    : null;
}
