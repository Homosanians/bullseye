import i18next, { type i18n } from 'i18next';
import ICU from 'i18next-icu';
import type { Fetch } from '../api/client';
import { catalogBackend } from './backend';
import { SOURCE_LOCALE } from './locale';

/** The namespace every screen can use: the core's own text. Others load as a screen asks. */
export const CORE_NAMESPACE = 'core';

/** The options every i18next instance of the app shares, the tests' included. */
export const SHARED_OPTIONS = {
  fallbackLng: SOURCE_LOCALE,
  ns: [CORE_NAMESPACE],
  defaultNS: CORE_NAMESPACE,
  // ICU formats; React escapes what it draws.
  interpolation: { escapeValue: false },
  returnNull: false,
} as const;

/**
 * The app's i18next, with `core` loaded in `locale` (and English, its fallback) before it
 * resolves, so the first screen draws its own words, never its keys.
 */
export async function startI18n({
  fetch,
  locale,
}: {
  fetch: Fetch;
  locale: string;
}): Promise<i18n> {
  const instance = i18next.createInstance();
  // The language the page is in: the one the server answered `locale` with, else English.
  let pageLanguage: string = SOURCE_LOCALE;
  const served = (asked: string, answered: string) => {
    if (asked.toLowerCase() === locale.toLowerCase()) pageLanguage = answered;
  };
  await instance
    .use(ICU)
    .use(catalogBackend(fetch, served))
    .init({
      ...SHARED_OPTIONS,
      lng: locale,
      // A language and English, not every step between them (`pt-BR`, `pt`): the server already
      // answers a language it lacks with the nearest one it has.
      load: 'currentOnly',
      react: { useSuspense: true },
    });
  document.documentElement.lang = pageLanguage;
  return instance;
}
