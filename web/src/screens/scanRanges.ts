/*
 * The ranges of a network scan, as the window reads them. The server decides what is allowed
 * (private networks, at most a /16 each and 65536 addresses in all); this only counts addresses
 * for the confirm step and says nothing is wrong that the server would accept.
 */

/** A scan that covers more than one /24 asks first. */
export const SCAN_CONFIRM_ABOVE = 256;

/** The most addresses a scan covers, and the most ranges in a list (the server's limits). */
export const SCAN_MAX_ADDRESSES = 65536;
export const SCAN_MAX_RANGES = 16;

/** What the box does: the connections in flight, the wait for one, and the ports asked of each address. */
export const SCAN_CONNECTIONS = 256;
export const SCAN_CONNECT_SECONDS = 0.3;
export const SCAN_PORTS_PER_ADDRESS = 10;

/** The ranges of a comma-separated list, trimmed; empty entries are dropped. */
export function splitRanges(text: string): string[] {
  return text
    .split(',')
    .map((part) => part.trim())
    .filter((part) => part !== '');
}

/** The addresses of one range such as "10.0.0.0/16" (an address alone is its /24), or null if it is not one. */
export function rangeAddresses(range: string): number | null {
  const match = /^\d{1,3}(?:\.\d{1,3}){3}(?:\/(\d{1,2}))?$/.exec(range);
  if (!match) return null;
  const prefix = match[1] === undefined ? 24 : Number(match[1]);
  return prefix >= 0 && prefix <= 32 ? 2 ** (32 - prefix) : null;
}

/** The addresses a list covers, counting a range named twice once; null when an entry is not a range. */
export function listAddresses(text: string): number | null {
  const ranges = [...new Set(splitRanges(text))];
  if (ranges.length === 0) return null;
  let total = 0;
  for (const range of ranges) {
    const count = rangeAddresses(range);
    if (count === null) return null;
    total += count;
  }
  return total;
}

/** The longest a scan of this many addresses takes: every address asked on every port, all of them silent. */
export function scanSeconds(addresses: number): number {
  return Math.ceil((addresses * SCAN_PORTS_PER_ADDRESS * SCAN_CONNECT_SECONDS) / SCAN_CONNECTIONS);
}

/** "about 13 minutes", "under a minute". */
export function scanTime(addresses: number): string {
  const seconds = scanSeconds(addresses);
  if (seconds < 60) return 'under a minute';
  const minutes = Math.round(seconds / 60);
  return `about ${String(minutes)} ${minutes === 1 ? 'minute' : 'minutes'}`;
}

/** The ranges "Edit ranges" starts from: the box's own /24, then the /24s that hold cameras. */
export function editableRanges(own: string[], cameras: string[]): string {
  return [...new Set([...own.slice(0, 1), ...cameras])].join(', ');
}

/** Why a typed list cannot be scanned, or null. The server has the last word. */
export function rangesProblem(text: string): string | null {
  const ranges = splitRanges(text);
  if (ranges.length === 0) return 'Give at least one network, such as 192.168.1.0/24.';
  if (ranges.length > SCAN_MAX_RANGES) return `Give at most ${String(SCAN_MAX_RANGES)} networks.`;
  const bad = ranges.find((range) => rangeAddresses(range) === null);
  if (bad !== undefined) return `“${bad}” is not a network. Write it as 192.168.1.0/24.`;
  const total = listAddresses(text);
  if (total !== null && total > SCAN_MAX_ADDRESSES) {
    return 'Together the networks may cover at most 65536 addresses (a /16).';
  }
  return null;
}
