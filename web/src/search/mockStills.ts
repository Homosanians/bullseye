import { STILL_AT_HEADER, type StillFetch } from './stills';

/*
 * The demo box's stills: it has no recordings to cut a JPEG from, so it draws a small picture
 * in memory for each camera and moment (a colour of the camera's own, its name and the time),
 * and no request leaves for a server that is not there. Its keyframes are every 2 s.
 */

const KEYFRAME_MS = 2_000;

function hueOf(text: string): number {
  let hash = 0;
  for (const char of text) hash = (hash * 31 + char.charCodeAt(0)) % 360;
  return hash;
}

function escape(text: string): string {
  return text.replace(/[<>&"']/g, (char) => `&#${String(char.charCodeAt(0))};`);
}

/** A camera's snapshot (`snapshotUrl`, for the zone editor): its scene, 640 by 360, with no time. */
function snapshot(camera: string): Response {
  const hue = hueOf(camera);
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="640" height="360" viewBox="0 0 640 360"><rect width="640" height="360" fill="hsl(${String(hue)},40%,58%)"/><rect x="0" y="200" width="640" height="160" fill="hsl(${String(hue)},20%,26%)"/><rect x="440" y="60" width="140" height="150" fill="hsl(${String((hue + 40) % 360)},25%,40%)"/><text x="16" y="340" font-family="sans-serif" font-size="20" fill="#fff">${escape(camera)}</text></svg>`;
  return new Response(svg, { status: 200, headers: { 'Content-Type': 'image/svg+xml' } });
}

/** What a module's folder draws for the demo box (`web/src/modules/<id>/mockStills.ts`): its pictures, or null for another address. */
interface ModuleStills {
  mockStill(path: string): Response | null;
}

/** The modules' own demo pictures (a read's crop), found by file, so the core names no module. */
const MODULE_STILLS = Object.values(
  import.meta.glob<ModuleStills>('../modules/*/mockStills.ts', { eager: true }),
);

export const mockStillFetch: StillFetch = (url, signal) => {
  if (signal.aborted) return Promise.reject(new DOMException('Aborted', 'AbortError'));
  const parsed = new URL(url, 'http://mock.invalid/');
  for (const module of MODULE_STILLS) {
    const drawn = module.mockStill(parsed.pathname);
    if (drawn !== null) return Promise.resolve(drawn);
  }
  const snapshotOf = /devices\/([^/]+)\/snapshot$/.exec(parsed.pathname)?.[1];
  if (snapshotOf !== undefined) return Promise.resolve(snapshot(decodeURIComponent(snapshotOf)));
  const camera = decodeURIComponent(
    /devices\/([^/]+)\/footage\/still/.exec(parsed.pathname)?.[1] ?? '',
  );
  const at = Number(parsed.searchParams.get('at'));
  if (camera === '' || !Number.isFinite(at)) {
    return Promise.resolve(new Response(null, { status: 404 }));
  }
  const keyframe = at - (at % KEYFRAME_MS);
  const hue = hueOf(camera);
  const time = new Date(keyframe).toISOString().slice(11, 19);
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="320" height="180" viewBox="0 0 320 180"><defs><linearGradient id="g" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="hsl(${String(hue)},45%,62%)"/><stop offset="1" stop-color="hsl(${String((hue + 40) % 360)},35%,28%)"/></linearGradient></defs><rect width="320" height="180" fill="url(#g)"/><rect x="0" y="120" width="320" height="60" fill="hsl(${String(hue)},20%,22%)"/><circle cx="${String(60 + ((keyframe / KEYFRAME_MS) % 200))}" cy="110" r="18" fill="hsl(${String((hue + 180) % 360)},60%,55%)"/><text x="10" y="22" font-family="sans-serif" font-size="14" fill="#fff">${escape(camera)} ${time}Z</text></svg>`;
  return Promise.resolve(
    new Response(svg, {
      status: 200,
      headers: { 'Content-Type': 'image/svg+xml', [STILL_AT_HEADER]: String(keyframe) },
    }),
  );
};
