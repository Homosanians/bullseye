/*
 * For tests of the one-camera view that count what one player is asked: the box says the
 * thumbnails do not follow the playback time (Task 84), so that the other cameras' tiles play
 * nothing recorded and add no calls of their own.
 */
import type { Fetch } from '../api/client';

export function withoutFollow(fetch: Fetch): Fetch {
  return async (input, init) => {
    const response = await fetch(input, init);
    if (!response.ok || !/\/settings$/.test(input.split('?')[0] ?? '')) return response;
    const body = (await response.json()) as { values?: { path: string; value: unknown }[] };
    for (const entry of body.values ?? []) {
      if (entry.path === 'liveview.thumbnails_follow_playback') entry.value = false;
    }
    return new Response(JSON.stringify(body), {
      status: response.status,
      headers: response.headers,
    });
  };
}
