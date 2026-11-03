/*
 * For tests only: the browser's microphone and Web Audio as push-to-talk uses them (jsdom has
 * neither), and a talk socket that remembers what was sent. `micCapture.ts` runs for real on top.
 */
import { vi } from 'vitest';
import { FRAME_BYTES } from './talkWorklet.js';
import type { TalkDeps, TalkSocketLike } from './talkSession';
import { startMicrophone } from './micCapture';

export class FakeTalkSocket implements TalkSocketLike {
  binaryType = '';
  /** What the test says is still waiting to go out. */
  bufferedAmount = 0;
  onopen: (() => void) | null = null;
  onclose: ((event: { code: number }) => void) | null = null;
  onerror: (() => void) | null = null;
  sent: (string | ArrayBuffer)[] = [];
  closedWith: number | null = null;

  constructor(readonly url: string) {}

  send(data: string | ArrayBuffer) {
    this.sent.push(data);
  }

  close(code?: number) {
    this.closedWith = code ?? 1005;
  }

  open() {
    this.onopen?.();
  }

  serverCloses(code: number) {
    this.onclose?.({ code });
  }
}

interface FakeTrack {
  kind: string;
  stop: ReturnType<typeof vi.fn>;
}

/**
 * Installs a microphone with two tracks and the audio around it. `refuse` makes the browser say
 * no with that error's name; `hold` keeps the browser's answer back until `answer()`.
 */
export function installFakeMicrophone(
  options: {
    refuse?: string;
    hold?: boolean;
    devices?: { kind: string; deviceId: string; label: string }[];
  } = {},
) {
  const tracks: FakeTrack[] = [
    { kind: 'audio', stop: vi.fn() },
    { kind: 'audio', stop: vi.fn() },
  ];
  const nodes: {
    port: {
      onmessage: ((event: { data: unknown }) => void) | null;
      postMessage: (data: unknown) => void;
    };
    options: unknown;
    connect: ReturnType<typeof vi.fn>;
    disconnect: ReturnType<typeof vi.fn>;
  }[] = [];
  const contexts: { state: string; destination: object }[] = [];
  let answer: () => void = () => undefined;
  const getUserMedia = vi.fn<(constraints: MediaStreamConstraints) => Promise<unknown>>(
    () =>
      new Promise((resolve, reject) => {
        const give = () => {
          if (options.refuse) reject(new DOMException('refused', options.refuse));
          else resolve({ getTracks: () => tracks });
        };
        if (options.hold) answer = give;
        else give();
      }),
  );
  const enumerateDevices = vi.fn(() => Promise.resolve(options.devices ?? []));
  Object.defineProperty(navigator, 'mediaDevices', {
    configurable: true,
    value: {
      getUserMedia,
      enumerateDevices,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn(),
    },
  });
  vi.stubGlobal('isSecureContext', true);

  class Context {
    state = 'running';
    destination = { speakers: true };
    audioWorklet = { addModule: vi.fn(() => Promise.resolve()) };
    constructor() {
      contexts.push(this);
    }
    resume() {
      return Promise.resolve();
    }
    close() {
      this.state = 'closed';
      return Promise.resolve();
    }
    createMediaStreamSource() {
      return { connect: vi.fn(), disconnect: vi.fn() };
    }
  }
  class Node {
    port: {
      onmessage: ((event: { data: unknown }) => void) | null;
      postMessage: (data: unknown) => void;
    } = {
      onmessage: null,
      postMessage: vi.fn(),
    };
    connect = vi.fn();
    disconnect = vi.fn();
    constructor(
      readonly context: unknown,
      readonly name: string,
      readonly options: unknown,
    ) {
      nodes.push(this);
    }
  }
  vi.stubGlobal('AudioContext', Context);
  vi.stubGlobal('AudioWorkletNode', Node);

  return {
    tracks,
    contexts,
    nodes,
    getUserMedia,
    answer: () => {
      answer();
    },
    /** The worklet hands over one 20 ms frame at `level` (the level before shaping is `input`). */
    speak(level = 0.2, input = level, gateOpen = true) {
      for (const node of nodes) {
        node.port.onmessage?.({
          data: { frame: new ArrayBuffer(FRAME_BYTES), level, input, gateOpen },
        });
      }
    },
  };
}

/** The talk's browser parts for a test: the real microphone code over the fakes, and fake sockets. */
export function fakeTalk() {
  const sockets: FakeTalkSocket[] = [];
  const deps: TalkDeps = {
    openSocket: (url) => {
      const socket = new FakeTalkSocket(url);
      sockets.push(socket);
      return socket;
    },
    startMicrophone,
  };
  return { deps, sockets };
}
