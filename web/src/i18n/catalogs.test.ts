import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative, resolve, sep } from 'node:path';
import { describe, expect, test } from 'vitest';
import {
  generatedFile,
  localesRoot,
  readCatalogs,
  renderGenerated,
} from '../../scripts/i18n-catalogs.mjs';
import { flattenCatalog, problemsAgainstEnglish, shapeOf } from './catalogChecks';

/*
 * The catalog checks of a project decision, run in CI with the web tests: the generated English types are
 * current, every message is valid ICU, every language matches English's arguments and plurals,
 * every key the code uses is in English, and every English key is used by the web app or the
 * server (no dead keys). The server's own test (LocalizerTests) checks the keys it names.
 */

const WEB_SRC = resolve(__dirname, '..');
const REPO = resolve(WEB_SRC, '..', '..');

type Catalogs = Record<string, Record<string, unknown>>;
const catalogs = readCatalogs() as Catalogs;
const english = catalogs.en ?? {};

/** `{ ns: { key: message } }` of one language. */
function flatOf(language: Record<string, unknown>): Record<string, Record<string, string>> {
  return Object.fromEntries(
    Object.entries(language).map(([ns, nested]) => [ns, flattenCatalog(nested)]),
  );
}

function filesUnder(dir: string, keep: (path: string) => boolean): string[] {
  return readdirSync(dir).flatMap((name) => {
    const full = join(dir, name);
    if (statSync(full).isDirectory()) {
      return name === 'node_modules' || name === 'bin' || name === 'obj' || name === 'generated'
        ? []
        : filesUnder(full, keep);
    }
    return keep(full) ? [full] : [];
  });
}

/** The app's code: no tests, no generated files, and not the type check that names a bad key on purpose. */
const webCode = filesUnder(
  WEB_SRC,
  (path) =>
    /\.(ts|tsx)$/.test(path) &&
    !/\.test\.tsx?$/.test(path) &&
    !path.endsWith('.d.ts') &&
    !path.endsWith(join('i18n', 'types.check.ts')) &&
    !path.includes(`${sep}test${sep}`),
);
const serverCode = filesUnder(join(REPO, 'src'), (path) => path.endsWith('.cs'));
/** The modules' manifests: a figure's `label` is a key of the module's own catalog. */
const manifests = filesUnder(join(WEB_SRC, 'modules'), (path) => path.endsWith('manifest.json'));

/**
 * The namespace a key written without one belongs to: a module's file (`modules/<id>/`) uses its
 * own catalog (a namespace per module, named by its id) where it has the key, else
 * the core's, as every other file does.
 */
function namespaceOf(file: string, key: string, has: (named: string) => boolean): string {
  const [area, module, ...rest] = relative(WEB_SRC, file).split(sep);
  return area === 'modules' && module !== undefined && rest.length > 0 && has(`${module}:${key}`)
    ? module
    : 'core';
}
const where = (file: string) => relative(REPO, file).split(sep).join('/');

test('the generated English types are the English catalogs (npm run i18n:sync)', async () => {
  expect(readFileSync(generatedFile, 'utf8')).toBe(await renderGenerated(english));
});

test('the catalogs are at locales/<lang>/<ns>.json, with English among them', () => {
  expect(localesRoot).toBe(join(REPO, 'locales'));
  expect(Object.keys(english)).toContain('core');
});

test('every message of every language is valid ICU MessageFormat', () => {
  const invalid: string[] = [];
  for (const [lang, language] of Object.entries(catalogs)) {
    for (const [ns, messages] of Object.entries(flatOf(language))) {
      for (const [key, message] of Object.entries(messages)) {
        try {
          shapeOf(message);
        } catch (error) {
          invalid.push(`${lang}/${ns} ${key}: ${String(error)}`);
        }
      }
    }
  }
  expect(invalid).toEqual([]);
});

