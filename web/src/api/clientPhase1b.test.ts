import { expect, test, vi } from 'vitest';
import {
  ApiError,
  MalformedResponseError,
  createApiClient,
  createShareClient,
  type ApiClient,
} from './client';
import { isMailServer } from './shapes';
import {
  PERMISSIONS,
  PROBLEM_SESSION_REQUIRED,
  PROBLEM_SHARE_NOT_VALID,
  type CameraScopeModel,
} from './types';

/*
 * One test per method of the client in this group: the method, the path, the body and the answer's
 * guard; then the special cases (the share token, the mail password, the events socket).
 */

interface Sent {
  call: string;
  body: unknown;
  headers: Record<string, string>;
}

/** Answers every request with `body` and notes what was sent. */
function recording(status: number, body: unknown) {
  const sent: Sent[] = [];
  return {
    sent,
    fetch: (input: string, init?: RequestInit) => {
      sent.push({
        call: `${init?.method ?? 'GET'} ${input}`,
        body: typeof init?.body === 'string' ? (JSON.parse(init.body) as unknown) : undefined,
        headers: init?.headers as Record<string, string>,
      });
      return Promise.resolve(
        new Response(body === undefined ? null : JSON.stringify(body), {
          status,
          headers: {
            'Content-Type': status < 400 ? 'application/json' : 'application/problem+json',
          },
        }),
      );
    },
  };
}

