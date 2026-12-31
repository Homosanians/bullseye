/*
 * The mock's access tokens, kept apart from mock.ts as mockModes.ts is. It serves the routes from memory with the server's rules
 * (`AccessTokensApi`): a name of its own, rights that hold what they need, cameras only for a token that reads, and a key that is
 * in the answer that made the token and nowhere else. No program calls the mock: a test says when a token was used
 * (`MockControlPlane.useAccessToken`), and a demo can have each new token used after a while (`?tokenUsed=<ms>`), or refused
 * (`?tokenRefused=<ms>`).
 */
import {
  ACCESS_RIGHTS,
  ACCESS_TOKEN_NAME_MAX,
  ACCESS_TOKENS_ROUTES,
  PROBLEM_FORBIDDEN,
  PROBLEM_NOT_FOUND,
  PROBLEM_VALIDATION,
  type AccessRight,
  type AccessToken,
  type AccessTokenCreated,
  type AccessTokenRequest,
  type ApiRoutes,
  type AuditEntryModel,
  type AUDIT_ACTIONS,
  type FieldError,
  type Me,
  type ProblemDetails,
} from './types';

type Answer<Body> =
  | { kind: 'ok'; status: 200 | 201 | 202 | 204; body: Body }
  | { kind: 'problem'; problem: ProblemDetails };

export type AccessTokensHandlers = {
  [Key in (typeof ACCESS_TOKENS_ROUTES)[number]]: (
    request: ApiRoutes[Key]['request'],
    id: string,
    query: URLSearchParams,
  ) => Answer<ApiRoutes[Key]['response']>;
};

/** A line of the audit log about what a token did, for the demo. */
export interface MockTokenLine {
  minutesAgo: number;
  action: (typeof AUDIT_ACTIONS)[number];
  name: string;
  description: string;
  outcome: AuditEntryModel['outcome'];
}

const MINUTE_MS = 60_000;
const DAY_MS = 86_400_000;

/** What each right needs beside it, as the server's `TokenRightRules`. */
const NEEDS: Partial<Record<AccessRight, AccessRight>> = {
  images: 'read',
  names: 'read',
  switch_mode: 'see_mode',
};

const randomBytes = (count: number) => crypto.getRandomValues(new Uint8Array(count));
const randomHex = (count: number) =>
  Array.from(randomBytes(count), (byte) => byte.toString(16).padStart(2, '0')).join('');
/** A key as the server writes one: its mark, 32 random bytes and their check. */
const randomKey = () =>
  `bse_${btoa(String.fromCharCode(...randomBytes(32)))
    .replace(/\+/g, '-')
    .replace(/\//g, '_')
    .replace(/=+$/, '')}${randomHex(3)}`;

const ok = <Body>(status: 200 | 201 | 204, body: Body): Answer<Body> => ({
  kind: 'ok',
  status,
  body,
});
const problem = (status: number, title: string, extra: Partial<ProblemDetails> = {}) =>
  ({
    kind: 'problem',
    problem: { type: 'about:blank', title, status, ...extra },
  }) satisfies Answer<never>;
const forbidden = () => problem(403, 'You may not do this', { type: PROBLEM_FORBIDDEN });
const missing = () => problem(404, 'The token was not found', { type: PROBLEM_NOT_FOUND });
const invalid = (errors: FieldError[]) =>
  problem(422, 'Some values are not valid', { type: PROBLEM_VALIDATION, errors });

const TAKEN: FieldError = {
  path: 'name',
  message: 'A token with this name exists. Choose another name.',
};

