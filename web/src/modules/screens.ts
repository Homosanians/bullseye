import type { LucideIcon } from 'lucide-react';
import type { ComponentType } from 'react';
import type { Permission } from '../api/types';
import type { Area, ScreenProps } from '../screens/areas';

/*
 * The screen contribution point: a module's screens are its manifest's `screens`
 * (an id, its route, its menu) drawn by its own folder's `screens.ts`, exporting `SCREENS` by
 * screen id. Both are found here by file, so adding a module adds no import to the core and the
 * core names no module. Each becomes an area of the rail, opened only while its module is on
 * (`Area.module`); while it is off its address is a page that is not there. A screen its manifest
 * does not list, or a listed one its folder does not draw, is no area.
 */

/** How a module draws one of its manifest's screens. */
export interface ModuleScreen {
  /** The rail's words for it. */
  label: string;
  icon: LucideIcon;
  /** Loaded when it is first opened (`React.lazy`), so a module that is off costs nothing. */
  screen: ComponentType<ScreenProps>;
  /** What the user must hold to see it, as a core area's `needs`. */
  needs?: Permission | 'admin';
}

/** What a module's `screens.ts` exports. */
export interface ScreensModule {
  SCREENS: Readonly<Record<string, ModuleScreen>>;
}

/** The part of a module's manifest that names its screens. */
export interface ScreensManifest {
  id: string;
  screens?: readonly { id: string; route: string; menu: string }[];
}

const folderOf = (file: string, name: string) =>
  new RegExp(`^\\./([^/]+)/${name.replace('.', '\\.')}$`).exec(file)?.[1];

/**
 * The areas of the modules' screens, in the order of their folders: a manifest's screen at its
 * route (`/plates` is `#/plates`) in its menu (`main` or `footer`), drawn by the same folder's
 * `SCREENS`. Only a module's own folder draws its screens.
 */
export function moduleAreas(
  manifests: Readonly<Record<string, { default: ScreensManifest }>>,
  drawn: Readonly<Record<string, ScreensModule>>,
): Area[] {
  const byFolder = new Map(
    Object.entries(drawn).flatMap(([file, module]) => {
      const folder = folderOf(file, 'screens.ts');
      return folder === undefined ? [] : [[folder, module.SCREENS] as const];
    }),
  );
  return Object.entries(manifests)
    .toSorted(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0))
    .flatMap(([file, { default: manifest }]) => {
      const folder = folderOf(file, 'manifest.json');
      if (folder === undefined || folder !== manifest.id) return [];
      const screens = byFolder.get(folder) ?? {};
      return (manifest.screens ?? []).flatMap((listed): Area[] => {
        const own = Object.hasOwn(screens, listed.id) ? screens[listed.id] : undefined;
        const route = listed.route.replace(/^\/+/, '');
        if (own === undefined || route === '' || route.includes('/')) return [];
        if (listed.menu !== 'main' && listed.menu !== 'footer') return [];
        return [
          {
            id: route,
            label: own.label,
            icon: own.icon,
            group: listed.menu,
            screen: own.screen,
            module: manifest.id,
            ...(own.needs === undefined ? {} : { needs: own.needs }),
          },
        ];
      });
    });
}

/** The modules' areas, found by file. */
export const MODULE_AREAS: readonly Area[] = moduleAreas(
  import.meta.glob<{ default: ScreensManifest }>('./*/manifest.json', { eager: true }),
  import.meta.glob<ScreensModule>('./*/screens.ts', { eager: true }),
);
