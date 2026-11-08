import { parse, TYPE, type MessageFormatElement } from '@formatjs/icu-messageformat-parser';

/** What a message asks of its caller: each argument's kind, and each plural or select's cases. */
export interface MessageShape {
  /** Argument name to its kind: `argument`, `number`, `date`, `time`, `plural`, `select`, `tag`. */
  args: Map<string, string>;
  /** A plural's or select's argument name to the case keys written for it (`one`, `=0`, `other`). */
  cases: Map<string, Set<string>>;
}

const KIND: Partial<Record<TYPE, string>> = {
  [TYPE.argument]: 'argument',
  [TYPE.number]: 'number',
  [TYPE.date]: 'date',
  [TYPE.time]: 'time',
  [TYPE.plural]: 'plural',
  [TYPE.select]: 'select',
  [TYPE.tag]: 'tag',
};

function collect(elements: MessageFormatElement[], shape: MessageShape) {
  for (const element of elements) {
    if (element.type === TYPE.literal || element.type === TYPE.pound) continue;
    const kind = KIND[element.type];
    if (kind !== undefined) shape.args.set(element.value, kind);
    if (element.type === TYPE.plural || element.type === TYPE.select) {
      const keys = shape.cases.get(element.value) ?? new Set<string>();
      for (const [key, option] of Object.entries(element.options)) {
        keys.add(key);
        collect(option.value, shape);
      }
      shape.cases.set(element.value, keys);
    }
    if (element.type === TYPE.tag) collect(element.children, shape);
  }
}

/** The shape of one ICU message; throws on a message that is not valid ICU MessageFormat. */
export function shapeOf(message: string): MessageShape {
  const shape: MessageShape = { args: new Map(), cases: new Map() };
  collect(parse(message), shape);
  return shape;
}

/** A nested catalog as `{ 'a.b': message }`. Anything but strings and objects is a problem. */
export function flattenCatalog(nested: unknown, prefix = ''): Record<string, string> {
  const flat: Record<string, string> = {};
  if (nested === null || typeof nested !== 'object') {
    throw new Error(`${prefix || 'the catalog'}: expected an object of messages`);
  }
  for (const [key, value] of Object.entries(nested)) {
    const path = prefix === '' ? key : `${prefix}.${key}`;
    if (typeof value === 'string') flat[path] = value;
    else Object.assign(flat, flattenCatalog(value, path));
  }
  return flat;
}

/**
 * What is wrong with one language's catalog against English: a key English does not have, a message
 * that is not valid ICU, arguments other than English's, a select's cases other than English's, and
 * a plural missing a category the language needs (by `Intl.PluralRules`) or holding one it lacks.
 * Exact cases (`=0`) are free. A key English has and the language lacks is not a problem: it shows
 * in English until it is translated.
 */
export function problemsAgainstEnglish(
  locale: string,
  english: Readonly<Record<string, string>>,
  translated: Readonly<Record<string, string>>,
): string[] {
  const problems: string[] = [];
  const categories = new Set<string>(
    new Intl.PluralRules(locale).resolvedOptions().pluralCategories,
  );
  for (const [key, message] of Object.entries(translated)) {
    const source = english[key];
    if (source === undefined) {
      problems.push(`${locale} ${key}: not in English`);
      continue;
    }
    let shape: MessageShape;
    try {
      shape = shapeOf(message);
    } catch (error) {
      problems.push(`${locale} ${key}: not valid ICU (${String(error)})`);
      continue;
    }
    const want = shapeOf(source);
    const names = (map: Map<string, string>) =>
      [...map].map(([name, kind]) => `${name}:${kind}`).sort();
    if (names(want.args).join() !== names(shape.args).join()) {
      problems.push(
        `${locale} ${key}: arguments ${names(shape.args).join(', ')} differ from English's ${names(want.args).join(', ')}`,
      );
    }
    for (const [name, keys] of shape.cases) {
      const kind = shape.args.get(name);
      if (kind === 'select') {
        const wanted = [...(want.cases.get(name) ?? [])].sort().join();
        if ([...keys].sort().join() !== wanted) {
          problems.push(`${locale} ${key}: ${name}'s cases differ from English's (${wanted})`);
        }
      } else if (kind === 'plural') {
        const named = [...keys].filter((k) => !k.startsWith('='));
        const missing = [...categories].filter((c) => !keys.has(c));
        const extra = named.filter((c) => !categories.has(c));
        if (missing.length > 0)
          problems.push(`${locale} ${key}: ${name} lacks ${missing.join(', ')}`);
        if (extra.length > 0)
          problems.push(
            `${locale} ${key}: ${name} has ${extra.join(', ')}, which ${locale} does not use`,
          );
      }
    }
  }
  return problems;
}
