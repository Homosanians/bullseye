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

/** A line of the audit log that a token did, or that says what was done to one. */
export interface MockTokenLine {
  minutesAgo: number;
  action: (typeof AUDIT_ACTIONS)[number];
  actorKind: 'token' | 'user';
  /** Who did it, by name. */
  name: string;
  /** The token it is about. */
  tokenId: string;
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

/** A token as the mock holds it: whether its maker is active is asked each time. */
type StoredToken = Omit<AccessToken, 'makerActive'>;

/** One token of each kind: with the mode, soon at its end and refused once, of the mode alone, and expired. */
function demoTokens(now: number): StoredToken[] {
  const at = (ms: number) => new Date(now + ms).toISOString();
  const made = { createdBy: 'Admin', createdById: 'you', replacedBy: null, refused: null };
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
    actorKind: 'token',
    name: 'Home automation',
    tokenId: 'a1'.repeat(16),
    description: 'Home automation switched the mode to Away.',
    outcome: 'done',
  },
  {
    minutesAgo: 24 * 60,
    action: 'access_refused',
    actorKind: 'token',
    name: 'Gate opener',
    tokenId: 'b2'.repeat(16),
    description: 'Gate opener was refused GET api/integration/v1/mode: it may not see the mode.',
    outcome: 'refused',
  },
];

/** Those of a second administrator, `cleo`: more than a dialog names one by one. */
const teamTokens = (now: number): StoredToken[] =>
  ['Door panel', 'Hall display', 'Night report', 'Porch light', 'Wall clock'].map((name, at) => ({
    id: `e${String(at)}`.repeat(16),
    name,
    rights: ['see_mode'],
    cameras: null,
    createdBy: 'Cleo',
    createdById: 'cleo',
    created: new Date(now - (at + 2) * DAY_MS).toISOString(),
    expires: new Date(now + (363 - at) * DAY_MS).toISOString(),
    lastUsed: new Date(now - (at + 1) * MINUTE_MS).toISOString(),
    replacedBy: null,
    refused: null,
  }));

/** What each right lets a token do, as the server's audit log says it. */
const RIGHT_WORDS: Record<AccessRight, string> = {
  read: 'read events',
  images: 'see pictures and recordings',
  names: 'be told names',
  see_mode: 'see the mode',
  switch_mode: 'switch the mode',
};

export function createMockAccessTokens({
  now,
  me,
  cameraIds,
  makerActive,
  log,
  demo,
  usedAfterMs,
  refusedAfterMs,
}: {
  now: number;
  /** The signed-in user (`mockPhase1b`'s). */
  me: () => Me;
  cameraIds: () => string[];
  /** Whether that user is an administrator who can sign in. */
  makerActive: (userId: string) => boolean;
  /** Writes a line to the audit log. */
  log: (line: MockTokenLine) => void;
  /** Starts with the demo's tokens, `team` with those of a second administrator too; none otherwise, as on the first run. */
  demo: 'demo' | 'team' | null;
  /** A token is first used this long after it was made; null for only when a test says so. */
  usedAfterMs: number | null;
  /** The program of a new token asks for the mode, which it may not see, this long after; null for only when a test says so. */
  refusedAfterMs: number | null;
}): {
  handlers: AccessTokensHandlers;
  /** What the demo's tokens did, for the audit log. */
  lines: readonly MockTokenLine[];
  /** Ends every token of a user who is deleted or is no administrator any more. */
  revokeMadeBy: (userId: string) => void;
  use: (id: string) => void;
  refuse: (id: string, right: AccessRight) => void;
} {
  let tokens: StoredToken[] = [
    ...(demo === null ? [] : demoTokens(now)),
    ...(demo === 'team' ? teamTokens(now) : []),
  ];
  /** What was done to a token, by whoever is signed in. */
  const done = (token: StoredToken, did: string) => {
    log({
      minutesAgo: 0,
      action: 'settings_changed',
      actorKind: 'user',
      name: me().name,
      tokenId: token.id,
      description: `${me().name} ${did}.`,
      outcome: 'done',
    });
  };
  const made = (token: StoredToken, days: number | null) => {
    const where = !token.rights.includes('read')
      ? ''
      : token.cameras === null
        ? ', on all cameras'
        : token.cameras.length === 1
          ? ', on 1 camera'
          : `, on ${String(token.cameras.length)} cameras`;
    done(
      token,
      `made the access token ${token.name}: ${token.rights.map((right) => RIGHT_WORDS[right]).join(', ')}${where}, ${days === null ? 'with no end' : `for ${String(days)} days`}`,
    );
  };

  const copy = (token: StoredToken): AccessToken => ({
    ...token,
    makerActive: makerActive(token.createdById),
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
    const token: StoredToken = {
      id: randomHex(16),
      name: request.name.trim(),
      rights: ACCESS_RIGHTS.filter((right) => request.rights.includes(right)),
      cameras: request.rights.includes('read') ? request.cameras : null,
      createdBy: me().name,
      createdById: me().id,
      created: new Date().toISOString(),
      expires: endOf(request.expiresInDays),
      lastUsed: null,
      replacedBy: null,
      refused: null,
    };
    tokens.push(token);
    made(token, request.expiresInDays);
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
      done(
        token,
        `changed when the access token ${token.name} stops: ${request.expiresInDays === null ? 'never' : `in ${String(request.expiresInDays)} days`}`,
      );
      return ok(200, copy(token));
    },
    'POST access-tokens/{tokenId}/replacement': (request, id) => {
      if (!me().isAdmin) return forbidden();
      const errors = errorsOf(request);
      if (errors.length > 0) return invalid(errors);
      const old = tokens.find((each) => each.id === id);
      if (old === undefined) return missing();
      if (nameTaken(request.name.trim(), id)) return invalid([TAKEN]);
      done(
        old,
        `replaced the access token ${old.name}. The old one ${request.oldStops === 'now' ? 'was stopped at once' : 'stops in 24 hours at the latest'}`,
      );
      if (request.oldStops === 'now') {
        tokens = tokens.filter((each) => each.id !== id);
        return ok(201, make(request));
      }
      old.name = `${old.name} (old)`;
      const inADay = Date.now() + DAY_MS;
      if (old.expires === null || Date.parse(old.expires) > inADay)
        old.expires = new Date(inADay).toISOString();
      const created = make(request);
      old.replacedBy = created.token.id;
      return ok(201, created);
    },
    'DELETE access-tokens/{tokenId}': (_request, id) => {
      if (!me().isAdmin) return forbidden();
      const token = tokens.find((each) => each.id === id);
      if (token === undefined) return missing();
      done(token, `revoked the access token ${token.name}`);
      tokens = tokens.filter((each) => each.id !== id);
      return ok(204, undefined);
    },
  };

  return {
    handlers,
    lines: demo === null ? [] : DEMO_LINES,
    revokeMadeBy: (userId) => {
      tokens = tokens.filter((each) => each.createdById !== userId);
    },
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