/** One token of each kind: with the mode, soon at its end and refused once, of the mode alone, and expired. */
function demoTokens(now: number): AccessToken[] {
  const at = (ms: number) => new Date(now + ms).toISOString();
  const made = { createdBy: 'Admin', replacedBy: null, refused: null };
  return [
    {
      ...made,
      id: 'a1'.repeat(16),
      name: 'Home automation',
      rights: ['read', 'see_mode', 'switch_mode'],
      cameras: null,
      created: at(-DAY_MS),
      expires: at(364 * DAY_MS),
      lastUsed: at(-2 * MINUTE_MS),
    },
    {
      ...made,
      id: 'b2'.repeat(16),
      name: 'Gate opener',
      rights: ['read', 'images', 'names'],
      cameras: ['gate'],
      created: at(-356 * DAY_MS),
      expires: at(9 * DAY_MS),
      lastUsed: at(-6 * MINUTE_MS),
      refused: { right: 'see_mode', at: at(-DAY_MS) },
    },
    {
      ...made,
      id: 'c3'.repeat(16),
      name: 'Door keypad',
      rights: ['see_mode', 'switch_mode'],
      cameras: null,
      created: at(-40 * DAY_MS),
      expires: null,
      lastUsed: at(-3 * DAY_MS),
    },
    {
      ...made,
      id: 'd4'.repeat(16),
      name: 'Old dashboard',
      rights: ['read', 'images'],
      cameras: null,
      created: at(-60 * DAY_MS),
      expires: at(-30 * DAY_MS),
      lastUsed: at(-31 * DAY_MS),
    },
  ];
}

const DEMO_LINES: readonly MockTokenLine[] = [
  {
    minutesAgo: 2,
    action: 'switched_mode',
    name: 'Home automation',
    description: 'Home automation switched the mode to Away.',
    outcome: 'done',
  },
  {
    minutesAgo: 24 * 60,
    action: 'access_refused',
    name: 'Gate opener',
    description: 'Gate opener tried to see the mode and was refused.',
    outcome: 'refused',
  },
];

