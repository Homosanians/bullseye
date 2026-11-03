import { describe, expect, it, vi } from 'vitest';
import { VOICE_OFF } from '../talkWorklet.js';
import type { DenoiseMessage } from './denoiseMessages';
import { createDenoiseService, type VoicePort } from './denoiseService';
import type { FrameModel } from './denoiseStream';
import { HOP } from './spectrum';

const settle = async () => {
  for (let i = 0; i < 50; i += 1) await Promise.resolve();
};

function fakePort() {
  const port: VoicePort & { closed: boolean; send: (samples: Float32Array) => void } = {
    onmessage: null,
    closed: false,
    close() {
      this.closed = true;
    },
    send(samples) {
      this.onmessage?.(new MessageEvent('message', { data: { samples } }));
    },
  };
  return port;
}

function setup(load: () => Promise<() => FrameModel>) {
  const posted: DenoiseMessage[] = [];
  const service = createDenoiseService({
    load,
    post: (message) => posted.push(message),
    every: () => () => undefined,
  });
  return { posted, service };
}

const states = (posted: DenoiseMessage[], talk: number) =>
  posted.flatMap((m) => (m.talk === talk && 'denoise' in m ? [m.denoise] : []));

describe('createDenoiseService', () => {
  it('loads the model once for every talk, and gives each talk a model with empty memory', async () => {
    const models: FrameModel[] = [];
    const fresh = vi.fn(() => {
      const model: FrameModel = { run: (frame) => Promise.resolve(frame) };
      models.push(model);
      return model;
    });
    const load = vi.fn(() => Promise.resolve(fresh));
    const { posted, service } = setup(load);

    service.start(1, fakePort(), VOICE_OFF);
    await settle();
    service.end(1);
    service.start(2, fakePort(), VOICE_OFF);
    await settle();

    expect(load).toHaveBeenCalledTimes(1);
    expect(fresh).toHaveBeenCalledTimes(2);
    expect(states(posted, 1)).toEqual(['loading', 'on']);
    expect(states(posted, 2)).toEqual(['loading', 'on']);
  });

  it('frames the cleaned voice of a talk under its number; a talk that ended gets nothing more', async () => {
    const { posted, service } = setup(() =>
      Promise.resolve(() => ({ run: (frame) => Promise.resolve(frame) })),
    );
    const first = fakePort();
    service.start(1, first, VOICE_OFF);
    await settle();
    first.send(new Float32Array(HOP * 3).fill(0.1));
    await settle();
    const frames = posted.filter((m) => 'frame' in m);
    // 768 samples in, 768 out (one hop later, the first hop silence): two 320-sample frames.
    expect(frames).toHaveLength(2);
    expect(frames[0]?.talk).toBe(1);

    const second = fakePort();
    service.start(2, second, VOICE_OFF);
    expect(first.closed).toBe(true);
    expect(first.onmessage).toBeNull();
    service.end(1);
    expect(second.closed).toBe(false);
  });

  it('says a talk failed when the model cannot load, and does not try again for the next', async () => {
    const load = vi.fn(() => Promise.reject(new Error('no wasm')));
    const { posted, service } = setup(load);
    service.start(1, fakePort(), VOICE_OFF);
    await settle();
    service.start(2, fakePort(), VOICE_OFF);
    await settle();
    expect(load).toHaveBeenCalledTimes(1);
    expect(states(posted, 1)).toEqual(['loading', 'failed']);
    expect(states(posted, 2)).toEqual(['failed']);
  });

  it('a model that loads after its talk ended is kept for the next talk, not given to the old one', async () => {
    let finish: (fresh: () => FrameModel) => void = () => undefined;
    const fresh = vi.fn(() => ({ run: (frame: Float32Array) => frame }));
    const { posted, service } = setup(
      () =>
        new Promise((resolve) => {
          finish = resolve;
        }),
    );
    service.start(1, fakePort(), VOICE_OFF);
    service.end(1);
    finish(fresh);
    await settle();
    expect(states(posted, 1)).toEqual(['loading']);
    expect(fresh).not.toHaveBeenCalled();

    service.start(2, fakePort(), VOICE_OFF);
    await settle();
    expect(fresh).toHaveBeenCalledTimes(1);
    expect(states(posted, 2)).toEqual(['loading', 'on']);
  });
});
