import js from '@eslint/js';
import prettier from 'eslint-config-prettier';
import jsxA11y from 'eslint-plugin-jsx-a11y';
import reactHooks from 'eslint-plugin-react-hooks';
import { defineConfig, globalIgnores } from 'eslint/config';
import globals from 'globals';
import tseslint from 'typescript-eslint';
import { savingFieldsRule } from './scripts/savingFieldsRule.js';

const TRANS_BAN = {
  name: 'react-i18next',
  importNames: ['Trans'],
  message:
    'No <Trans>: a translated string would become markup. Use t() and React elements around it.',
};

const EVENT_READS_MESSAGE =
  'Event views read events only through useLiveEventQuery (events/liveEvents.ts), which also hears the events socket and reads again after it comes back.';

/** The socket and the bare reads behind the shared live hook: no view takes them past it. */
const LIVE_EVENTS_BAN = {
  regex: 'events/(eventChannel|liveEvents)$',
  importNames: ['useEventStream', 'eventReaderOf'],
  message: EVENT_READS_MESSAGE,
};

/** No HTML sink in the app (security audit 2026-11-14, finding 6). */
const HTML_SINK_BANS = [
  {
    selector: "JSXAttribute[name.name='dangerouslySetInnerHTML']",
    message: 'No HTML sink: render text as React children (security audit 2026-11-14).',
  },
  {
    selector: "Property[key.name='dangerouslySetInnerHTML']",
    message: 'No HTML sink: render text as React children (security audit 2026-11-14).',
  },
  {
    selector: "Property[key.value='dangerouslySetInnerHTML']",
    message: 'No HTML sink: render text as React children (security audit 2026-11-14).',
  },
  {
    selector:
      'AssignmentExpression > MemberExpression.left[property.name=/^(innerHTML|outerHTML)$/]',
    message: 'No HTML sink: set textContent, or render with React (security audit 2026-11-14).',
  },
  {
    selector:
      'AssignmentExpression > MemberExpression.left[property.value=/^(innerHTML|outerHTML)$/]',
    message: 'No HTML sink: set textContent, or render with React (security audit 2026-11-14).',
  },
  {
    selector: "CallExpression[callee.property.name='insertAdjacentHTML']",
    message: 'No HTML sink: insert elements, not markup (security audit 2026-11-14).',
  },
  {
    selector:
      "CallExpression[callee.object.name='document'][callee.property.name=/^(write|writeln)$/]",
    message: 'No document.write (security audit 2026-11-14).',
  },
  {
    selector: "JSXOpeningElement[name.name='Trans']",
    message:
      'No <Trans>: a translated string would become markup. Use t() and React elements around it.',
  },
];

/**
 * A confirmed action keeps its question open until the server answers. `ConfirmAction` asks for the
 * promise, so the compiler finds an action that gives none; these find one that is dropped with
 * `void` on the way, and a `ConfirmDialog` that starts something and never shows that it runs.
 */
const DROPPED_ANSWER_BANS = [
  {
    selector:
      "JSXOpeningElement[name.name='ConfirmAction'] > JSXAttribute[name.name='onConfirm'] UnaryExpression[operator='void']",
    message:
      'Return the promise: the question stays open, its button busy, until the server answers. (Not seen here: a promise dropped inside a function that is named elsewhere.)',
  },
  {
    selector:
      "JSXOpeningElement[name.name='ConfirmDialog']:not(:has(> JSXAttribute[name.name='busy'])) > JSXAttribute[name.name='onConfirm'] UnaryExpression[operator='void']",
    message:
      'Give the dialog `busy` while the action runs, and close it once the server has answered. (Not seen here: a dialog that has `busy` and is closed before the answer all the same.)',
  },
];

const STEP_MESSAGE =
  'Change the address with navigate or replaceAddress (navigation.ts): they ask about what is not saved, and count the step, so that a refused Back goes back the right way.';

/** The history's steps are counted in navigation.ts: none is made past it. */
const STEP_BANS = [
  {
    selector:
      "AssignmentExpression > MemberExpression.left[property.name='hash'][object.property.name='location']",
    message: STEP_MESSAGE,
  },
  {
    selector:
      "CallExpression[callee.property.name='replace'][callee.object.property.name='location']",
    message: STEP_MESSAGE,
  },
  {
    selector:
      "CallExpression[callee.property.name=/^(pushState|replaceState)$/][callee.object.property.name='history']",
    message: STEP_MESSAGE,
  },
];

const EVENT_NAMES = 'getFeed|listEvents|listEventsPage|searchEvents|eventsSocketUrl';

/**
 * The ways around `no-restricted-properties` (review of PR 454): a read or the socket's address
 * named as a string (`api['getFeed']`, `const name = 'listEvents'`), any computed member of the
 * API client (`api[name]`), and the events socket's path (`new WebSocket('/api/v1/events/stream')`).
 */
