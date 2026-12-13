import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { describe, expect, test } from 'vitest';

/*
 * The repository is public: nothing tracked carries a private network of ours, a local user's path,
 * a chat quoted in Russian, or the names of the instruction files coding tools read. Other products' names are
 * noOtherProducts.test.ts's. Each scan lists what it found as path:line, so a failure says where.
 *
 * Literals the private-term commit hook refuses are kept here in rot13 or as escapes, so this file adds none.
 */

const ROOT = join(__dirname, '..', '..');

function rot13(text: string): string {
  return text.replace(/[a-z]/gi, (c) => {
    const base = c <= 'Z' ? 65 : 97;
    return String.fromCharCode(((c.charCodeAt(0) - base + 13) % 26) + base);
  });
}

/**
 * Working notes that are never published; this file, which names what it looks for; and the design-system page's
 * bundle, built from web/src, which is scanned.
 */
function exempt(path: string): boolean {
  return (
    path.startsWith('internal/') ||
    path === 'web/src/publicTree.test.ts' ||
    /^design-system\/page\/.*\.js$/.test(path)
  );
}

interface TrackedText {
  readonly path: string;
  readonly lines: readonly string[];
}

let cache: TrackedText[] | null = null;

/** Every tracked text file, exempt ones included: binaries (images, fonts, models) are left out. */
function allTexts(): TrackedText[] {
  if (cache) return cache;
  const paths = execFileSync('git', ['ls-files', '-z'], { cwd: ROOT, maxBuffer: 64 * 1024 * 1024 })
    .toString('utf8')
    .split('\0')
    .filter((path) => path !== '');
  const texts: TrackedText[] = [];
  for (const path of paths) {
    let bytes: Buffer;
    try {
      bytes = readFileSync(join(ROOT, path));
    } catch {
      continue; // deleted in the working tree, not yet in the index
    }
    if (bytes.includes(0)) continue;
    texts.push({ path, lines: bytes.toString('utf8').split('\n') });
  }
  cache = texts;
  return texts;
}

/** The tracked text files a scan reads: not the exempt ones, nor lock files. */
function trackedTexts(): TrackedText[] {
  return allTexts().filter(({ path }) => !exempt(path) && !path.endsWith('package-lock.json'));
}

/** What a scan found, one path:line a line, so a failure prints every hit. */
function scan(
  find: (line: string, path: string) => string | null,
  texts: TrackedText[] = trackedTexts(),
): string {
  const found: string[] = [];
  for (const { path, lines } of texts) {
    lines.forEach((line, index) => {
      const hit = find(line, path);
      if (hit !== null) found.push(`${path}:${index + 1}: ${hit}`);
    });
  }
  return found.join('\n');
}

/* ---------- IPv4 addresses ---------- */

const IPV4 = /(?<![\w.])(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})(?![\w]|\.\d)/g;

/** A dotted quad after one of these is a version (a package, a browser in a user agent), not an address. */
const VERSION_BEFORE = /(?:version\W{0,3}|==|[A-Za-z]\/)$/i;

/**
 * Four-part numbers that are not addresses, wherever they stand: an X.509 object id, standard section numbers, and the
 * version example the tests and docs use.
 */
const NOT_ADDRESSES: ReadonlySet<string> = new Set([
  '2.5.29.30', // the name constraints extension's object id
  '4.2.1.10', // RFC 5280 sections
  '4.2.1.6',
  '1.6.2.1', // ISO 14496-3
  '5.3.3.1', // ISO 14496-15
  '8.3.3.1',
  '7.3.6.1', // ITU-T H.264 and H.265
  '7.3.2.2',
  '7.4.2.2',
  '7.4.3.1',
  '1.2.3.4', // a four-part version, which the release and version checks refuse
]);

/**
 * Public addresses a test needs because the rule under test must call them public: a well-known resolver and the
 * address example.com had. The documentation ranges cannot stand in, since the camera rules accept those.
 */
const KNOWN_PUBLIC: ReadonlySet<string> = new Set(['8.8.8.8', '8.8.0.0', '93.184.216.34']);

