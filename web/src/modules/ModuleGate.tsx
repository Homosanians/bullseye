import type { ReactNode } from 'react';
import { useModuleOn } from './useModules';

/**
 * What a module adds to a screen: drawn only while the module is on, and not at all
 * otherwise, with no placeholder or disabled copy. Its data is kept while it is off; only the UI
 * goes. A module's own screen is gated by its area instead (`Area.module`).
 */
export function ModuleGate({ module, children }: { module: string; children: ReactNode }) {
  return useModuleOn(module) ? children : null;
}
