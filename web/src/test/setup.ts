import '@testing-library/jest-dom/vitest';
import { cleanup, configure } from '@testing-library/react';
import { afterEach } from 'vitest';

afterEach(() => {
  cleanup();
});

// A second, the library's default, is not enough for a screen to appear on a machine that is
// busy with other work. A passing test does not wait any longer for this.
configure({ asyncUtilTimeout: 5000 });

// jsdom has no media stack. These stand-ins let components with a <video> mount; nothing plays.
// (jsdom's own load, play and pause only log "not implemented", and the object addresses of this
// environment take blobs only, where a browser also takes a media source.)
URL.createObjectURL = () => 'blob:test';
URL.revokeObjectURL = () => undefined;
HTMLMediaElement.prototype.load = () => undefined;
HTMLMediaElement.prototype.play = () => Promise.resolve();
HTMLMediaElement.prototype.pause = () => undefined;
