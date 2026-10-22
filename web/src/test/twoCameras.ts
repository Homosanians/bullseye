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
    const body: unknown = await response.json();
    const kept = Array.isArray(body)
      ? body.filter((device: { id?: string }) => device.id === 'gate' || device.id === 'yard')
      : body;
    return new Response(JSON.stringify(kept), {
      status: response.status,
      headers: response.headers,
    });
  };
}
