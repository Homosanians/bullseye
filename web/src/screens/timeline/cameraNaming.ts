import type { BoxEventModel } from '../../api/types';

/**
 * Who an event's marks, preview and picture name: the one camera of the single view (its name),
 * or, on the grid's timeline where the marks are several cameras', each event's own camera.
 */
export type CameraNaming = string | ((cameraId: string | null) => string);

export const nameOf = (naming: CameraNaming, event: Pick<BoxEventModel, 'cameraId'>): string =>
  typeof naming === 'string' ? naming : naming(event.cameraId);

/** True on the grid: each mark says its camera, as the one camera of the single view need not. */
export const namesEach = (naming: CameraNaming): boolean => typeof naming !== 'string';