/**
 * Files about the address rules themselves, which hold private ranges and the edges of them: the rules and their
 * tests, scanning the local network, the certificate's name constraints, a proxy's trusted networks and the
 * installer's private-address check.
 */
const ADDRESS_RULE_FILES: ReadonlySet<string> = new Set([
  // The diagnostics redactor and its tests: made-up private addresses and home paths it must hide.
  'src/Bullseye.Diagnostics/Redaction/TextPatterns.cs',
  'tests/Bullseye.Tests.Unit/Diagnostics/Redaction/FakeSite.cs',
  'tests/Bullseye.Tests.Unit/Diagnostics/Redaction/LeakScanTests.cs',
  'tests/Bullseye.Tests.Unit/Diagnostics/Redaction/RedactorEdgeTests.cs',
  'tests/Bullseye.Tests.Unit/Diagnostics/Redaction/RedactorReviewTests.cs',
  'tests/Bullseye.Tests.Unit/Diagnostics/Redaction/RedactorTests.cs',
  'src/Bullseye.Control.Host/Hosting/LocalAuthority.cs',
  'src/Bullseye.Security/CameraAddresses.cs',
  'src/Bullseye.Control.Host/Adoption/CameraNetwork.cs',
  'src/Bullseye.Control.Host/Api/DiscoveryApi.cs',
  'src/Bullseye.Control.Host/Notifications/MailTargets.cs',
  'docs/src/content/docs/installation.md',
  'deploy/install.test.sh',
  'tests/Bullseye.Tests.Unit/ControlHost/CameraScanTests.cs',
  'tests/Bullseye.Tests.Unit/ControlHost/CameraNetworkTests.cs',
  'tests/Bullseye.Tests.Unit/ControlHost/OnvifPortsTests.cs',
  'tests/Bullseye.Tests.Unit/ControlHost/CameraAddingSettingsTests.cs',
  'tests/Bullseye.Tests.Unit/ControlHost/DiscoveryStrategyTests.cs',
  'tests/Bullseye.Tests.Unit/ControlHost/ListenSetupTests.cs',
  'tests/Bullseye.Tests.Unit/ControlHost/ModelLibraryTests.cs',
  'tests/Bullseye.Tests.Unit/ControlHost/SmtpMailSenderTests.cs',
  'tests/Bullseye.Tests.Unit/ControlHost/MailApiTests.cs',
  'tests/Bullseye.Tests.Unit/ControlHost/AdoptionApiTests.cs',
  'tests/Bullseye.Tests.Unit/ControlHost/TlsSetupTests.cs',
  'tests/Bullseye.Tests.Unit/Ingest/RtspDialRuleTests.cs',
  'web/src/screens/adoptScan.test.tsx',
  'web/src/screens/cameraCertificates.test.tsx',
  'web/src/screens/scanRanges.ts',
  'web/src/api/mock.ts',
]);

/**
 * The SHA-256 of the owner's /24, its first three octets as "a.b.c": the network itself is written nowhere in the
 * tree, this file included, so only its hash can stand here.
 */
const OWNER_NETWORK_HASH = '0000000000000000000000000000000000000000000000000000000000000000';

/** Three dotted numbers: the /24 part of an address, whole or written as a network ("a.b.c/24"). */
const PREFIX = /(?<![\w.])(\d{1,3}\.\d{1,3}\.\d{1,3})(?!\d)/g;

/** The /24 prefix on this line that hashes to `hash`, or null. */
function ownerNetwork(line: string, hash = OWNER_NETWORK_HASH): string | null {
  if (!/\d\.\d+\.\d/.test(line)) return null;
  for (const match of line.matchAll(PREFIX)) {
    const prefix = match[1] ?? '';
    if (createHash('sha256').update(prefix).digest('hex') === hash) return `${prefix}.`;
  }
  return null;
}

type AddressKind = 'fine' | 'private' | 'public';

