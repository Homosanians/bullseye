import type { SettingsScope } from './useSettingsScope';

/** The settings the Updates card edits: the version check, its channel and how often it asks. Global only. */
export const UPDATES_PATHS = ['updates.check', 'updates.channel', 'updates.check_interval'] as const;

/** Settings › System › Updates (release plumbing Task 9): not drawn yet. */
export function UpdatesCard(_props: { scope: SettingsScope }) {
  return null;
}
