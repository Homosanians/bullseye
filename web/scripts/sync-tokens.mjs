// Copies the design tokens from docs/design-system into the app.
// docs/design-system/tokens.css is the source; src/styles/tokens.css is never edited by hand.
import { copyFileSync } from 'node:fs';
import { resolve } from 'node:path';

const root = resolve(import.meta.dirname, '..');
copyFileSync(
  resolve(root, '../docs/design-system/tokens.css'),
  resolve(root, 'src/styles/tokens.css'),
);
console.log('src/styles/tokens.css updated from docs/design-system/tokens.css');
