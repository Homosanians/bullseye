import type { Fetch } from '../api/client';

/**
 * The mocked box with only two of its cameras, Gate and Yard: for the tests of the one-camera
 * view that need a second camera to pick and nothing else, so that a render is two tiles, not
 * ten (which under load is what made them slow).
 */
export function twoCameras(fetch: Fetch): Fetch {
  return async (input, init) => {
    const response = await fetch(input, init);
    const url = new URL(input, 'http://localhost');
    if (!response.ok || !url.pathname.endsWith('/devices')) return response;
    const body = (await response.json()) as { items?: { id?: string }[] };
    // The device list is `{ items }`.
    const keep = (device: { id?: string }) => device.id === 'gate' || device.id === 'yard';
    const kept = Array.isArray(body.items) ? { ...body, items: body.items.filter(keep) } : body;
    return new Response(JSON.stringify(kept), {
      status: response.status,
      headers: response.headers,
    });
  };
}
