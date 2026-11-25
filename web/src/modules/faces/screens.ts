import { lazy } from 'react';
import { KIND_ICONS } from '../../events/EventGlyph';
import { COMING_LATER } from '../comingLater';
import type { ModuleScreen } from '../screens';

/*
 * The faces module's screen (1h Task 7): its manifest's `faces`, at `/faces` in the main menu, for
 * users with the faces feature at view (its manifest's `userAccess`; admins have
 * it). Manage shows the changes. Its People and Lists tabs are built, but decision
 * 73 holds: while the manifest marks the module `comingLater` the screen is not drawn at all, the
 * same way its switch is "Coming later". Tasks 8 and 11 lift both together.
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
