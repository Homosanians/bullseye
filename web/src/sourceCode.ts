/**
 * Where the source of the running server is published (AGPL section 13: every user of a network
 * server is offered the Corresponding Source of the exact version running). A build-time constant:
 * a fork that runs a modified server sets `VITE_SOURCE_URL` when it builds the web app, so the link
 * points at its own repository (see CONTRIBUTING.md).
 */
export const SOURCE_REPOSITORY_URL: string =
  import.meta.env.VITE_SOURCE_URL?.trim() || 'https://github.com/Homosanians/bullseye';

/** The commit of a version string `X.Y.Z[-pre][+commit]`: 7 to 40 hex digits, else null (`+unknown`, none). */
function commitOf(version: string): string | null {
  const plus = version.indexOf('+');
  if (plus < 0) return null;
  const commit = version.slice(plus + 1);
  return /^[0-9a-f]{7,40}$/.test(commit) ? commit : null;
}

/**
 * The repository at the running commit; at its main branch for a build that has none (a dev build).
 * With no version (before a sign-in, when the server names no build) the repository itself.
 */
export function sourceCodeUrl(
  version: string | null,
  base: string = SOURCE_REPOSITORY_URL,
): string {
  const root = base.replace(/\/+$/, '');
  return version === null ? root : `${root}/tree/${commitOf(version) ?? 'main'}`;
}
