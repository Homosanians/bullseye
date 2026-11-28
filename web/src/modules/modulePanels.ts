import { createElement, type ComponentType } from 'react';
import type { ModuleInfo } from '../api/types';

/*
 * What a module adds to its own tab on Settings › Intelligence beyond its settings (plates
 * precision, Task 5): each module's folder may have a `modulePanel.tsx` exporting `ModulePanel`,
 * drawn after the module's settings, for administrators, while the module is on. The core names
 * no module: the tab asks here by the module's id (its folder) and finds a panel or none.
 */

export interface ModulePanelProps {
  module: ModuleInfo;
}

export type ModulePanelComponent = ComponentType<ModulePanelProps>;

interface PanelFile {
  ModulePanel?: ModulePanelComponent;
}

/** The panels of the folders that export one, by folder name; a deeper file is no module's. */
export function panelsFrom(
  files: Readonly<Record<string, PanelFile>>,
): Readonly<Record<string, ModulePanelComponent>> {
  return Object.fromEntries(
    Object.entries(files).flatMap(([file, panel]) => {
      const id = /^\.\/([^/]+)\/modulePanel\.tsx$/.exec(file)?.[1];
      return id && panel.ModulePanel ? [[id, panel.ModulePanel]] : [];
    }),
  );
}

const PANELS = panelsFrom(import.meta.glob<PanelFile>('./*/modulePanel.tsx', { eager: true }));

/** A module's panel on its tab; null when it has none. */
export function modulePanelOf(module: string): ModulePanelComponent | null {
  return PANELS[module] ?? null;
}

/** Draws the module's panel, or nothing when its folder has none. The panels are found once, at load. */
export function ModulePanelSlot({ module }: ModulePanelProps) {
  const panel = PANELS[module.id];
  return panel ? createElement(panel, { module }) : null;
}
