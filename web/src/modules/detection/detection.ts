import type { ModuleInfo } from '../../api/types';
import { isReportedOff, useModules } from '../useModules';

/*
 * Object detection (1d) as a module (1f Task 4): its manifest is `manifest.json` here,
 * a copy of the server's. Its code is the core's, since it predates modules, so unlike another
 * module its screens are drawn until the box says it is off everywhere (Q8, literal): the zone
 * editor, its settings rows, the Detections source of the filters and the Intelligence page's
 * detector cards. Its switch is on the Detection tab of Settings › Intelligence, its home while it
 * is off; zones already drawn are kept.
 */

/** The detection module's id, as its manifest names it. */
export const DETECTION = 'detection';

/** Whether detection's screens are drawn: unless the box says detection is off on every camera. */
export const detectionShown = (modules: readonly ModuleInfo[]): boolean =>
  !isReportedOff(modules, DETECTION);

/** Whether detection's screens are drawn here. */
export function useDetectionShown(): boolean {
  return detectionShown(useModules());
}

/** The modules whose screens are drawn: those that are on, and detection unless it is said off. */
export const modulesDrawn = (
  on: ReadonlySet<string>,
  modules: readonly ModuleInfo[],
): ReadonlySet<string> => (detectionShown(modules) ? new Set([...on, DETECTION]) : on);