const SCOPE: CameraScopeModel = { kind: 'allExcept', cameras: [] };
const WHEN = '2026-10-13T12:00:00.000Z';
const USER = {
  id: 'ann',
  name: 'Ann',
  email: null,
  level: 'viewOnly',
  permissions: ['live', 'playback', 'playbackDownload'],
  viewScope: SCOPE,
  editScope: SCOPE,
  status: 'active',
  lastActiveAt: null,
  isYou: false,
};
const INVITE = { link: 'https://box.example.com/#/invite/t', expiresAt: WHEN, emailed: false };
const EVENT = {
  id: 'e1',
  source: 'system',
  kind: 'camera_offline',
  cameraId: 'gate',
  severity: 'error',
  start: WHEN,
  end: null,
  message: 'Gate is offline.',
};
const AUDIT = {
  id: 'a1',
  at: WHEN,
  actorKind: 'user',
  actorName: 'Ann',
  action: 'sign_in',
  outcome: 'done',
  cameraId: null,
  description: 'Ann signed in.',
  count: 1,
};
const TOKEN_AUDIT = {
  ...AUDIT,
  id: 'a2',
  actorKind: 'token',
  actorName: 'Door keypad',
  action: 'switched_mode',
  description: 'Door keypad switched the mode to Away.',
};
const MODULE_AUDIT = {
  ...AUDIT,
  id: 'a3',
  actorKind: 'module',
  actorName: 'Door contact',
  action: 'switched_mode',
  description: 'Door contact switched the mode to Away.',
};
const SWITCHED_BY_MODULE = {
  active: { mode: 'away', reason: 'manual_held', until: null },
  modes: [
    { id: 'home', builtIn: true },
    { id: 'away', builtIn: true },
  ],
  schedule: null,
  manual: {
    mode: 'away',
    hold: 'indefinite',
    setAt: WHEN,
    by: { kind: 'module', id: 'module:1', name: 'Door contact' },
  },
  nextChange: null,
};
const RULES = {
  rules: [
    {
      trigger: 'camera_offline',
      group: 'cameras',
      push: true,
      email: false,
      pushAvailable: true,
      emailAvailable: false,
      unavailableReason: 'No mail server is set.',
      recordedOff: false,
      alertOff: false,
      cameras: 0,
      recordedOffCameras: 0,
      alertOffCameras: 0,
    },
  ],
  cameras: SCOPE,
};
const DEVICE = { id: 'p1', label: 'Phone', createdAt: WHEN, lastDeliveredAt: null, failing: false };
const MAIL = {
  configured: true,
  host: 'mail.example.com',
  port: 587,
  security: 'starttls',
  userName: 'box',
  passwordSet: true,
  fromAddress: 'box@example.com',
};
const MAIL_REQUEST = {
  host: 'mail.example.com',
  port: 587,
  security: 'starttls',
  userName: 'box',
  password: null,
  fromAddress: 'box@example.com',
} as const;
const CLIP = {
  id: 'c1',
  cameraId: 'gate',
  cameraName: 'Gate',
  stream: 'main',
  start: WHEN,
  end: WHEN,
  note: '',
  addedBy: 'Ann',
  addedAt: WHEN,
};
const SHARE = {
  id: 's1',
  createdAt: WHEN,
  expiresAt: WHEN,
  maxViewers: 3,
  viewers: 0,
  state: 'active',
};
const SHARE_CREATED = { share: SHARE, link: 'https://box.example.com/#/share/t' };
const CASE = {
  id: 'k1',
  title: 'Case',
  summary: '',
  status: 'open',
  ownerName: 'Ann',
  createdAt: WHEN,
  updatedAt: WHEN,
  clips: [CLIP],
  shares: [SHARE],
  canShare: true,
};
const CASE_SUMMARY = {
  id: 'k1',
  title: 'Case',
  status: 'open',
  clipCount: 1,
  cameraIds: ['gate'],
  ownerName: 'Ann',
  updatedAt: WHEN,
};
const CLOCK = {
  cameraId: 'gate',
  mode: 'box',
  state: 'in-sync',
  offsetMs: 300,
  measuredAt: WHEN,
  zoneTakenAs: 'posix-rule',
  lastSetAt: null,
  problem: null,
};
const NETWORK = {
  hostname: 'bullseye',
  inContainer: true,
  interfaces: [{ name: 'eth0', up: true, mac: null, addresses: ['192.0.2.10'] }],
  gateways: [],
  dnsServers: [],
  httpsPort: null,
  httpPort: 8080,
  plainHttp: false,
  proxyMode: false,
  basePath: '/',
  trustedProxies: [],
  hostnames: [],
  certificateAddresses: [],
  publicUrl: null,
  certificate: 'local',
  localCa: null,
};
const CHECKS = [{ target: 'pushApple', ok: false, detail: 'No answer within 5 s.' }];
const BOX_TIME = {
  zone: 'Europe/Berlin',
  clockFormat: '24h',
  dateFormat: 'dmy',
  now: WHEN,
  ntp: { server: 'ntp.example.com', state: 'ok', offsetMs: 40, answeredAt: WHEN },
};
const EVENT_PATH = { path: 'pullpoint', state: 'receiving', lastEventAt: null, reason: null };
const SUBSCRIPTION = {
  endpoint: 'https://push.example.com/x',
  keys: { p256dh: 'k', auth: 'a' },
  label: 'Phone',
};
const NEW_CLIP = { cameraId: 'gate', stream: 'main', start: WHEN, end: WHEN } as const;
const TEST_RESULT = { sent: 1, failed: 0, problem: null };
const SIGNED_IN = {
  state: 'signedIn',
  userName: 'Ann',
  me: {
    id: 'ann',
    name: 'Ann',
    email: null,
    level: 'viewOnly',
    permissions: ['live'],
    isAdmin: false,
    mustChangePassword: true,
  },
};

