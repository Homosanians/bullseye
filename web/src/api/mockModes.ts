/*
 * The mock's Home and Away routes (modes plan, Task 2), kept apart from mock.ts as mockPhase1j.ts
 * is. It serves the four routes from memory with the server's rules (`ModeClock`, `ModesApi`):
 * no schedule is Home all week; a switch holds until the schedule changes or until someone
 * changes it; the hours are read on the box's clock (`time.zone`). Who may switch is the 1b mock's
 * own signed-in user, passed in: `?as=view` (View only) is refused with 403.
 *
 * It reads the real clock (`Date.now()`), so the demo's mode changes on the hour as the server's does.
 */
import {
  MODE_IDS,
  MODE_SCHEDULE_HOURS,
  MODE_SETTING_PATHS,
  MODE_TOKEN_NAME_MAX,
  MODES_ROUTES,
  PROBLEM_FORBIDDEN,
  PROBLEM_NOT_FOUND,
  PROBLEM_VALIDATION,
  type ApiRoutes,
  type FieldError,
  type Me,
  type ModeHold,
  type ModeSettingValues,
  type ModeToken,
  type ModesView,
  type ProblemDetails,
  type FilterConditions,
  type SavedFilter,
} from './types';
import {
  ANY_PERSON_NAME,
  anyPersonConditions,
  findSuggested,
  PERIMETER_NAME,
  perimeterConditions,
} from '../filters/suggestedFilters';

type Answer<Body> =
  | { kind: 'ok'; status: 200 | 201 | 202 | 204; body: Body }
  | { kind: 'problem'; problem: ProblemDetails };

export type ModesHandlers = {
  [Key in (typeof MODES_ROUTES)[number]]: (
    request: ApiRoutes[Key]['request'],
    id: string,
    query: URLSearchParams,
  ) => Answer<ApiRoutes[Key]['response']>;
};

const HOUR_MS = 3_600_000;

function randomBytes(count: number): Uint8Array {
  return crypto.getRandomValues(new Uint8Array(count));
}

function randomHex(count: number): string {
  return Array.from(randomBytes(count), (byte) => byte.toString(16).padStart(2, '0')).join('');
}

