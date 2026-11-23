import targetsFile from './settings-targets.json';

/*
 * The places a module may contribute settings to (manifest schema 2). The list is the contract's,
 * `src/Bullseye.Contracts/settings-targets.json`; this folder keeps a copy the .NET tests hold
 * equal to it, since the web build sees only `web/`. A `ModuleSettings` slot is drawn at each.
 */

/**
 * `page`: a card at the end of the page. `card`: rows at the end of that card. `camera`: rows in
 * that group of a camera's panel, at the camera layer. `module`: the module's own tab on Intelligence.
 */
export type SettingsTargetKind = 'page' | 'card' | 'camera' | 'module';

export interface SettingsTarget {
  id: string;
  kind: SettingsTargetKind;
  /** The settings section it is in: `general`, `intelligence`, `cameras`. */
  section: string;
  /** Where it is, as a breadcrumb: "Intelligence", "Camera panels › Detection". */
  place: string;
  /** The words of a link to it, with no arrow after them: "Detection settings". */
  link: string;
}

export const SETTINGS_TARGETS: readonly SettingsTarget[] = targetsFile.targets as SettingsTarget[];

/** The target with this id, or undefined for one this app does not know. */
export const targetOf = (id: string): SettingsTarget | undefined =>
  SETTINGS_TARGETS.find((target) => target.id === id);

/** The layer a target's rows are set at: a camera group's are the camera's. */
export const layerOf = (target: SettingsTarget): 'global' | 'camera' =>
  target.kind === 'camera' ? 'camera' : 'global';

/** The targets in a settings section: what its page's Save bar owns rows of. */
export const targetsIn = (section: string): readonly SettingsTarget[] =>
  SETTINGS_TARGETS.filter((target) => target.section === section);