/** The title, the call, the route sent, the body sent, the answer served, the result returned. */
type Row = [string, (client: ApiClient) => Promise<unknown>, string, unknown, unknown, unknown];
const ROWS: Row[] = [
  [
    'changePassword puts both passwords',
    (c) => c.changePassword('old', 'new'),
    'PUT session/password',
    { currentPassword: 'old', newPassword: 'new' },
    undefined,
    undefined,
  ],
  [
    'listUsers reads the list',
    (c) => c.listUsers(),
    'GET users',
    undefined,
    { items: [USER] },
    [USER],
  ],
  [
    'createUser posts the request',
    (c) => c.createUser({ name: 'Ann', level: 'viewOnly', viewScope: SCOPE }),
    'POST users',
    { name: 'Ann', level: 'viewOnly', viewScope: SCOPE },
    { user: USER, invite: INVITE },
    { user: USER, invite: INVITE },
  ],
  [
    'updateUser patches the user',
    (c) => c.updateUser('ann', { disabled: true }),
    'PATCH users/ann',
    { disabled: true },
    USER,
    USER,
  ],
  [
    'deleteUser deletes the user',
    (c) => c.deleteUser('ann'),
    'DELETE users/ann',
    undefined,
    undefined,
    undefined,
  ],
  [
    'reinviteUser posts to the invite',
    (c) => c.reinviteUser('ann'),
    'POST users/ann/invite',
    undefined,
    INVITE,
    INVITE,
  ],
  [
    'setUserPassword puts the new password',
    (c) => c.setUserPassword('ann', 'new-password'),
    'PUT users/ann/password',
    { newPassword: 'new-password' },
    undefined,
    undefined,
  ],
  [
    'inspectInvite posts the token in the body',
    (c) => c.inspectInvite('tok'),
    'POST invites/inspect',
    { token: 'tok' },
    { userName: 'Ann', expiresAt: WHEN },
    { userName: 'Ann', expiresAt: WHEN },
  ],
  [
    'acceptInvite posts the token and password',
    (c) => c.acceptInvite('tok', 'pw'),
    'POST invites/accept',
    { token: 'tok', password: 'pw' },
    undefined,
    undefined,
  ],
  [
    'listEvents sends the query that is set',
    (c) => c.listEvents({ source: 'system', limit: 5, kind: undefined }),
    'GET events?source=system&limit=5',
    undefined,
    { items: [EVENT] },
    [EVENT],
  ],
  [
    'listAudit sends the query that is set',
    (c) => c.listAudit({ actor: 'Ann', outcome: 'refused' }),
    'GET logs/audit?actor=Ann&outcome=refused',
    undefined,
    { items: [AUDIT] },
    [AUDIT],
  ],
  [
    'listAudit reads what an access token did beside what a user did',
    (c) => c.listAudit({}),
    'GET logs/audit',
    undefined,
    { items: [TOKEN_AUDIT, AUDIT] },
    [TOKEN_AUDIT, AUDIT],
  ],
  [
    "a module's line in the log is read",
    (c) => c.listAudit({}),
    'GET logs/audit',
    undefined,
    { items: [MODULE_AUDIT, AUDIT] },
    [MODULE_AUDIT, AUDIT],
  ],
  [
    'getModes reads a switch a module made',
    (c) => c.getModes(),
    'GET modes',
    undefined,
    SWITCHED_BY_MODULE,
    SWITCHED_BY_MODULE,
  ],
  [
    'listEvents with no query sends no question mark',
    (c) => c.listEvents({}),
    'GET events',
    undefined,
    { items: [] },
    [],
  ],
  [
    'getNotificationRules reads the rules',
    (c) => c.getNotificationRules(),
    'GET notifications/rules',
    undefined,
    RULES,
    RULES,
  ],
  [
    'putNotificationRules puts the rules and the cameras',
    (c) => c.putNotificationRules([{ trigger: 'camera_online', push: true, email: false }], SCOPE),
    'PUT notifications/rules',
    { rules: [{ trigger: 'camera_online', push: true, email: false }], cameras: SCOPE },
    RULES,
    RULES,
  ],
  [
    'testNotification posts the channel',
    (c) => c.testNotification('push'),
    'POST notifications/test',
    { channel: 'push' },
    TEST_RESULT,
    TEST_RESULT,
  ],
  [
    'getPushKey returns the key alone',
    (c) => c.getPushKey(),
    'GET notifications/push/key',
    undefined,
    { publicKey: 'BKey', contactSet: true },
    'BKey',
  ],
  [
    'pushContactSet says whether the box has a contact for push',
    (c) => c.pushContactSet(),
    'GET notifications/push/key',
    undefined,
    { publicKey: 'BKey', contactSet: false },
    false,
  ],
  [
    'listPushDevices reads the list',
    (c) => c.listPushDevices(),
    'GET notifications/push/subscriptions',
    undefined,
    { items: [DEVICE] },
    [DEVICE],
  ],
  [
    'addPushDevice posts the subscription',
    (c) => c.addPushDevice(SUBSCRIPTION),
    'POST notifications/push/subscriptions',
    SUBSCRIPTION,
    DEVICE,
    DEVICE,
  ],
  [
    'testPushDevice posts to that device only',
    (c) => c.testPushDevice('p1'),
    'POST notifications/push/subscriptions/p1/test',
    undefined,
    { sent: true, problem: null, device: DEVICE },
    { sent: true, problem: null, device: DEVICE },
  ],
  [
    'removePushDevice deletes by subscription id',
    (c) => c.removePushDevice('p1'),
    'DELETE notifications/push/subscriptions/p1',
    undefined,
    undefined,
    undefined,
  ],
  [
    'getMailServer reads the server',
    (c) => c.getMailServer(),
    'GET notifications/mail',
    undefined,
    MAIL,
    MAIL,
  ],
  [
    'putMailServer puts the request',
    (c) => c.putMailServer(MAIL_REQUEST),
    'PUT notifications/mail',
    MAIL_REQUEST,
    MAIL,
    MAIL,
  ],
  [
    'deleteMailServer deletes it',
    (c) => c.deleteMailServer(),
    'DELETE notifications/mail',
    undefined,
    undefined,
    undefined,
  ],
  [
    'listCases reads the list',
    (c) => c.listCases(),
    'GET cases',
    undefined,
    { items: [CASE_SUMMARY] },
    [CASE_SUMMARY],
  ],
  [
    'createCase posts the title',
    (c) => c.createCase('Case'),
    'POST cases',
    { title: 'Case' },
    CASE,
    CASE,
  ],
  ['getCase reads one case', (c) => c.getCase('k1'), 'GET cases/k1', undefined, CASE, CASE],
  [
    'updateCase patches the case',
    (c) => c.updateCase('k1', { status: 'closed' }),
    'PATCH cases/k1',
    { status: 'closed' },
    CASE,
    CASE,
  ],
  [
    'deleteCase deletes the case',
    (c) => c.deleteCase('k1'),
    'DELETE cases/k1',
    undefined,
    undefined,
    undefined,
  ],
  [
    'addClip posts the clip',
    (c) => c.addClip('k1', NEW_CLIP),
    'POST cases/k1/clips',
    NEW_CLIP,
    CLIP,
    CLIP,
  ],
  [
    'updateClip patches the clip',
    (c) => c.updateClip('k1', 'c1', { note: 'x' }),
    'PATCH cases/k1/clips/c1',
    { note: 'x' },
    CLIP,
    CLIP,
  ],
  [
    'removeClip deletes the clip',
    (c) => c.removeClip('k1', 'c1'),
    'DELETE cases/k1/clips/c1',
    undefined,
    undefined,
    undefined,
  ],
  [
    'createShare posts the length and the viewers',
    (c) => c.createShare('k1', '7d', 2),
    'POST cases/k1/shares',
    { expiresIn: '7d', maxViewers: 2 },
    SHARE_CREATED,
    SHARE_CREATED,
  ],
  [
    'revokeShare deletes the share',
    (c) => c.revokeShare('k1', 's1'),
    'DELETE cases/k1/shares/s1',
    undefined,
    undefined,
    undefined,
  ],
  ['getNetwork reads the facts', (c) => c.getNetwork(), 'GET network', undefined, NETWORK, NETWORK],
  [
    'checkNetwork returns the checks',
    (c) => c.checkNetwork(),
    'POST network/check',
    undefined,
    { checks: CHECKS },
    CHECKS,
  ],
  ['getBoxTime reads the time', (c) => c.getBoxTime(), 'GET time', undefined, BOX_TIME, BOX_TIME],
  [
    'getCameraClock reads the clock at the device',
    (c) => c.getCameraClock('gate'),
    'GET devices/gate/clock',
    undefined,
    CLOCK,
    CLOCK,
  ],
  [
    'syncCameraClock posts to the clock',
    (c) => c.syncCameraClock('gate'),
    'POST devices/gate/clock/sync',
    undefined,
    CLOCK,
    CLOCK,
  ],
  [
    'getCameraEventPath reads the path at the device',
    (c) => c.getCameraEventPath('gate'),
    'GET devices/gate/events',
    undefined,
    EVENT_PATH,
    EVENT_PATH,
  ],
  [
    'getCameraEventPath reads the ONVIF profiles the camera says it offers, when read',
    (c) => c.getCameraEventPath('gate'),
    'GET devices/gate/events',
    undefined,
    { ...EVENT_PATH, profiles: ['S', 'T'] },
    { ...EVENT_PATH, profiles: ['S', 'T'] },
  ],
  [
    'listEventKinds reads the pairs',
    (c) => c.listEventKinds(),
    'GET events/kinds',
    undefined,
    { items: [{ source: 'system', kind: 'camera_offline', class: 'status' }] },
    [{ source: 'system', kind: 'camera_offline', class: 'status' }],
  ],
];

