import { expect, test } from 'vitest';
import { createMockLiveSocket, MOCK_FOLLOW_STEP_MS } from '../video/mockLive';
import { createApiClient } from './client';
import { createMockControlPlane } from './mock';
import { endMockFollow } from './mockFollow';

/*
 * The mock's follow sockets (1k Task 10): a camera's follow socket stays open and says the followed person's box at every
 * step and the end; every events socket says each follow's start and end, with who, as the box's `autotrack` message.
 */

const wait = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

function listen(url: string) {
  const socket = createMockLiveSocket(url);
  const said: unknown[] = [];
  const closed: number[] = [];
  socket.onmessage = ({ data }) => said.push(JSON.parse(data as string));
  socket.onclose = ({ code }) => closed.push(code);
  return { socket, said, closed };
}

async function followingYard() {
  const client = createApiClient({ fetch: createMockControlPlane().fetch });
  await client.updateSettings({ values: { 'autotrack.enabled': true, 'detection.enabled': true } });
  const follow = listen(client.ptzFollowSocketUrl('yard'));
  const events = listen(client.eventsSocketUrl());
  await wait(0);
  const followed = await client.followPtz('yard', 0.5, 0.5);
  return { client, follow, events, followed };
}

test('the follow socket stays open, says the box at every step while a follow runs, and its end', async () => {
  const { client, follow, followed } = await followingYard();
  await wait(MOCK_FOLLOW_STEP_MS * 2 + MOCK_FOLLOW_STEP_MS / 2);

  expect(follow.closed).toEqual([]);
  expect(follow.said).toHaveLength(2);
  expect(follow.said[0]).toMatchObject({
    type: 'box',
    trackId: followed.trackId,
    label: 'person',
    matched: true,
  });

  await client.stopPtzFollow('yard');
  await wait(MOCK_FOLLOW_STEP_MS * 2);
  expect(follow.said.at(-1)).toEqual({ type: 'end', reason: 'stopped' });
  // Nothing more while nothing is followed, and the socket stays open for the next follow.
  expect(follow.said).toHaveLength(3);
  expect(follow.closed).toEqual([]);
  follow.socket.close();
});

test('every events socket hears a follow start and end, with who', async () => {
  const { client, events, followed, follow } = await followingYard();
  await client.stopPtzFollow('yard');

  expect(events.said).toEqual([
    {
      type: 'autotrack',
      autotrack: expect.objectContaining({
        cameraId: 'yard',
        state: 'started',
        trackId: followed.trackId,
        startedBy: 'person',
        by: 'Admin',
      }) as unknown,
    },
    {
      type: 'autotrack',
      autotrack: expect.objectContaining({
        state: 'ended',
        reason: 'stopped',
        by: 'Admin',
      }) as unknown,
    },
  ]);
  follow.socket.close();
  events.socket.close();
});

test('a person pressing a control takes the camera: the follow ends taken over, with their name', async () => {
  const { client, follow, events } = await followingYard();

  await client.movePtz('yard', { pan: 0.5 });

  expect(follow.said.at(-1)).toEqual({ type: 'end', reason: 'taken_over' });
  expect(events.said.at(-1)).toMatchObject({
    autotrack: { state: 'ended', reason: 'taken_over', by: 'Admin' },
  });
  follow.socket.close();
  events.socket.close();
});

test('a click that replaces a follow sends no end on the follow socket, and the events socket hears both', async () => {
  const { client, follow, events } = await followingYard();

  const second = await client.followPtz('yard', 0.5, 0.5);

  expect(follow.said.filter((message) => (message as { type: string }).type === 'end')).toEqual([]);
  expect(
    events.said.map((message) => (message as { autotrack: { state: string } }).autotrack.state),
  ).toEqual(['started', 'ended', 'started']);
  expect(events.said.at(-1)).toMatchObject({ autotrack: { trackId: second.trackId } });
  follow.socket.close();
  events.socket.close();
});

test('a test ends a follow as the box would for its own reason', async () => {
  const { client, follow, events } = await followingYard();

  expect(endMockFollow('yard', 'taken_over', 'Anna')).toBe(true);

  expect(follow.said.at(-1)).toEqual({ type: 'end', reason: 'taken_over' });
  expect(events.said.at(-1)).toMatchObject({ autotrack: { reason: 'taken_over', by: 'Anna' } });
  expect((await client.getPtzFollow('yard')).state).toBe('idle');
  expect(endMockFollow('yard', 'lost')).toBe(false);
  follow.socket.close();
  events.socket.close();
});

test('an events socket that opens during a follow is told it started, and nothing once it ended', async () => {
  const { client, follow, events, followed } = await followingYard();
  const later = listen(client.eventsSocketUrl());
  await wait(0);

  expect(later.said).toEqual([
    {
      type: 'autotrack',
      autotrack: expect.objectContaining({
        cameraId: 'yard',
        state: 'started',
        trackId: followed.trackId,
        by: 'Admin',
      }) as unknown,
    },
  ]);
  await client.stopPtzFollow('yard');
  const after = listen(client.eventsSocketUrl());
  await wait(0);
  expect(after.said).toEqual([]);
  for (const socket of [follow, events, later, after]) socket.socket.close();
});
