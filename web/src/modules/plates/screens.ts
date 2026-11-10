import { lazy } from 'react';
import { KIND_ICONS } from '../../events/EventGlyph';
import type { ModuleScreen } from '../screens';

/*
 * The licence plates module's screen (1f Task 17): its manifest's `plates`, at `/plates` in the
 * main menu. Its pictogram is the plate's, the same as a camera's plate events (owner,
 * 2026-11-09). Reads are recordings: the screen is for users who may play back, and the box
 * gives each only the reads of their own cameras.
 */
export const SCREENS: Readonly<Record<string, ModuleScreen>> = {
  plates: {
    label: 'Plates',
    icon: KIND_ICONS.plate,
    needs: 'playback',
    screen: lazy(async () => ({ default: (await import('./Plates')).Plates })),
  },
};
