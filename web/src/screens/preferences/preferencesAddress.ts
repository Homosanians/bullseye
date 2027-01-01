/*
 * Apart from the screen, so that what links here does not load it. The address is written out: the
 * areas' own list (`screens/areas.ts`) brings every screen with it.
 */

/** Preferences at This device's push: where a device is set up (`#/preferences/device`). */
export const THIS_DEVICE_HREF = '#/preferences/device';

/** Whether an address of Preferences asks for that place. */
export const asksThisDevice = (path: string): boolean => path.split('?')[0] === 'device';
