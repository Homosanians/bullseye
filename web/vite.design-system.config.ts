import react from '@vitejs/plugin-react';
import { resolve } from 'node:path';
import { defineConfig, type Plugin } from 'vite';

/*
 * Builds design-system/index.html from the app's real tokens and components (npm run ds:build).
 * The page must open from the folder with a double click (file://), where a browser refuses
 * module scripts: so one classic script, no module preload, relative paths.
 */
const classicScript = (): Plugin => ({
  name: 'classic-script',
  enforce: 'post',
  transformIndexHtml: (html) =>
    html
      .replace(/<script type="module" crossorigin/g, '<script defer')
      .replace(/ crossorigin/g, ''),
});

export default defineConfig({
  root: resolve(import.meta.dirname, 'design-system-page'),
  base: './',
  publicDir: false,
  plugins: [react(), classicScript()],
  // No AI noise removal on the page: it would copy ONNX Runtime's 14 MB in beside it.
  resolve: {
    alias: [
      {
        // Imported as `./startDenoiseWorker` (denoise/denoiseTalks.ts) or from its parent folder.
        find: /^\.\/(denoise\/)?startDenoiseWorker$/,
        replacement: resolve(import.meta.dirname, 'src/audio/talk/denoise/noDenoiseWorker.ts'),
      },
    ],
  },
  build: {
    outDir: resolve(import.meta.dirname, '../design-system'),
    emptyOutDir: false,
    assetsDir: 'page',
    modulePreload: false,
    cssCodeSplit: false,
    rollupOptions: {
      output: {
        format: 'iife',
        inlineDynamicImports: true,
        // Stable names: a rebuild replaces the files instead of leaving old ones beside them.
        entryFileNames: 'page/design-system.js',
        assetFileNames: 'page/[name][extname]',
      },
    },
  },
});