export function createMockAccessTokens({
  now,
  me,
  cameraIds,
  demo,
  usedAfterMs,
  refusedAfterMs,
}: {
  now: number;
  /** The signed-in user (`mockPhase1b`'s). */
  me: () => Me;
  cameraIds: () => string[];
  /** Starts with the demo's tokens; none otherwise, as on the first run. */
  demo: boolean;
  /** A token is first used this long after it was made; null for only when a test says so. */
  usedAfterMs: number | null;
  /** The program of a new token asks for the mode, which it may not see, this long after; null for only when a test says so. */
  refusedAfterMs: number | null;
}): {
  handlers: AccessTokensHandlers;
  /** What the demo's tokens did, for the audit log. */
  lines: readonly MockTokenLine[];
  nameOf: (id: string) => string | null;
  use: (id: string) => void;
  refuse: (id: string, right: AccessRight) => void;
} {
  let tokens: AccessToken[] = demo ? demoTokens(now) : [];

  const copy = (token: AccessToken): AccessToken => ({
    ...token,
    rights: [...token.rights],
    cameras: token.cameras === null ? null : [...token.cameras],
  });
  const endOf = (days: number | null) =>
    days === null ? null : new Date(Date.now() + days * DAY_MS).toISOString();
  const nameTaken = (name: string, except: string | null) =>
    tokens.some((each) => each.id !== except && each.name.toLowerCase() === name.toLowerCase());

  function errorsOf(request: AccessTokenRequest): FieldError[] {
    const errors: FieldError[] = [];
    const name = request.name.trim();
    if (name.length === 0 || name.length > ACCESS_TOKEN_NAME_MAX) {
      errors.push({
        path: 'name',
        message: `Give the token a name of 1 to ${String(ACCESS_TOKEN_NAME_MAX)} characters.`,
      });
    }
    const { rights } = request;
    if (rights.some((right) => !ACCESS_RIGHTS.includes(right))) {
      errors.push({ path: 'rights', message: 'One of these rights does not exist.' });
    } else if (rights.length === 0) {
      errors.push({ path: 'rights', message: 'Choose what the token may do.' });
    } else if (
      rights.some((right) => {
        const need = NEEDS[right];
        return need !== undefined && !rights.includes(need);
      })
    ) {
      errors.push({
        path: 'rights',
        message:
          'Pictures and names need reading events too, and switching the mode needs seeing it.',
      });
    }
    if (rights.includes('read') && request.cameras !== null) {
      if (request.cameras.length === 0) {
        errors.push({ path: 'cameras', message: 'Choose at least one camera, or all of them.' });
      } else if (request.cameras.some((id) => !cameraIds().includes(id))) {
        errors.push({ path: 'cameras', message: 'One of these cameras does not exist.' });
      }
    }
    return errors;
  }

  function make(request: AccessTokenRequest): AccessTokenCreated {
    const token: AccessToken = {
      id: randomHex(16),
      name: request.name.trim(),
      rights: ACCESS_RIGHTS.filter((right) => request.rights.includes(right)),
      cameras: request.rights.includes('read') ? request.cameras : null,
      createdBy: me().name,
      created: new Date().toISOString(),
      expires: endOf(request.expiresInDays),
      lastUsed: null,
      replacedBy: null,
      refused: null,
    };
    tokens.push(token);
    return { token: copy(token), key: randomKey() };
  }

  const handlers: AccessTokensHandlers = {
    'GET access-tokens': () => {
      if (!me().isAdmin) return forbidden();
      if (usedAfterMs !== null) {
        for (const token of tokens) {
          const first = Date.parse(token.created) + usedAfterMs;
          if (token.lastUsed === null && first <= Date.now())
            token.lastUsed = new Date(first).toISOString();
        }
      }
      if (refusedAfterMs !== null) {
        for (const token of tokens) {
          const first = Date.parse(token.created) + refusedAfterMs;
          if (token.refused === null && !token.rights.includes('see_mode') && first <= Date.now())
            token.refused = { right: 'see_mode', at: new Date(first).toISOString() };
        }
      }
      return ok(200, { items: tokens.map(copy) });
    },
    'POST access-tokens': (request) => {
      if (!me().isAdmin) return forbidden();
      const errors = errorsOf(request);
      if (errors.length > 0) return invalid(errors);
      if (nameTaken(request.name.trim(), null)) return invalid([TAKEN]);
      return ok(201, make(request));
    },
    'PUT access-tokens/{tokenId}/expiry': (request, id) => {
      if (!me().isAdmin) return forbidden();
      const token = tokens.find((each) => each.id === id);
      if (token === undefined) return missing();
      token.expires = endOf(request.expiresInDays);
      token.replacedBy = null;
      return ok(200, copy(token));
    },
    'POST access-tokens/{tokenId}/replacement': (request, id) => {
      if (!me().isAdmin) return forbidden();
      const errors = errorsOf(request);
      if (errors.length > 0) return invalid(errors);
      const old = tokens.find((each) => each.id === id);
      if (old === undefined) return missing();
      if (nameTaken(request.name.trim(), id)) return invalid([TAKEN]);
      if (request.oldStops === 'now') {
        tokens = tokens.filter((each) => each.id !== id);
        return ok(201, make(request));
      }
      old.name = `${old.name} (old)`;
      const inADay = Date.now() + DAY_MS;
      if (old.expires === null || Date.parse(old.expires) > inADay)
        old.expires = new Date(inADay).toISOString();
      const made = make(request);
      old.replacedBy = made.token.id;
      return ok(201, made);
    },
    'DELETE access-tokens/{tokenId}': (_request, id) => {
      if (!me().isAdmin) return forbidden();
      if (!tokens.some((each) => each.id === id)) return missing();
      tokens = tokens.filter((each) => each.id !== id);
      return ok(204, undefined);
    },
  };

  return {
    handlers,
    lines: demo ? DEMO_LINES : [],
    nameOf: (id) => tokens.find((each) => each.id === id)?.name ?? null,
    use: (id) => {
      const token = tokens.find((each) => each.id === id);
      if (token !== undefined) token.lastUsed = new Date().toISOString();
    },
    refuse: (id, right) => {
      const token = tokens.find((each) => each.id === id);
      if (token !== undefined) token.refused = { right, at: new Date().toISOString() };
    },
  };
}
