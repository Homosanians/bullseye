// Copies the design tokens from design-system into the app.
// design-system/tokens.css is the source; src/styles/tokens.css is never edited by hand.
import { copyFileSync } from 'node:fs';
import { resolve } from 'node:path';

const root = resolve(import.meta.dirname, '..');
copyFileSync(resolve(root, '../design-system/tokens.css'), resolve(root, 'src/styles/tokens.css'));
console.log('src/styles/tokens.css updated from design-system/tokens.css');
