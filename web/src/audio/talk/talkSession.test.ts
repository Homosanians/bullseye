import { afterEach, expect, test, vi } from 'vitest';
import { fakeTalk, installFakeMicrophone } from './fakeMicrophone';
import { startTalk, TALK_BACKLOG_BYTES } from './talkSession';
import { FRAME_BYTES } from './talkWorklet.js';

/* The talk session's own rules (D15), under the button: here, a socket that falls behind. */

afterEach(() => {
  vi.unstubAllGlobals();
});

test('a socket more than 8 frames behind drops the new frames and counts them', async () => {
  const mic = installFakeMicrophone();
  const talk = fakeTalk();
  const session = startTalk('ws://box/talk', talk.deps, {
    onLevel: () => undefined,
    onEnd: vi.fn(),
  });
  await vi.waitFor(() => {
    if (talk.sockets.length === 0) throw new Error('no socket');
  });
  const socket = talk.sockets[0];
  if (!socket) throw new Error('no socket');
  socket.open();

  expect(TALK_BACKLOG_BYTES).toBe(8 * FRAME_BYTES);
  socket.bufferedAmount = TALK_BACKLOG_BYTES;
  mic.speak();
  socket.bufferedAmount = TALK_BACKLOG_BYTES + 1;
  mic.speak();
  mic.speak();
  socket.bufferedAmount = 0;
  mic.speak();

  // The text, the frame at exactly the bound, and the one after it caught up.
  expect(socket.sent).toHaveLength(3);
  expect(session.dropped()).toBe(2);
  session.stop();
});
