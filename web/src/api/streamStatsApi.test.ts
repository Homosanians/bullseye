import { expect, test } from 'vitest';
import { MalformedResponseError, createApiClient } from './client';
import { createMockControlPlane } from './mock';
import { stats } from '../test/streamStats';

/* The stats route of the overlay (Task 88): the path the client asks, the guard on the answer, and the mock's answer. */

function answering(status: number, body: unknown) {
  const asked: string[] = [];
  return {
    asked,
    fetch: (input: string, init?: RequestInit) => {
      asked.push(`${init?.method ?? 'GET'} ${input}`);
      return Promise.resolve(
        new Response(JSON.stringify(body), {
          status,
          headers: { 'Content-Type': 'application/json' },
        }),
      );
    },
  };
}

test('the client asks the stats of one stream of one device', async () => {
  const sent = answering(200, stats());
  const api = createApiClient({ fetch: sent.fetch });
  await expect(api.getStreamStats('gate', 'sub')).resolves.toMatchObject({
    role: 'main',
    state: 'receiving',
  });
  expect(sent.asked).toEqual(['GET api/v1/devices/gate/streams/sub/stats']);
});

test('an answer that is not the shape promised is refused', async () => {
  const broken = stats();
  (broken.ingest as unknown as Record<string, unknown>).framesReceived = 'many';
  const api = createApiClient({ fetch: answering(200, broken).fetch });
  await expect(api.getStreamStats('gate', 'main')).rejects.toBeInstanceOf(MalformedResponseError);
});

test('the mocked box answers for a stream it has, and not for one it has not', async () => {
  const api = createApiClient({
    fetch: createMockControlPlane(Date.parse('2026-10-12T12:00:00Z')).fetch,
  });
  const device = (await api.listDevices()).find((candidate) => candidate.streams.length > 0);
  const stream = device?.streams[0];
  if (!device || !stream) throw new Error('the mocked box has no stream');
  const role = stream.role;
  const answer = await api.getStreamStats(device.id, role);
  expect(answer.role).toBe(role);
  expect(JSON.stringify(answer)).not.toMatch(/rtsp|https?:|\d+\.\d+\.\d+\.\d+/);
  await expect(api.getStreamStats('nowhere', 'main')).rejects.toMatchObject({ status: 404 });
});