test.each(ROWS)('%s', async (_title, call, route, body, answer, result) => {
  const server = recording(answer === undefined ? 204 : 200, answer);
  const client = createApiClient({ fetch: server.fetch });

  expect(await call(client)).toEqual(result);

  expect(server.sent.map((sent) => sent.call)).toEqual([route.replace(/^(\w+) /, '$1 api/v1/')]);
  expect(server.sent[0]?.body).toEqual(body);
});

test('an answer that is not the shape promised is refused for each new route', async () => {
  const wrong: [(client: ApiClient) => Promise<unknown>, unknown][] = [
    [(c) => c.listUsers(), { items: [{ ...USER, level: 'root' }] }],
    [(c) => c.listEvents({}), { items: [{ ...EVENT, severity: 'fatal' }] }],
    [(c) => c.listAudit({}), { items: [{ ...AUDIT, count: '1' }] }],
    [(c) => c.getNotificationRules(), { ...RULES, rules: [{ ...RULES.rules[0], trigger: 'x' }] }],
    [(c) => c.getCase('k1'), { ...CASE, clips: [{ ...CLIP, stream: 'third' }] }],
    [(c) => c.getNetwork(), { ...NETWORK, interfaces: [{ name: 'eth0' }] }],
    [(c) => c.getBoxTime(), { ...BOX_TIME, dateFormat: 'dm' }],
    [(c) => c.getCameraClock('gate'), { ...CLOCK, state: 'fine' }],
    [(c) => c.getCameraEventPath('gate'), { ...EVENT_PATH, path: 'poll' }],
    [(c) => c.getCameraEventPath('gate'), { ...EVENT_PATH, profiles: 'T' }],
    [(c) => c.listEventKinds(), { items: [{ source: 'system' }] }],
    [
      (c) => c.listEventKinds(),
      { items: [{ source: 'system', kind: 'camera_offline', class: 'telemetry' }] },
    ],
    [(c) => c.getPushKey(), { publicKey: '' }],
  ];

  for (const [call, body] of wrong) {
    const client = createApiClient({ fetch: recording(200, body).fetch });

    await expect(call(client)).rejects.toBeInstanceOf(MalformedResponseError);
  }
});

