import { lazy } from 'react';
import { KIND_ICONS } from '../../events/EventGlyph';
import { COMING_LATER } from '../comingLater';
import type { ModuleScreen } from '../screens';

/*
 * The faces module's screen (1h Task 7): its manifest's `faces`, at `/faces` in the main menu, for
 * users with the faces feature at view (its manifest's `userAccess`; admins have
 * it). Manage shows the changes. A project decision holds: while the manifest marks the module
 * `comingLater` the screen is not drawn at all, the same way its switch is "Coming later". The
 * owner lifted the flag on 2026-11-28, so the screen is drawn.
 */
export const SCREENS: Readonly<Record<string, ModuleScreen>> = COMING_LATER.has('faces')
  ? {}
  : {
      faces: {
        label: 'Faces',
        icon: KIND_ICONS.face,
        screen: lazy(async () => ({ default: (await import('./Faces')).Faces })),
      },
    };
