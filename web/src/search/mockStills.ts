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

export const mockStillFetch: StillFetch = (url, signal) => {
  if (signal.aborted) return Promise.reject(new DOMException('Aborted', 'AbortError'));
  const parsed = new URL(url, 'http://mock.invalid/');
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
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="320" height="180" viewBox="0 0 320 180"><defs><linearGradient id="g" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="hsl(${String(hue)},45%,62%)"/><stop offset="1" stop-color="hsl(${String((hue + 40) % 360)},35%,28%)"/></linearGradient></defs><rect width="320" height="180" fill="url(#g)"/><rect x="0" y="120" width="320" height="60" fill="hsl(${String(hue)},20%,22%)"/><circle cx="${String(60 + ((keyframe / KEYFRAME_MS) % 200))}" cy="110" r="18" fill="hsl(${String((hue + 180) % 360)},60%,55%)"/><text x="10" y="168" font-family="sans-serif" font-size="14" fill="#fff">${escape(camera)} ${time}Z</text></svg>`;
  return Promise.resolve(
    new Response(svg, {
      status: 200,
      headers: { 'Content-Type': 'image/svg+xml', [STILL_AT_HEADER]: String(keyframe) },
    }),
  );
};
