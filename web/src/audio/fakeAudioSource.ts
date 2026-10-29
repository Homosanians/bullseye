/*
 * For tests only: a media source that, as a browser's does, gives every addSourceBuffer its own
 * buffer (the video's shared fake gives one), and takes a buffer out again.
 */
import { FakeBuffer, FakeSource } from '../video/fakes';
import type { SourceBufferLike } from '../video/mse';

export class FakeAudioSource extends FakeSource {
  buffers: FakeBuffer[] = [];
  removedBuffers: SourceBufferLike[] = [];

  override addSourceBuffer(mime: string) {
    this.mimes.push(mime);
    const buffer = new FakeBuffer();
    this.buffers.push(buffer);
    return buffer;
  }

  removeSourceBuffer(buffer: SourceBufferLike) {
    this.removedBuffers.push(buffer);
  }
}
