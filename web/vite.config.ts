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
  // Dev server only: set BULLSEYE_API_PROXY=http://127.0.0.1:PORT to use a running box (see README).
  server: { proxy: apiProxy(process.env.BULLSEYE_API_PROXY) },
  test: {
    environment: 'jsdom',
    setupFiles: ['src/test/setup.ts'],
    include: ['src/**/*.test.{ts,tsx}'],
    // Room for the 5 s the tests wait for the screen at most (src/test/setup.ts), several times over.
    testTimeout: 15_000,
    // Process CSS modules, so `styles.primary` is a real class name the tests can assert on.
    css: { include: /\.module\.css$/, modules: { classNameStrategy: 'non-scoped' } },
  },
});