test('every language matches English: its keys, arguments, select cases and plural categories', () => {
  const englishFlat = flatOf(english);
  const problems = Object.entries(catalogs).flatMap(([lang, language]) =>
    Object.entries(flatOf(language)).flatMap(([ns, messages]) => {
      const source = englishFlat[ns];
      if (source === undefined) return [`${lang}/${ns}: English has no such namespace`];
      return problemsAgainstEnglish(lang, source, messages).map((problem) => `${ns}: ${problem}`);
    }),
  );
  expect(problems).toEqual([]);
});

test('no message says a middle dot or a "›" (writing.md)', () => {
  const found = Object.entries(catalogs).flatMap(([lang, language]) =>
    Object.entries(flatOf(language)).flatMap(([ns, messages]) =>
      Object.entries(messages)
        .filter(([, message]) => /[·›]/.test(message))
        .map(([key]) => `${lang}/${ns} ${key}`),
    ),
  );
  expect(found).toEqual([]);
});

describe('keys in code', () => {
  const englishKeys = new Set(
    Object.entries(flatOf(english)).flatMap(([ns, messages]) =>
      Object.keys(messages).map((key) => `${ns}:${key}`),
    ),
  );

  test('every key the web app passes to t() is a literal that is in English', () => {
    const problems: string[] = [];
    for (const file of webCode) {
      const text = readFileSync(file, 'utf8');
      for (const match of text.matchAll(/\bt\(\s*(['"`]?)([^'"`),]*)\1/g)) {
        const [, quote, key = ''] = match;
        if (quote === '' || quote === '`') {
          problems.push(
            `${where(file)}: t(${key}…): keys are plain literals, so they can be checked`,
          );
          continue;
        }
        const named = key.includes(':')
          ? key
          : `${namespaceOf(file, key, (one) => englishKeys.has(one))}:${key}`;
        if (!englishKeys.has(named)) problems.push(`${where(file)}: ${named} is not in English`);
      }
    }
    expect(problems).toEqual([]);
  });

  test('every English key is used by the web app or the server: no dead keys', () => {
    const code = [...webCode, ...serverCode, ...manifests]
      .map((file) => readFileSync(file, 'utf8'))
      .join('\n');
    const dead = [...englishKeys].filter((named) => {
      const key = named.slice(named.indexOf(':') + 1);
      return (
        !code.includes(`'${key}'`) && !code.includes(`"${key}"`) && !code.includes(`'${named}'`)
      );
    });
    expect(dead).toEqual([]);
  });
});

describe('problemsAgainstEnglish', () => {
  const source = {
    wait: 'Try again in {seconds, plural, one {# second} other {# seconds}}.',
    who: '{role, select, admin {An admin} other {A user}} signed in.',
  };

  test('passes a language with its own plural categories and English arguments', () => {
    expect(
      problemsAgainstEnglish('ru', source, {
        wait: 'Ещё {seconds, plural, one {# секунда} few {# секунды} many {# секунд} other {# секунды}}.',
        who: '{role, select, admin {Админ} other {Пользователь}} вошёл.',
      }),
    ).toEqual([]);
  });

  test('names what differs from English', () => {
    expect(
      problemsAgainstEnglish('ru', source, {
        wait: 'Ещё {count, plural, one {# секунда} other {# секунды}}.',
        who: '{role, select, admin {Админ} owner {Владелец} other {Пользователь}} вошёл.',
        extra: 'Лишний',
      }),
    ).toEqual([
      "ru wait: arguments count:plural differ from English's seconds:plural",
      'ru wait: count lacks few, many',
      "ru who: role's cases differ from English's (admin,other)",
      'ru extra: not in English',
    ]);
  });

  test('refuses a plural category the language does not use, and a broken message', () => {
    expect(
      problemsAgainstEnglish('ja', source, {
        wait: '{seconds, plural, one {# 秒} other {# 秒}}後',
        who: '{role, select, admin {管理者} other {ユーザー}',
      }),
    ).toEqual([
      'ja wait: seconds has one, which ja does not use',
      expect.stringMatching(/^ja who: not valid ICU/),
    ]);
  });
});
