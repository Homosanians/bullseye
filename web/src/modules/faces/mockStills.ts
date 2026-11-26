/*
 * The demo box's face crops (`api/v1/faces/…/crop`): a made-up head and shoulders on a plain
 * square, as the aligned face's cut-out. No real face is ever drawn or kept in git (1h).
 */

const CROP =
  /faces\/(?:sightings\/[^/]+|unknown-groups\/[^/]+|identities\/[^/]+\/samples\/[^/]+)\/crop$/;

/** A face crop as an SVG; null for any other address. */
export function mockStill(path: string): Response | null {
  if (!CROP.test(path)) return null;
  const svg =
    '<svg xmlns="http://www.w3.org/2000/svg" width="112" height="112" viewBox="0 0 112 112">' +
    '<rect width="112" height="112" fill="#3a3f45"/>' +
    '<circle cx="56" cy="46" r="24" fill="#8a9099"/>' +
    '<path d="M16 112c4-24 20-36 40-36s36 12 40 36z" fill="#8a9099"/></svg>';
  return new Response(svg, { status: 200, headers: { 'Content-Type': 'image/svg+xml' } });
}
