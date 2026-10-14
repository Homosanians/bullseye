/**
 * The dev server's proxy of `/api` to a running box, so `npm run dev` can talk to a real server.
 * Off unless `BULLSEYE_API_PROXY` names a local address; it is a dev-server setting only and is
 * not part of a production build. The browser still makes every request to the dev server's own
 * origin; the proxy is the dev server talking to the box.
 */
export function apiProxy(target: string | undefined) {
  if (target === undefined || target === '') return undefined;
  let url: URL;
  try {
    url = new URL(target);
  } catch {
    throw new Error('BULLSEYE_API_PROXY must be an address such as http://127.0.0.1:8080');
  }
  const local = ['localhost', '127.0.0.1', '[::1]'].includes(url.hostname);
  if (!local)
    throw new Error('BULLSEYE_API_PROXY must be a local address (localhost or 127.0.0.1)');
  return { '/api': { target: url.origin, changeOrigin: false, ws: true } };
}