test('a session answer without me, from an older server, reads as no one', async () => {
  const server = recording(200, { state: 'signedOut', userName: null });

  expect(await createApiClient({ fetch: server.fetch }).getSession()).toEqual({
    state: 'signedOut',
    userName: null,
    me: null,
  });
});

test('a session answer carries the signed-in user, and a malformed one is refused', async () => {
  const good = createApiClient({ fetch: recording(200, SIGNED_IN).fetch });
  const bad = createApiClient({
    fetch: recording(200, { ...SIGNED_IN, me: { id: 'ann' } }).fetch,
  });

  expect((await good.getSession()).me?.mustChangePassword).toBe(true);
  await expect(bad.getSession()).rejects.toBeInstanceOf(MalformedResponseError);
});

test("an admin's session with every permission the server knows signs in, switchMode included", async () => {
  const admin = {
    ...SIGNED_IN,
    me: {
      ...SIGNED_IN.me,
      level: 'full',
      isAdmin: true,
      mustChangePassword: false,
      permissions: [...PERMISSIONS],
    },
  };

  const me = (await createApiClient({ fetch: recording(200, admin).fetch }).getSession()).me;

  expect(PERMISSIONS).toContain('switchMode');
  expect(me?.permissions).toEqual([...PERMISSIONS]);
});

test('a permission name from a newer server is left out, never a reason to refuse the session', async () => {
  const newer = {
    ...SIGNED_IN,
    me: { ...SIGNED_IN.me, permissions: ['live', 'somethingNewer', 'switchMode'] },
  };

  const me = (await createApiClient({ fetch: recording(200, newer).fetch }).getSession()).me;

  expect(me?.permissions).toEqual(['live', 'switchMode']);
});