const EVENT_BYPASS_BANS = [
  {
    selector: `Literal[value=/^(${EVENT_NAMES})$/]`,
    message: EVENT_READS_MESSAGE,
  },
  {
    selector: `TemplateElement[value.raw=/^(${EVENT_NAMES})$/]`,
    message: EVENT_READS_MESSAGE,
  },
  {
    selector: 'MemberExpression[computed=true][object.name=/^(api|client|apiClient)$/]',
    message: `The API client is read by name only, as api.getSettings(). ${EVENT_READS_MESSAGE}`,
  },
  {
    selector:
      "MemberExpression[computed=true][object.type='MemberExpression'][object.property.name=/^(api|client|apiClient)$/]",
    message: `The API client is read by name only, as api.getSettings(). ${EVENT_READS_MESSAGE}`,
  },
  {
    selector: 'Literal[value=/events\\/stream/]',
    message: EVENT_READS_MESSAGE,
  },
  {
    selector: 'TemplateElement[value.raw=/events\\/stream/]',
    message: EVENT_READS_MESSAGE,
  },
];
export default defineConfig(
  globalIgnores([
    'dist',
    'coverage',
    'playwright-report',
    'playwright-report-full',
    'test-results',
  ]),
  js.configs.recommended,
  tseslint.configs.strictTypeChecked,
  jsxA11y.flatConfigs.recommended,
  reactHooks.configs.flat.recommended,
  {
    languageOptions: {
      globals: { ...globals.browser },
      parserOptions: { projectService: true, tsconfigRootDir: import.meta.dirname },
    },
    rules: {
      '@typescript-eslint/restrict-template-expressions': ['error', { allowNumber: true }],
    },
  },
  {
    files: ['*.js', '*.ts', 'scripts/**', 'e2e/**', 'e2e-full/**'],
    languageOptions: { globals: { ...globals.node } },
  },
  // No HTML sink in the app (security audit 2026-11-14, finding 6): i18next runs with escapeValue false, safe only while every
  // string is a React text node. A translator's string, a camera name or an ONVIF field must never become markup.
  {
    files: ['src/**/*.{ts,tsx}'],
    ignores: ['src/**/*.test.{ts,tsx}', 'src/test/**'],
    rules: {
      'no-restricted-syntax': [
        'error',
        ...HTML_SINK_BANS,
        ...EVENT_BYPASS_BANS,
        ...DROPPED_ANSWER_BANS,
        ...STEP_BANS,
      ],
      'no-restricted-imports': ['error', { paths: [TRANS_BAN], patterns: [LIVE_EVENTS_BAN] }],
    },
  },
  // A form sends, and the person types on: nothing typed meanwhile is lost without a word.
  {
    files: ['src/**/*.tsx'],
    ignores: ['src/**/*.test.tsx', 'src/test/**', 'src/designSystem/**', 'src/**/specimens.tsx'],
    plugins: { bullseye: { rules: { 'saving-fields': savingFieldsRule } } },
    rules: { 'bullseye/saving-fields': 'error' },
  },
  // The one place that makes the steps.
  {
    files: ['src/navigation.ts'],
    rules: {
      'no-restricted-syntax': [
        'error',
        ...HTML_SINK_BANS,
        ...EVENT_BYPASS_BANS,
        ...DROPPED_ANSWER_BANS,
      ],
    },
  },
  // Event views get their data only through the shared live hook (a view that
  // read events itself missed the Dune detection that arrived while it was open). Only
  // events/liveEvents.ts asks the API client for events, and only it opens the events socket.
  {
    files: ['src/**/*.{ts,tsx}'],
    ignores: ['src/**/*.test.{ts,tsx}', 'src/test/**', 'src/api/**', 'src/events/liveEvents.ts'],
    rules: {
      'no-restricted-properties': [
        'error',
        ...EVENT_NAMES.split('|').map((property) => ({
          property,
          message: EVENT_READS_MESSAGE,
        })),
      ],
    },
  },
  {
    files: ['src/events/liveEvents.ts'],
    rules: { 'no-restricted-imports': ['error', { paths: [TRANS_BAN] }] },
  },
  // The client itself, the shared hook's modules and the fake and mocked sockets name the reads
  // and the socket's path; the HTML sink bans still hold there.
  {
    files: [
      'src/api/**',
      'src/events/liveEvents.ts',
      'src/events/eventChannel.ts',
      'src/video/fakes.ts',
      'src/video/mockLive.ts',
    ],
    rules: { 'no-restricted-syntax': ['error', ...HTML_SINK_BANS] },
  },
  // Plain JavaScript files (this config, the scripts) import packages that ship no types.
  { files: ['**/*.js', '**/*.mjs'], extends: [tseslint.configs.disableTypeChecked] },
  prettier,
);
