// The tests read times in one zone wherever they run: the test workers start from this
// environment. Tests about other zones (daylight saving) name their zone themselves.
process.env.TZ = 'UTC';

import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';
import { apiProxy } from './apiProxy';

export default defineConfig({
  // Relative asset paths, so the build works under any base path behind a reverse proxy.
  base: './',
  plugins: [react()],
  // The talk's denoising worker loads ONNX Runtime only once it runs (src/audio/talk/denoise):
  // a worker that imports on demand has to be a module.
  worker: { format: 'es' },
  // What the first load needs stays in one piece. Left to itself the bundler cuts it anew with every new
  // import between screens, and the same styles, cut smaller, compress worse and cost more requests.
  build: {
    rolldownOptions: {
      output: { codeSplitting: { groups: [{ name: 'first-load', tags: ['$initial'] }] } },
    },
  },
  // Dev server only: set BULLSEYE_API_PROXY=http://127.0.0.1:PORT to use a running box (see README).
  server: { proxy: apiProxy(process.env.BULLSEYE_API_PROXY) },
  test: {
    environment: 'jsdom',
    setupFiles: ['src/test/setup.ts'],
    include: ['src/**/*.test.{ts,tsx}'],
    // Room for the 15 s the tests wait for the screen at most (src/test/setup.ts), four times over: it finds a
    // test that hangs, and says nothing of speed. A 7 s test took 31 s on the pull requests' runner. No file sets less.
    testTimeout: 60_000,
    // Process CSS modules, scoped per file as in a build: `styles.primary` is the class a test
    // asserts on, never the bare word, and two modules' short names (`.end`, `.mark`) never share
    // rules in jsdom (they did: a pointer-events: none made View options unclickable there only).
    css: { include: /\.module\.css$/, modules: { classNameStrategy: 'stable' } },
  },
});