function kind(octets: readonly [number, number, number, number]): AddressKind {
  const [a, b, c] = octets;
  if (octets.some((octet) => octet > 255)) return 'fine';
  if (a === 192 && b === 0 && c === 2) return 'fine';
  if (a === 198 && b === 51 && c === 100) return 'fine';
  if (a === 203 && b === 0 && c === 113) return 'fine';
  if (a === 0 || a === 127 || a === 255 || (a >= 224 && a <= 239)) return 'fine';
  if (a === 169 && b === 254 && c === 169 && octets[3] === 254) return 'fine'; // the cloud metadata service
  if (a === 10 || (a === 172 && b >= 16 && b <= 31) || (a === 192 && b === 168)) return 'private';
  if ((a === 100 && b >= 64 && b <= 127) || (a === 169 && b === 254)) return 'private';
  return 'public';
}

function badAddress(line: string, path: string): string | null {
  if (!/\d\.\d+\.\d/.test(line)) return null; // most lines hold no dotted number: skip the full match
  for (const match of line.matchAll(IPV4)) {
    const text = match[0];
    if (VERSION_BEFORE.test(line.slice(0, match.index))) continue;
    if (NOT_ADDRESSES.has(text) || KNOWN_PUBLIC.has(text)) continue;
    if (ownerNetwork(text) !== null) return text; // never, not even in a file about private ranges
    if (ADDRESS_RULE_FILES.has(path)) continue;
    if (kind(match.slice(1, 5).map(Number) as [number, number, number, number]) !== 'fine')
      return text;
  }
  return null;
}

/* ---------- Local paths ---------- */

/**
 * A user's own folder: a Windows profile (also as Git Bash writes it), a Linux home or a macOS one. An API route
 * such as `ptz/home/go` or a stub's `$STUB/home/...` is not one: the folder must start the path.
 */
const USER_PATH = new RegExp(
  [
    String.raw`\b[A-Za-z]:[\\/]+${rot13('Hfref')}[\\/]`,
    String.raw`(?<![\w$}])/[a-z]/${rot13('Hfref')}/`,
    String.raw`(?<![\w$}/.-])/home/[a-z_][\w-]*/`,
    String.raw`(?<![\w$}/.-])/${rot13('Hfref')}/[A-Z][\w-]*/`,
  ].join('|'),
);

/** The SSH deploy script's test: its stub prints a remote home so the test can see the script hide it. */
// The installer's tests, and the diagnostics redactor with its tests: made-up home paths it must hide.
const USER_PATH_FILES: ReadonlySet<string> = new Set([
  'deploy/lan.test.sh',
  'src/Bullseye.Diagnostics/Redaction/TextPatterns.cs',
  'tests/Bullseye.Tests.Unit/Diagnostics/Redaction/FakeSite.cs',
  'tests/Bullseye.Tests.Unit/Diagnostics/Redaction/LeakScanTests.cs',
  'tests/Bullseye.Tests.Unit/Diagnostics/Redaction/RedactorEdgeTests.cs',
  'tests/Bullseye.Tests.Unit/Diagnostics/Redaction/RedactorReviewTests.cs',
  'tests/Bullseye.Tests.Unit/Diagnostics/Redaction/RedactorTests.cs',
]);

/* ---------- Cyrillic in comments and docs ---------- */

const COMMENT_STARTS = ['//', '/*', '*', '<!--', '{/*'];
const HASH_COMMENTS =
  /\.(sh|py|ya?ml|toml|env|example|txt|cfg|conf|ini)$|(^|\/)(Dockerfile|\.gitignore|\.dockerignore)$/;
const PROSE = /\.(md|mdx)$/;

