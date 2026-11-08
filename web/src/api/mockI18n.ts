import { english } from '../i18n/generated/english';

/**
 * The mock box's `GET i18n/{locale}/{ns}.json`: English for every language, as the server answers
 * a language it has no catalog for (it has only English today), and 404 for a namespace it lacks.
 * The pseudo-locale is made by the app from English (src/i18n/backend.ts), as against a real box.
 */
export function mockCatalogResponse(target: string): Response | null {
  const match = /^i18n\/([^/]+)\/([^/]+)\.json$/.exec(target);
  if (!match) return null;
  const ns = decodeURIComponent(match[2] ?? '');
  const catalog = (english as Readonly<Record<string, unknown>>)[ns];
  if (catalog === undefined) {
    return new Response(
      JSON.stringify({ type: 'about:blank', title: 'The catalog is not here.', status: 404 }),
      { status: 404, headers: { 'Content-Type': 'application/problem+json' } },
    );
  }
  return new Response(JSON.stringify(catalog), {
    status: 200,
    headers: { 'Content-Type': 'application/json', 'Content-Language': 'en' },
  });
}