function randomBase64Url(count: number): string {
  return btoa(String.fromCharCode(...randomBytes(count)))
    .replace(/\+/g, '-')
    .replace(/\//g, '_')
    .replace(/=+$/, '');
}
const WEEKDAYS = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'];

const ok = <Body>(body: Body): Answer<Body> => ({ kind: 'ok', status: 200, body });
const problem = (status: number, title: string, extra: Partial<ProblemDetails> = {}) =>
  ({
    kind: 'problem',
    problem: { type: 'about:blank', title, status, ...extra },
  }) satisfies Answer<never>;
const forbidden = () =>
  problem(403, 'You may not do this', {
    type: PROBLEM_FORBIDDEN,
    detail: 'Your account may not switch the mode.',
  });
const invalid = (errors: FieldError[]) =>
  problem(422, 'Some values are not valid', { type: PROBLEM_VALIDATION, errors });

/** The hour of the week (Monday 00:00 is 0) at `at` on the clock of `zone`. */
function hourOfWeek(at: number, zone: string): number {
  let parts: Intl.DateTimeFormatPart[];
  try {
    parts = new Intl.DateTimeFormat('en-US', {
      timeZone: zone,
      weekday: 'short',
      hour: '2-digit',
      hourCycle: 'h23',
    }).formatToParts(at);
  } catch {
    parts = new Intl.DateTimeFormat('en-US', {
      weekday: 'short',
      hour: '2-digit',
      hourCycle: 'h23',
    }).formatToParts(at);
  }
  const day = WEEKDAYS.indexOf(parts.find((part) => part.type === 'weekday')?.value ?? 'Mon');
  const hour = Number(parts.find((part) => part.type === 'hour')?.value ?? 0);
  return Math.max(0, day) * 24 + (hour % 24);
}

export function createMockModes({
  me,
  zone,
  suggested,
}: {
  /** The signed-in user (the 1b mock's). */
  me: () => Me;
  /** The box's `time.zone`. */
  zone: () => string;
  /**
   * Set up as suggested's reach into the mock's filters: the filters I see, and one made public
   * with the caller subscribed (and a `keep_footage` rule); null when it was not made.
   */
  suggested: {
    cameraIds: () => string[];
    list: () => SavedFilter[];
    make: (name: string, conditions: FilterConditions, keepsFootage: boolean) => string | null;
  };
}): { handlers: ModesHandlers } {
  let schedule: string[] | null = null;
  let manual: ModesView['manual'] = null;
  /** The Home Assistant mode tokens (`modes/tokens`), oldest first: none on the first run. */
  const tokens: ModeToken[] = [];
  /** Each mode's own values (`settings/modes/{modeId}`): none on the first run. */
  const modeValues = new Map<string, ModeSettingValues>();
  const knownMode = (id: string) => (MODE_IDS as readonly string[]).includes(id);
  const noMode = () =>
    problem(404, 'The mode was not found', {
      type: PROBLEM_NOT_FOUND,
      detail: 'There is no such mode.',
    });

  const scheduled = (at: number) => schedule?.[hourOfWeek(at, zone())] ?? 'home';

  /** The first hour after `from` at which the schedule moves to another mode, or null. */
  const changeAfter = (from: number): number | null => {
    if (schedule === null) return null;
    const mode = scheduled(from);
    let at = Math.floor(from / HOUR_MS) * HOUR_MS + HOUR_MS;
    for (let step = 0; step < MODE_SCHEDULE_HOURS; step++, at += HOUR_MS) {
      if (scheduled(at) !== mode) return at;
    }
    return null;
  };

  const view = (): ModesView => {
    const now = Date.now();
    let active: ModesView['active'] = { mode: scheduled(now), reason: 'schedule', until: null };
    if (manual !== null) {
      if (manual.hold === 'indefinite') {
        active = { mode: manual.mode, reason: 'manual_held', until: null };
      } else {
        const end = changeAfter(Date.parse(manual.setAt));
        if (end === null) {
          active = { mode: manual.mode, reason: 'manual_no_scheduled_change', until: null };
        } else if (end > now) {
          active = {
            mode: manual.mode,
            reason: 'manual_until',
            until: new Date(end).toISOString(),
          };
        } else {
          // The hold ended: the schedule decides again.
          manual = null;
        }
      }
    }
    const next = changeAfter(now);
    return {
      active,
      modes: MODE_IDS.map((id) => ({ id, builtIn: true })),
      schedule: schedule === null ? null : [...schedule],
      manual,
      nextChange: next === null ? null : new Date(next).toISOString(),
    };
  };

  const maySwitch = () => {
    const user = me();
    return user.isAdmin || user.permissions.includes('switchMode');
  };

  const handlers: ModesHandlers = {
    'GET modes': () => ok(view()),
    'PUT modes/active': (request) => {
      if (!maySwitch()) return forbidden();
      const errors: FieldError[] = [];
      if (!(MODE_IDS as readonly string[]).includes(request.mode)) {
        errors.push({ path: 'mode', message: `Choose one of: ${MODE_IDS.join(', ')}.` });
      }
      // Typed, but a request may send anything: checked as the server checks it.
      const asked: string = request.hold;
      const hold: ModeHold | null = asked === 'schedule' || asked === 'indefinite' ? asked : null;
      if (hold === null) errors.push({ path: 'hold', message: 'Choose schedule or indefinite.' });
      if (errors.length > 0 || hold === null) return invalid(errors);
      const user = me();
      manual = {
        mode: request.mode,
        setAt: new Date().toISOString(),
        hold,
        by: { kind: 'user', id: user.id, name: user.name },
      };
      return ok(view());
    },
    'DELETE modes/active': () => {
      if (!maySwitch()) return forbidden();
      manual = null;
      return ok(view());
    },
    'PUT modes/schedule': (request) => {
      if (!me().isAdmin) return forbidden();
      const hours = request.hours;
      if (hours !== null) {
        if (hours.length !== MODE_SCHEDULE_HOURS) {
          return invalid([
            { path: 'hours', message: `Give ${String(MODE_SCHEDULE_HOURS)} hours.` },
          ]);
        }
        const unknown = hours.findIndex((id) => !(MODE_IDS as readonly string[]).includes(id));
        if (unknown >= 0) {
          return invalid([
            {
              path: `hours[${String(unknown)}]`,
              message: `Choose one of: ${MODE_IDS.join(', ')}.`,
            },
          ]);
        }
      }
      schedule = hours === null ? null : [...hours];
      return ok(view());
    },
    'GET settings/modes/{modeId}': (_request, id) => {
      if (!me().isAdmin) return forbidden();
      if (!knownMode(id)) return noMode();
      return ok({ mode: id, values: { ...modeValues.get(id) } });
    },
    'PUT settings/modes/{modeId}': (request, id) => {
      if (!me().isAdmin) return forbidden();
      if (!knownMode(id)) return noMode();
      // Typed, but a request may send anything: checked as the server checks it.
      const values: Record<string, unknown> = request.values;
      const errors: FieldError[] = Object.entries(values).flatMap(([path, value]) =>
        !(MODE_SETTING_PATHS as readonly string[]).includes(path)
          ? [{ path, message: `Only ${MODE_SETTING_PATHS.join(', ')} varies by mode.` }]
          : typeof value !== 'boolean'
            ? [{ path, message: 'Give true or false.' }]
            : [],
      );
      if (errors.length > 0) return invalid(errors);
      modeValues.set(id, { ...request.values });
      return ok({ mode: id, values: { ...request.values } });
    },
    'GET modes/tokens': () => {
      if (!me().isAdmin) return forbidden();
      return ok({ items: tokens.map((token) => ({ ...token })) });
    },
    'POST modes/tokens': (request) => {
      if (!me().isAdmin) return forbidden();
      // Typed, but a request may send anything: checked as the server checks it.
      const asked: unknown = request.name;
      const name = typeof asked === 'string' ? asked.trim() : '';
      if (name.length === 0 || name.length > MODE_TOKEN_NAME_MAX) {
        return invalid([
          {
            path: 'name',
            message: `Give the token a name of 1 to ${String(MODE_TOKEN_NAME_MAX)} characters, such as Home Assistant.`,
          },
        ]);
      }
      if (tokens.some((token) => token.name.toLowerCase() === name.toLowerCase())) {
        return invalid([
          { path: 'name', message: 'A token with this name exists. Choose another name.' },
        ]);
      }
      const token: ModeToken = {
        id: randomHex(16),
        name,
        createdBy: me().name,
        created: new Date().toISOString(),
        lastUsed: null,
      };
      tokens.push(token);
      // 32 random bytes, base64url, as the server makes them; the mock keeps no secret.
      return {
        kind: 'ok',
        status: 201,
        body: { token: { ...token }, secret: randomBase64Url(32) },
      };
    },
    'DELETE modes/tokens/{tokenId}': (_request, id) => {
      if (!me().isAdmin) return forbidden();
      const at = tokens.findIndex((token) => token.id === id);
      if (at < 0) {
        return problem(404, 'The token was not found', { type: PROBLEM_NOT_FOUND });
      }
      tokens.splice(at, 1);
      return { kind: 'ok', status: 204, body: undefined };
    },
    'POST modes/suggested': (request) => {
      if (!me().isAdmin) return forbidden();
      // Typed, but a request may send anything: checked as the server checks it.
      const whole: unknown[] = Array.isArray(request.whole) ? request.whole : [];
      const zoned = Object.entries(
        typeof request.zoned === 'object' ? (request.zoned as Record<string, unknown>) : {},
      );
      const found = findSuggested(suggested.list());
      // The perimeter is never guessed: asked for only when it is to be made.
      if (found.perimeter === null && whole.length === 0 && zoned.length === 0) {
        return invalid([
          {
            path: 'whole',
            message: 'Pick the cameras or zones of the perimeter: Bullseye does not guess them.',
          },
        ]);
      }
      const known = suggested.cameraIds();
      const errors: FieldError[] = [
        ...whole.flatMap((id, at) =>
          typeof id === 'string' && known.includes(id)
            ? []
            : [{ path: `whole[${String(at)}]`, message: 'No such camera.' }],
        ),
        ...zoned.flatMap(([id, zones]) =>
          known.includes(id) && Array.isArray(zones) && zones.length > 0
            ? []
            : [
                {
                  path: `zoned.${id}`,
                  message: "Pick at least one of the camera's zones, or its whole picture.",
                },
              ],
        ),
      ];
      if (errors.length > 0) return invalid(errors);
      if (found.perimeter !== null && found.anyPerson !== null) {
        return ok({ filterIds: [found.perimeter.id, found.anyPerson.id], already: true });
      }
      const perimeter =
        found.perimeter?.id ?? suggested.make(PERIMETER_NAME, perimeterConditions(request), false);
      const anyPerson =
        found.anyPerson?.id ?? suggested.make(ANY_PERSON_NAME, anyPersonConditions(), true);
      if (perimeter === null || anyPerson === null) {
        return problem(409, 'The filters were not made', {
          detail: 'A filter of that name is there.',
        });
      }
      // Automatic autotrack per mode, only where the mode has no value yet: Home off, Away on.
      for (const [mode, on] of [
        ['home', false],
        ['away', true],
      ] as const) {
        const values = modeValues.get(mode) ?? {};
        if (values['autotrack.enabled'] === undefined)
          modeValues.set(mode, { ...values, 'autotrack.enabled': on });
      }
      return ok({ filterIds: [perimeter, anyPerson], already: false });
    },
  };
  return { handlers };
}
