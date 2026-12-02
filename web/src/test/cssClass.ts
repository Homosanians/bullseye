/**
 * A CSS module's class as the tests see it: scoped per file, as in a build (vite.config.ts), so a
 * test names it through the module, never by the bare word. A name the module does not have
 * throws, rather than passing `undefined` to `toHaveClass`, which checks nothing.
 */
export function cssClass(styles: CSSModuleClasses, name: string): string {
  const scoped = styles[name];
  if (scoped === undefined) throw new Error(`The CSS module has no class .${name}`);
  return scoped;
}
