import i18next, { type i18n } from 'i18next';
import ICU from 'i18next-icu';
import { setI18n } from 'react-i18next';
import type { Fetch } from '../api/client';
import { catalogBackend } from './backend';
import { english } from './generated/english';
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

/** The longest the first draw waits for the language's catalog before it draws in English. */
export const CATALOG_WAIT_MS = 1000;

export interface StartedI18n {
  /** Ready at once, in English: the core's English is part of the app, so a screen never shows a key. */
  i18n: i18n;
  /**
   * Settles when `locale`'s catalog has loaded and the app has switched to it, or has failed to load
   * and the app stays in English. Never rejects; it may never settle while the server does not answer.
   */
  switched: Promise<void>;
}

/**
 * The app's i18next. English `core` is bundled, so the app can draw before any request: if the
 * catalog route fails, is slow or a proxy blocks it, the screens read English, never their keys.
 * Then it switches to `locale`, loaded from the server; other namespaces load as screens ask.
 */
export function startI18n({ fetch, locale }: { fetch: Fetch; locale: string }): StartedI18n {
  const instance = i18next.createInstance();
  // The instance words are worked out with outside a component too (`getI18n()`, the retention
  // grid's model): the app's, never the default one nothing initialises.
  setI18n(instance);
  // The language the page is in: the one the server answered `locale` with, else English.
  let pageLanguage: string = SOURCE_LOCALE;
  const served = (asked: string, answered: string) => {
    if (asked.toLowerCase() === locale.toLowerCase()) pageLanguage = answered;
  };
  void instance
    .use(ICU)
    .use(catalogBackend(fetch, served))
    .init({
      ...SHARED_OPTIONS,
      lng: SOURCE_LOCALE,
      resources: { [SOURCE_LOCALE]: { [CORE_NAMESPACE]: english.core } },
      // The bundled English is a part; the rest (other namespaces, other languages) still loads.
      partialBundledLanguages: true,
      initAsync: false,
      // A language and English, not every step between them (`pt-BR`, `pt`): the server already
      // answers a language it lacks with the nearest one it has.
      load: 'currentOnly',
      react: { useSuspense: true },
    });
  document.documentElement.lang = SOURCE_LOCALE;
  const switched =
    locale === SOURCE_LOCALE
      ? Promise.resolve()
      : instance.changeLanguage(locale).then(
          () => {
            document.documentElement.lang = pageLanguage;
          },
          () => undefined,
        );
  return { i18n: instance, switched };
}
