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
  // Dev server only: set BULLSEYE_API_PROXY=http://127.0.0.1:PORT to use a running box (see README).
  server: { proxy: apiProxy(process.env.BULLSEYE_API_PROXY) },
  test: {
    environment: 'jsdom',
    setupFiles: ['src/test/setup.ts'],
    include: ['src/**/*.test.{ts,tsx}'],
    // Room for the 15 s the tests wait for the screen at most (src/test/setup.ts), twice over.
    testTimeout: 30_000,
    // Process CSS modules, so `styles.primary` is a real class name the tests can assert on.
    css: { include: /\.module\.css$/, modules: { classNameStrategy: 'non-scoped' } },
  },
});
