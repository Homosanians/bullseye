import type { VoiceSettings } from '../talkWorklet.js';
import type { DenoiseCommand, DenoiseMessage } from './denoiseMessages';
import { startDenoiseWorker } from './startDenoiseWorker';

/** A worker with no talk for this long is let go: its model is about 30 MB of memory. */
export const IDLE_MS = 5 * 60_000;

type Message<T> = T extends unknown ? Omit<T, 'talk'> : never;
export type TalkMessage = Message<DenoiseMessage>;

export interface DenoiseTalk {
  setVoice: (voice: VoiceSettings) => void;
  setLimit: (limitDb: number | null) => void;
  end: () => void;
}

let worker: Worker | null = null;
let lastTalk = 0;
let idle: ReturnType<typeof setTimeout> | null = null;
const talks = new Map<
  number,
  { onMessage: (message: TalkMessage) => void; onBroken: () => void }
>();

const send = (command: DenoiseCommand, transfer: Transferable[] = []) => {
  worker?.postMessage(command, transfer);
};

function ensureWorker(): Worker {
  if (worker) return worker;
  // Throws where a browser has no module workers: the caller talks without.
  const started = startDenoiseWorker();
  started.onmessage = (event: MessageEvent<DenoiseMessage>) => {
    const { talk, ...message } = event.data;
    talks.get(talk)?.onMessage(message);
  };
  // Its script would not load, or it broke: every talk on it goes on without it.
  started.onerror = () => {
    started.terminate();
    if (worker === started) worker = null;
    const broken = [...talks.values()];
    talks.clear();
    for (const talk of broken) talk.onBroken();
  };
  worker = started;
  return started;
}

/**
 * One talk through the page's denoising worker (`denoiseWorker.ts`). The worker, and the model it
 * loaded, are kept after the talk for the next one, and let go after `IDLE_MS` without a talk.
 * `port` is the worker's end of the worklet's channel.
 */
export function openDenoiseTalk(
  port: MessagePort,
  voice: VoiceSettings,
  limitDb: number | null,
  onMessage: (message: TalkMessage) => void,
  onBroken: () => void,
): DenoiseTalk {
  const running = ensureWorker();
  if (idle !== null) clearTimeout(idle);
  idle = null;
  lastTalk += 1;
  const talk = lastTalk;
  talks.set(talk, { onMessage, onBroken });
  send({ start: { talk, port, voice, limitDb } }, [port]);
  return {
    setVoice: (next) => {
      if (talks.has(talk)) send({ voice: next });
    },
    setLimit: (next) => {
      if (talks.has(talk)) send({ limitDb: next });
    },
    end: () => {
      if (!talks.delete(talk)) return;
      send({ end: talk });
      if (talks.size > 0 || worker !== running) return;
      idle = setTimeout(() => {
        idle = null;
        if (talks.size > 0 || worker !== running) return;
        running.terminate();
        worker = null;
      }, IDLE_MS);
    },
  };
}

/** For tests: forget the worker, as a new page would. */
export function resetDenoiseTalksForTests(): void {
  if (idle !== null) clearTimeout(idle);
  idle = null;
  worker = null;
  talks.clear();
}
