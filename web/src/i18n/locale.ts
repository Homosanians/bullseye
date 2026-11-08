/**
 * The pseudo-locale (as VS Code's qps-ploc): every message accented, about a third longer and in
 * brackets, made from English as it loads (pseudo.ts). Text drawn without brackets did not come
 * from a catalog; a bracket cut off shows a layout that cannot take a longer language.
 */
export const PSEUDO_LOCALE = 'qps-ploc';

/** The source language, and the one every other falls back to. */
export const SOURCE_LOCALE = 'en';

/** A BCP 47 tag as the catalogs name their folders: letters, digits and dashes. */
const TAG = /^[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8})*$/;

export interface LocaleInputs {
  /** The page's query string: `?lang=<tag>` picks a language where `allowQuery` is true. */
  search: string;
  /** The browser's languages, most wanted first (`navigator.languages`). */
  languages: readonly string[];
  /** Development and mock builds: `?lang=` is honoured, `qps-ploc` included. */
  allowQuery: boolean;
}

/**
 * The language the app shows: `?lang=` in a development build, else the browser's first language,
 * else English. A per-user choice comes later and goes first. The server answers a language it has
 * no catalog for with English, so any well-formed tag is safe to ask for.
 */
export function chooseLocale({ search, languages, allowQuery }: LocaleInputs): string {
  if (allowQuery) {
    const asked = new URLSearchParams(search).get('lang');
    if (asked !== null && (asked === PSEUDO_LOCALE || TAG.test(asked))) return asked;
  }
  return languages.find((tag) => TAG.test(tag)) ?? SOURCE_LOCALE;
}
