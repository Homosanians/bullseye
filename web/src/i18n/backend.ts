import type { BackendModule, ReadCallback, ResourceKey } from 'i18next';
import type { Fetch } from '../api/client';
import { PSEUDO_LOCALE, SOURCE_LOCALE } from './locale';

/** Where the server serves a catalog: relative, so the app works under any base path. */
export const catalogUrl = (locale: string, ns: string) =>
  `api/v1/i18n/${encodeURIComponent(locale)}/${encodeURIComponent(ns)}.json`;

/**
 * Loads each namespace from the server when a screen first asks for it. The server
 * sends an ETag and `no-cache`, so the browser asks again each load and gets a 304 while the
 * catalog is unchanged. The pseudo-locale is English, made over here (pseudo.ts loads on demand).
 * `fetch` is the app's transport, so the in-memory mock box answers it in development.
 *
 * `served` hears, for each catalog read, the language asked and the one the server answered in
 * (its `Content-Language`): a box without German answers `de` in English, and the page must then
 * say it is English, or a screen reader reads English with a German voice.
 */
export function catalogBackend(
  fetch: Fetch,
  served: (asked: string, answered: string) => void = () => undefined,
): BackendModule {
  return {
    type: 'backend',
    init: () => undefined,
    read: (language: string, namespace: string, callback: ReadCallback) => {
      // i18next writes the tag as `qps-Ploc` (a four-letter subtag reads as a script).
      const pseudo = language.toLowerCase() === PSEUDO_LOCALE;
      void (async () => {
        const response = await fetch(catalogUrl(pseudo ? SOURCE_LOCALE : language, namespace), {
          headers: { Accept: 'application/json' },
        });
        if (!response.ok) throw new Error(`catalog ${language}/${namespace}: ${response.status}`);
        const catalog = (await response.json()) as ResourceKey;
        served(
          language,
          pseudo ? PSEUDO_LOCALE : (response.headers.get('Content-Language') ?? language),
        );
        if (!pseudo) return catalog;
        const { pseudoCatalog } = await import('./pseudo');
        return pseudoCatalog(catalog) as ResourceKey;
      })().then(
        (catalog) => {
          callback(null, catalog);
        },
        (error: unknown) => {
          callback(error instanceof Error ? error : new Error(String(error)), false);
        },
      );
    },
  };
}