/** The part of a line that is a comment (or the whole line of a Markdown page), or null for code. */
function commentOf(line: string, path: string): string | null {
  if (PROSE.test(path)) return line;
  const trimmed = line.trimStart();
  if (COMMENT_STARTS.some((start) => trimmed.startsWith(start))) return trimmed;
  if (HASH_COMMENTS.test(path) && trimmed.startsWith('#')) return trimmed;
  const inline = line.search(/(?<![:'"`\w])\/\/\s|\/\*/);
  return inline >= 0 ? line.slice(inline) : null;
}

/** Two or more Cyrillic letters in a row: a word. A single letter is a keyboard or plate example, kept. */
const CYRILLIC_WORD = /[\u0400-\u04FF]{2,}/;

/**
 * Files whose comments describe Russian text the product handles: the plates' scripts and folds, the words smart
 * search reads, and a query typed on the Russian layout.
 */
const CYRILLIC_FILES: ReadonlySet<string> = new Set([
  'src/Bullseye.Ai.Domain/Plates/PlateDecoder.Sequence.cs',
  'src/Bullseye.Ai.Domain/Plates/PlateDecoder.cs',
  'src/Bullseye.Ai.Domain/Plates/PlateFormat.cs',
  'src/Bullseye.Ai.Inference/models.json',
  'src/Bullseye.Control.Domain/Tier2/EnrichmentText.cs',
  'src/Bullseye.Control.Domain/SmartSearch/QueryWords.cs',
  'src/Bullseye.Control.Domain/SmartSearch/RelativeFloor.cs',
  'src/Bullseye.Control.Domain/SmartSearch/StrengthWords.cs',
  'docs/src/content/docs/plates.md',
  'tests/Bullseye.Tests.Unit/Ai/PlateReaderChoiceTests.cs',
  'web/src/screens/settings/search/match.ts',
  'web/src/screens/settings/search/SearchResults.tsx',
]);

/**
 * Where Russian text is the subject of the code or its test, so a string may hold it: what the product reads in
 * Russian (plates, smart search, the settings search typed on a Russian layout), the translations and their checks,
 * and tests that a name, a path or a secret outside ASCII survives (a camera's id, an archive's entry, a slug).
 * Every other string is English, or a test of its own.
 */
const CYRILLIC_STRINGS =
  /(?<![a-z])(?:plate|smart_?search|querywords|strengthwords|relativefloor|enrichmenttext|vectorindex|tier2maskandtext|search\/match|searchresults|settingssearch|i18n|locali[sz]ation|catalogs|modulesearch|modulelistsapi|modulemanifest|untrustedtext)/i;

const NON_ASCII_TEXT_TESTS: ReadonlySet<string> = new Set([
  'tests/Bullseye.Tests.Unit/Security/MediaTicketTests.cs', // a camera id outside ASCII signs and reads back
  'tests/Bullseye.Tests.Unit/Security/SecretBoxTests.cs', // a secret outside ASCII seals and opens
  'tests/Bullseye.Tests.Unit/Control/CameraNamingTests.cs', // a camera's name made into an id
  'tests/Bullseye.Tests.Unit/ControlHost/StoredZipWriterTests.cs', // an archive entry's name in UTF-8
  'tests/Bullseye.Tests.Unit/ControlHost/CaseArchiveTests.cs', // a case's name in its archive and slug
  'src/Bullseye.Ai.Inference/models.json', // a reader's character list
  'docs/astro.config.mjs', // the Russian docs' own name in the language picker
]);

/** A Russian word on a line, in a comment where the comment rules allow none, or in code where the string rules do. */
function russianWord(line: string, path: string): string | null {
  if (!CYRILLIC_WORD.test(line)) return null;
  const comment = commentOf(line, path);
  if (comment !== null && !CYRILLIC_FILES.has(path)) {
    const word = comment.match(CYRILLIC_WORD)?.[0];
    if (word !== undefined) return word;
  }
  if (PROSE.test(path) || path.startsWith('locales/')) return null;
  if (CYRILLIC_STRINGS.test(path) || NON_ASCII_TEXT_TESTS.has(path)) return null;
  const code = comment === null ? line : line.slice(0, line.length - comment.length);
  return code.match(CYRILLIC_WORD)?.[0] ?? null;
}

/* ---------- Planning ids ---------- */

/**
 * A citation of a private plan, on any line of any file: comments of every language (SQL's `--` and Python's
 * docstrings included), strings, user-facing refusals and skip messages. A block's task, design decision or question
 * ("1h Task 7", "1k D13", "1f Q4"); a task by its number ("Task 12", "task 88"); a spec's decision ("spec D6"); and a
 * bare decision or question id as an item in parentheses ("(D30)", "(D18, D19)", "(Q2):") or just after a comment's
 * marker ("-- D26", "# Q4", "// D12"). A numbered decision is the ruling scan's, below.
 */
const PLAN_IDS: readonly RegExp[] = [
  /\b\d[a-z] (?:Tasks? \d+|D\d+|Q\d+)/,
  /\b[Tt]asks? \d+[a-z]?\b/,
  /\bspec D\d+/,
  /(?<=[(,;]\s?)[DQ]\d+[a-z]?(?=\s*[,;:)])/,
  /(?<=(?:--|#|\/\/)\s)[DQ]\d+[a-z]?(?=\s*(?:$|[,;:.)]))/,
];

function planId(line: string): string | null {
  for (const pattern of PLAN_IDS) {
    const found = line.match(pattern)?.[0];
    if (found !== undefined) return found;
  }
  return null;
}

/* ---------- Rulings cited by number or date ---------- */

/**
 * A ruling cited by its number ("decision 54", "Decision 12") or by who made it and when ("(owner, 2026-11-23)",
 * "owner 2026-11-23"). The rulings are private notes a reader cannot open, so the code states the reason instead.
 */
const RULING = /\bdecision \d+|\bowner,? ?20\d{2}-\d{2}-\d{2}/i;

function ruling(line: string): string | null {
  return line.match(RULING)?.[0] ?? null;
}

/* ---------- Instruction files ---------- */

const INSTRUCTION_FILES = new RegExp(`\\b(?:${rot13('NTRAGF')}|${rot13('PYNHQR')})\\.md\\b`, 'i');

/* ---------- The scans ---------- */

describe('the public tree', () => {
  test('has no address outside the documentation ranges, but where a file is about private ranges', () => {
    expect(scan(badAddress)).toBe('');
  }, 300_000);

  test("has no user's local path", () => {
    expect(
      scan((line, path) =>
        USER_PATH_FILES.has(path) ? null : (line.match(USER_PATH)?.[0] ?? null),
      ),
    ).toBe('');
  }, 300_000);

  test('has no Russian words in comments, docs or strings, but where the product reads Russian', () => {
    expect(scan(russianWord)).toBe('');
  }, 300_000);

  test('cites no private plan by its task, decision or question number', () => {
    expect(scan((line) => planId(line))).toBe('');
  }, 300_000);

  test('cites no ruling by its decision number or by the owner and a date', () => {
    expect(scan(ruling)).toBe('');
  }, 300_000);

  test('has our private network in no tracked file, this one and the exempt ones included', () => {
    expect(scan((line) => ownerNetwork(line), allTexts())).toBe('');
  }, 300_000);

  test('names no instruction file of a coding tool', () => {
    expect(scan((line) => line.match(INSTRUCTION_FILES)?.[0] ?? null)).toBe('');
  }, 300_000);
});

describe('the scans', () => {
  test('tell addresses from versions and section numbers', () => {
    const hit = (line: string, path = 'web/src/x.ts') => badAddress(line, path);
    expect(
      hit('rtsp://192.0.2.7:554/main, 198.51.100.1, 203.0.113.9, 0.0.0.0, 127.0.0.1'),
    ).toBeNull();
    expect(
      hit('Version="9.0.1.1" Chrome/130.0.0.0 opencv==5.0.0.93 RFC 5280, 4.2.1.10'),
    ).toBeNull();
    expect(hit('H.264 7.4.2.1.1 and 7.3.2.3.1')).toBeNull();
    expect(hit("fill('10.0.8.20')")).toBe('10.0.8.20');
    expect(hit('host 51.15.0.1')).toBe('51.15.0.1');
    expect(hit('192.168.1.5', 'web/src/screens/adoptScan.test.tsx')).toBeNull();
  });

  test("find a network by its /24's hash, with or without its last octet", () => {
    const hash = createHash('sha256').update('10.0.8').digest('hex');
    expect(ownerNetwork("fill('10.0.8.20')", hash)).toBe('10.0.8.');
    expect(ownerNetwork('route 10.0.8.0/24', hash)).toBe('10.0.8.');
    expect(ownerNetwork('route 10.0.8/24', hash)).toBe('10.0.8.');
    expect(ownerNetwork("const net = '10.0.8.';", hash)).toBe('10.0.8.');
    expect(ownerNetwork('10.0.80.1 and 110.0.8.1', hash)).toBeNull();
    expect(ownerNetwork('version 1.2.3.4')).toBeNull();
  });

  test('tell a user folder from a route', () => {
    const user = rot13('Hfref');
    expect(`C:\\${user}\\someone\\x`).toMatch(USER_PATH);
    expect(`/c/${user}/someone/x`).toMatch(USER_PATH);
    expect('cd /home/someone/bullseye').toMatch(USER_PATH);
    expect('POST devices/{id}/ptz/home/go; "$STUB/home/bullseye-lan"').not.toMatch(USER_PATH);
    expect(`api/v1/${user.toLowerCase()}/me`).not.toMatch(USER_PATH);
  });

  test('find planning ids, and leave public decisions alone', () => {
    expect(planId('// The follow (1k D13): its filter')).toBe('1k D13');
    expect(planId('.WithDescription("1h Task 7: the screen")')).toBe('1h Task 7');
    expect(planId('// measured in Task 88')).toBe('Task 88');
    expect(planId('    id TEXT PRIMARY KEY,  -- GlobalIds (D30)')).toBe('D30');
    expect(planId('    ALTER TABLE objects ADD COLUMN away INTEGER;   -- D26')).toBe('D26');
    expect(planId('    threshold = 0.5  # Q4: folded alike')).toBe('Q4');
    expect(planId('  const away = true; // D12: the follow')).toBe('D12');
    expect(planId('[InlineData(704, 576, 640, 544)] // D1 / PAL')).toBeNull();
    expect(planId('-- the tables of search (D18, D19).')).toBe('D18');
    expect(planId('Skip = "not in git (Q2): put them in"')).toBe('Q2');
    expect(planId("'''Smart search (D11; see TRIM below).")).toBe('D11');
    expect(planId('refuse "no line (the compose contract, spec D6)"')).toBe('spec D6');
    expect(planId('// decision 76: one filter')).toBeNull();
    expect(planId('var task = Task.Delay(10); H.264 (ITU-T H.264, 7.4.2.2); a 3D view')).toBeNull();
  });

  test('find rulings cited by number or date', () => {
    expect(ruling('// per decision 54: no vendor branch')).toBe('decision 54');
    expect(ruling('/* Decision 12. The grid */')).toBe('Decision 12');
    expect(ruling('the row (owner, 2026-11-23).')).toBe('owner, 2026-11-23');
    expect(ruling('(`heldWords`, owner 2026-11-09)')).toBe('owner 2026-11-09');
    expect(ruling('# owner, 2026-11-23')).toBe('owner, 2026-11-23');
    expect(ruling('ownerUserId: owner,')).toBeNull();
    expect(ruling('FaceDecisionGate decides; the decision is the gate')).toBeNull();
    expect(ruling('stored on 2026-11-23 by its owner')).toBeNull();
  });

  test('find Russian words in strings outside the files about Russian text', () => {
    const word = 'да';
    expect(russianWord(`const name = '${word}';`, 'web/src/x.test.ts')).toBe(word);
    expect(
      russianWord(`const name = '${word}';`, 'web/src/screens/settings/search/match.ts'),
    ).toBeNull();
    expect(russianWord(`"key": "${word}"`, 'locales/ru/core.json')).toBeNull();
    expect(russianWord(`const name = '${word}';`, 'web/src/templates/x.ts')).toBe(word);
    expect(russianWord(`const name = '${word}';`, 'web/src/modules/plates/x.ts')).toBeNull();
  });

  test('find Russian words only in comments', () => {
    const word = '\u0434\u0430';
    expect(commentOf(`  // owner: "${word}"`, 'web/src/x.ts')).not.toBeNull();
    expect(commentOf(`const query = '${word}';`, 'web/src/x.ts')).toBeNull();
    expect(commentOf(`- owner: "${word}"`, 'docs/x.md')).not.toBeNull();
    expect('Russian "\u0434"').not.toMatch(CYRILLIC_WORD);
    expect(word).toMatch(CYRILLIC_WORD);
  });
});
