/*
 * Its own file: the top bar's health details use it too, and must not bring the settings screens
 * into the first load.
 */

/** Writes bytes as a person reads them: "1.2 TB", "640 GB". */
export function formatBytes(bytes: number): string {
  if (bytes >= 1e12) return `${(Math.round(bytes / 1e11) / 10).toString()} TB`;
  return `${Math.round(bytes / 1e9).toString()} GB`;
}
