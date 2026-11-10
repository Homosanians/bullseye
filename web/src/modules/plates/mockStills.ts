import { MOCK_PLATE_READS } from '../../api/mockPhase1f';

/*
 * The demo box's plate crops (`api/v1/plates/reads/<id>/crop`): the mock's made-up text on a plain
 * plate, 4 by 1, as the reader's cut-out. No real plate is ever drawn or kept in git (1f).
 */

const escape = (text: string) =>
  text.replace(/[<>&"']/g, (char) => `&#${String(char.charCodeAt(0))};`);

/** A read's crop as an SVG, 404 for a read the mock does not have; null for any other address. */
export function mockStill(path: string): Response | null {
  const readId = /plates\/reads\/([^/]+)\/crop$/.exec(path)?.[1];
  if (readId === undefined) return null;
  const read = MOCK_PLATE_READS.find((one) => one.id === decodeURIComponent(readId));
  if (read === undefined) return new Response(null, { status: 404 });
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="240" height="60" viewBox="0 0 240 60"><rect width="240" height="60" fill="#3a3f45"/><rect x="6" y="6" width="228" height="48" rx="5" fill="#f2f2ee" stroke="#222" stroke-width="2"/><text x="120" y="42" text-anchor="middle" font-family="monospace" font-size="30" font-weight="bold" fill="#1a1a1a">${escape(read.text)}</text></svg>`;
  return new Response(svg, { status: 200, headers: { 'Content-Type': 'image/svg+xml' } });
}
