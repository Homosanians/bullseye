import { mkdirSync, rmSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { ESLint } from 'eslint';
import tseslint from 'typescript-eslint';
import { afterAll, expect, test } from 'vitest';

/**
 * The lint guard of event reads (so that this can never happen again),
 * tried on the ways around it: each probe is a screen that reads events or opens the events
 * socket past `useLiveEventQuery`, and ESLint must stop every one.
 */

/** The guard's three rules: they read a file on its own, with no type information. */
const GUARD_RULES = new Set([
  'no-restricted-properties',
  'no-restricted-syntax',
  'no-restricted-imports',
]);

const WEB = join(__dirname, '..', '..');
const PROBES = join(WEB, 'src', 'screens', '__eventGuardProbes__');

const probes: Record<string, string> = {
  property: `export const read = (api: ApiClient) => api.getFeed('all');`,
  destructured: `export const read = (api: ApiClient) => { const { listEventsPage } = api; return listEventsPage; };`,
  literalKey: `export const read = (api: ApiClient) => api['searchEvents']({});`,
  constKey: `const name = 'listEvents';\nexport const read = (api: ApiClient) => api[name]({});`,
  variableKey: `export const read = (api: ApiClient, name: keyof ApiClient) => api[name];`,
  socketUrl: `export const open = (api: ApiClient) => new WebSocket(api.eventsSocketUrl());`,
  socketPath: `export const open = () => new WebSocket(\`\${location.origin}/api/v1/events/stream\`);`,
  channel: `import { useEventStream } from '../../events/eventChannel';\nexport const hook = useEventStream;`,
  reader: `import { eventReaderOf } from '../../events/liveEvents';\nexport const reader = eventReaderOf;`,
};

afterAll(() => {
  rmSync(PROBES, { recursive: true, force: true });
});

test('every way past the shared live hook is a lint error', async () => {
  mkdirSync(PROBES, { recursive: true });
  const files = Object.entries(probes).map(([name, body]) => {
    const path = join(PROBES, `${name}.ts`);
    writeFileSync(path, `import type { ApiClient } from '../../api/client';\n${body}\n`);
    return { name, path };
  });
  // The project's own config, but only the guard's rules and no type-aware parsing: the typed
  // rules build the whole program, minutes on a loaded machine, and the guard needs none of it.
  const eslint = new ESLint({
    cwd: WEB,
    overrideConfig: [
      { files: ['src/screens/__eventGuardProbes__/**'], ...tseslint.configs.disableTypeChecked },
    ],
    ruleFilter: ({ ruleId }) => GUARD_RULES.has(ruleId),
  });
  const results = await eslint.lintFiles(files.map((file) => file.path));
  const stopped = Object.fromEntries(
    files.map(({ name, path }) => {
      const messages = results.find((result) => result.filePath === path)?.messages ?? [];
      const rules = messages
        .map((message) => message.ruleId)
        .filter((rule) => rule !== null && GUARD_RULES.has(rule));
      return [name, rules.length > 0];
    }),
  );
  expect(stopped).toEqual(Object.fromEntries(files.map(({ name }) => [name, true])));
  // ESLint loads the whole configuration: seconds alone, past the default limit beside the full suite.
}, 120_000);