test('a mail server answer never carries a password', async () => {
  const client = createApiClient({
    fetch: recording(200, { ...MAIL, password: 'made-up-password' }).fetch,
  });

  expect(isMailServer(MAIL)).toBe(true);
  expect(isMailServer({ ...MAIL, password: '' })).toBe(false);
  await expect(client.getMailServer()).rejects.toBeInstanceOf(MalformedResponseError);
});

test('the events socket url is built from the base path like the live socket', () => {
  const client = createApiClient({ baseUrl: 'bullseye/api/v1' });

  expect(client.eventsSocketUrl()).toBe(
    client.liveUrl('gate', 'main').replace('/devices/gate/live/main', '/events/stream'),
  );
  expect(client.eventsSocketUrl()).toMatch(/^ws:\/\/[^/]+\/bullseye\/api\/v1\/events\/stream$/);
});

test('a case download address is relative like every API path', () => {
  expect(createApiClient().caseDownloadUrl('k 1')).toBe('api/v1/cases/k%201/download');
  expect(createApiClient().localCaUrl()).toBe('api/v1/network/ca.crt');
});

test('the share client sends its token in a header and never in the address', async () => {
  const shared = { title: 'Case', summary: '', expiresAt: WHEN, clips: [] };
  const opened = recording(200, shared);
  const listing = recording(200, { items: [] });
  const download = recording(200, { url: 'api/v1/shared/download?ticket=t' });
  const token = 'secret-token';

  await createShareClient(token, { fetch: opened.fetch }).getSharedCase();
  const client = createShareClient(token, { fetch: listing.fetch });
  await client.listSharedSegments('c1');
  await createShareClient(token, { fetch: download.fetch }).requestSharedDownload();

  for (const sent of [...opened.sent, ...listing.sent, ...download.sent]) {
    expect(sent.call).not.toContain(token);
    expect(sent.headers['X-Bullseye-Share']).toBe(token);
  }
  expect(opened.sent.map((sent) => sent.call)).toEqual(['GET api/v1/shared']);
  expect(listing.sent.map((sent) => sent.call)).toEqual(['GET api/v1/shared/clips/c1/segments']);
  expect(client.headers).toEqual({ 'X-Bullseye-Share': token });
  const url = client.sharedSegmentUrl('c1', '2026-10-13T12:00:00Z');
  expect(url).toBe(`api/v1/shared/clips/c1/recordings/${Date.parse('2026-10-13T12:00:00Z')}.mp4`);
  expect(url).not.toContain(token);
});

test('a share download asks for a ticket and returns a same-origin path', async () => {
  const server = recording(200, { url: 'api/v1/shared/download?ticket=t' });
  const client = createShareClient('tok', { fetch: server.fetch });

  expect(await client.requestSharedDownload()).toBe('api/v1/shared/download?ticket=t');
  expect(server.sent.map((sent) => sent.call)).toEqual(['POST api/v1/shared/download']);

  for (const url of [
    'https://elsewhere.example.com/x',
    '//elsewhere.example.com/x',
    '/\\evil.example/x',
    'api/v1\\shared',
    'api/v1/shared/download ?ticket=t',
    'api/v1/shared/download\t?ticket=t',
    'api/v1/shared/download\n',
    'api/v1/shared/\u0000download',
    '',
  ]) {
    const other = createShareClient('tok', { fetch: recording(200, { url }).fetch });

    await expect(other.requestSharedDownload()).rejects.toBeInstanceOf(MalformedResponseError);
  }
});

test('a share that does not work answers its problem, and a 401 does not end a session', async () => {
  const lost = vi.fn();
  const refused = createShareClient('tok', {
    fetch: recording(403, {
      type: PROBLEM_SHARE_NOT_VALID,
      title: 'This link does not work',
      status: 403,
    }).fetch,
    onSessionLost: lost,
  });
  const unauthorised = createShareClient('tok', {
    fetch: recording(401, { type: PROBLEM_SESSION_REQUIRED, title: 'x', status: 401 }).fetch,
    onSessionLost: lost,
  });

  const error: unknown = await refused.getSharedCase().catch((reason: unknown) => reason);
  await unauthorised.getSharedCase().catch(() => undefined);

  expect(error).toBeInstanceOf(ApiError);
  expect((error as ApiError).problem.type).toBe(PROBLEM_SHARE_NOT_VALID);
  expect(lost).not.toHaveBeenCalled();
});
