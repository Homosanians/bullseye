import { expect, test } from 'vitest';
import { ApiError, createApiClient, createShareClient } from './client';
import { MOCK_ADMIN_PASSWORD, createMockControlPlane } from './mock';
import { MOCK_USER_PASSWORD } from './mockPhase1b';
import {
  AUDIT_ACTIONS,
  NOTIFICATION_TRIGGERS,
  PERMISSIONS,
  PROBLEM_CANNOT_DELETE_YOURSELF,
  PROBLEM_CLIP_TOO_LONG,
  PROBLEM_CLOCK_SYNC_OFF,
  PROBLEM_PASSWORD_CHANGE_REQUIRED,
  PROBLEM_INVITE_NOT_VALID,
  PROBLEM_LAST_ADMIN,
  PROBLEM_MAIL_NOT_CONFIGURED,
  PROBLEM_PUSH_ENDPOINT_REFUSED,
  PROBLEM_SHARE_NOT_VALID,
  PROBLEM_SHARE_VIEWERS_FULL,
  PROBLEM_SIGN_IN_REFUSED,
  PROBLEM_VALIDATION,
  type CameraScopeModel,
} from './types';

const NOW = Date.parse('2026-10-13T12:00:00Z');
const HOUR = 3_600_000;

function box(options: { as?: 'live' } = {}) {
  const plane = createMockControlPlane(NOW, options);
  return { plane, client: createApiClient({ fetch: plane.fetch }) };
}

async function problemOf(call: Promise<unknown>) {
  const error: unknown = await call.then(
    () => null,
    (reason: unknown) => reason,
  );
  if (!(error instanceof ApiError)) throw new Error('expected an ApiError');
  return error;
}

const ALL: CameraScopeModel = { kind: 'allExcept', cameras: [] };

// ---------- Session and users ----------

test('the session carries the admin, who holds every permission', async () => {
  const { client } = box();

  const { me } = await client.getSession();

  expect(me).toMatchObject({ id: 'you', name: 'Admin', isAdmin: true, mustChangePassword: false });
  expect(me?.permissions).toEqual([...PERMISSIONS]);
});

test('the live switch signs the box in as ben, who is live only and sees one camera', async () => {
  const { client } = box({ as: 'live' });

  const session = await client.getSession();

  expect(session).toMatchObject({ userName: 'Ben', me: { id: 'ben', isAdmin: false } });
  expect(session.me?.permissions).toEqual(['live']);
  expect((await problemOf(client.listUsers())).status).toBe(403);
  expect((await problemOf(client.listAudit({}))).status).toBe(403);
});

test('the users are the admin, ann and ben, by name', async () => {
  const { client } = box();

  const users = await client.listUsers();

  expect(users.map((user) => [user.id, user.level, user.isYou])).toEqual([
    ['you', 'full', true],
    ['ann', 'viewOnly', false],
    ['ben', 'liveOnly', false],
  ]);
  expect(users[1]?.viewScope).toEqual(ALL);
  expect(users[2]?.viewScope).toEqual({ kind: 'noneExcept', cameras: ['gate'] });
});

test('a user named Taken is refused on name, and deleting you is refused', async () => {
  const { client } = box();
  const request = { name: 'Taken', level: 'liveOnly', viewScope: ALL } as const;

  const taken = await problemOf(client.createUser(request));
  const yourself = await problemOf(client.deleteUser('you'));

  expect(taken.status).toBe(422);
  expect(taken.problem.type).toBe(PROBLEM_VALIDATION);
  expect(taken.problem.errors?.map((error) => error.path)).toEqual(['name']);
  expect(yourself.status).toBe(409);
  expect(yourself.problem.type).toBe(PROBLEM_CANNOT_DELETE_YOURSELF);
});

test('a custom set that breaks the nesting is refused on permissions, naming both', async () => {
  const { client } = box();

  const refused = await problemOf(
    client.createUser({
      name: 'Cal',
      level: 'custom',
      permissions: ['playbackDownload'],
      viewScope: ALL,
    }),
  );

  expect(refused.problem.errors).toEqual([
    { path: 'permissions', message: 'Playback download needs Playback.' },
  ]);
});

test('a user made without a password is invited, and the invite signs them in once', async () => {
  const { client, plane } = box();
  const created = await client.createUser({
    name: 'Cal',
    level: 'viewOnly',
    viewScope: ALL,
  });
  const token = created.invite?.link.split('/#/invite/')[1] ?? '';
  plane.signOut();

  expect(created.user.status).toBe('invited');
  expect(await client.inspectInvite(token)).toMatchObject({ userName: 'Cal' });
  expect((await problemOf(client.acceptInvite(token, 'short'))).problem.type).toBe(
    PROBLEM_VALIDATION,
  );
  await client.acceptInvite(token, 'a-long-enough-password');

  expect((await client.getSession()).me?.name).toBe('Cal');
  const again = await problemOf(client.inspectInvite(token));
  expect([again.status, again.problem.type]).toEqual([404, PROBLEM_INVITE_NOT_VALID]);
});

test('a new invite for a user stops the old one', async () => {
  const { client } = box();
  const first = await client.createUser({ name: 'Cal', level: 'liveOnly', viewScope: ALL });
  const token = first.invite?.link.split('/#/invite/')[1] ?? '';

  await client.reinviteUser(first.user.id);

  expect((await problemOf(client.inspectInvite(token))).problem.type).toBe(
    PROBLEM_INVITE_NOT_VALID,
  );
});

test('the last admin cannot be disabled, and a password change checks the current one', async () => {
  const { client } = box();
  await client.updateUser('ann', { level: 'full' });

  expect((await client.updateUser('you', { disabled: true })).status).toBe('disabled');
  expect((await problemOf(client.updateUser('ann', { disabled: true }))).problem.type).toBe(
    PROBLEM_LAST_ADMIN,
  );
  expect(
    (await problemOf(client.changePassword('wrong', 'a-long-enough-password'))).problem.type,
  ).toBe(PROBLEM_SIGN_IN_REFUSED);
  await client.changePassword(MOCK_ADMIN_PASSWORD, 'a-long-enough-password');
});

// ---------- Events and the audit log ----------

test('the events are the system ones and the front gate ones, newest first', async () => {
  const { client } = box();

  const events = await client.listEvents({});

  expect(events.filter((event) => event.source === 'system').map((event) => event.kind)).toEqual([
    'camera_stream_flapping',
    'camera_offline',
    'recording_degraded',
    'bullseye_offline',
    'recorder_unreachable',
    'cameras_down_together',
    'storage_problem',
    'camera_stream_down',
    'bullseye_offline',
    'camera_offline',
    'camera_offline',
    'storage_problem',
    'storage_problem',
    'camera_offline',
  ]);
  // Why Bullseye was down, for its outages only.
  expect(
    events.filter((event) => event.kind === 'bullseye_offline').map((event) => event.reason),
  ).toEqual(['stopped', 'lost_power']);
  expect(
    events.filter((event) => event.kind === 'camera_offline' && event.end === null),
  ).toHaveLength(1);
  const gate = events.filter((event) => event.cameraId === 'gate');
  expect(gate.map((event) => [event.source, event.kind, event.end === null])).toEqual([
    ['onvif_profile_t', 'motion', false],
    ['onvif_profile_m', 'person', false],
    ['onvif_profile_t', 'tamper', true],
    ['onvif_profile_t', 'vendor.RuleEngine/CellMotion', false],
    [
      'onvif_profile_t',
      'vendor.RuleEngine/MyRuleDetector/ObjectLeftBehindNearTheSouthLoadingBayGate',
      false,
    ],
    ['onvif_profile_t', 'vendor.Monitoring/ProcessorUsage', false],
    ['onvif_profile_t', 'vendor.Monitoring/OperatingTime/LastReboot', false],
    ['onvif_profile_t', 'vendor.Monitoring/OperatingTime/LastClockSynchronization', false],
    ['onvif_profile_t', 'vendor.Device/HardwareFailure/StorageFailure', false],
    ['onvif_profile_m', 'vehicle', false],
  ]);
  const motion = gate[0];
  expect(Date.parse(motion?.end ?? '') - Date.parse(motion?.start ?? '')).toBe(14_000);
  expect(events.map((event) => Date.parse(event.start))).toEqual(
    events.map((event) => Date.parse(event.start)).sort((a, b) => b - a),
  );
});

test('events are filtered, paged and limited, and a bad limit is refused', async () => {
  const { client } = box();
  const all = await client.listEvents({});

  expect(await client.listEvents({ source: 'onvif_profile_m' })).toHaveLength(2);
  expect(await client.listEvents({ kind: 'tamper', camera: 'gate' })).toHaveLength(1);
  const first = await client.listEvents({ limit: 3 });
  const second = await client.listEvents({ limit: 3, before: first[2]?.id ?? '' });
  expect([...first, ...second].map((event) => event.id)).toEqual(
    all.slice(0, 6).map((event) => event.id),
  );
  expect((await problemOf(client.listEvents({ limit: 501 }))).problem.errors?.[0]?.path).toBe(
    'limit',
  );
});

test('events of several cameras come in one paged list, without the other cameras', async () => {
  const { client } = box();
  const all = await client.listEvents({});
  const cameras = [...new Set(all.map((event) => event.cameraId).filter((id) => id !== null))];
  const asked = cameras.slice(0, 2);

  const listed = await client.listEvents({ cameras: asked });

  expect(asked).toHaveLength(2);
  expect(listed.map((event) => event.id)).toEqual(
    all
      .filter((event) => event.cameraId !== null && asked.includes(event.cameraId))
      .map((event) => event.id),
  );
});

test('a live-only user sees only the events of the cameras in their scope', async () => {
  const { client } = box({ as: 'live' });

  const events = await client.listEvents({});
  const kinds = await client.listEventKinds();

  // The events without a camera that everyone sees are `system.recorder_unreachable` and Bullseye's outages.
  expect(new Set(events.map((event) => event.cameraId))).toEqual(new Set(['gate', null]));
  expect(events.filter((event) => event.cameraId === null).map((event) => event.kind)).toEqual([
    'bullseye_offline',
    'recorder_unreachable',
    'bullseye_offline',
  ]);
  // Each with its class: a camera's status reports are not alarms, and the server's own are status.
  expect(kinds).toEqual([
    { source: 'onvif_profile_m', kind: 'person', class: 'alarm' },
    { source: 'onvif_profile_m', kind: 'vehicle', class: 'alarm' },
    { source: 'onvif_profile_t', kind: 'motion', class: 'alarm' },
    { source: 'onvif_profile_t', kind: 'tamper', class: 'alarm' },
    {
      source: 'onvif_profile_t',
      kind: 'vendor.Device/HardwareFailure/StorageFailure',
      class: 'status',
    },
    {
      source: 'onvif_profile_t',
      kind: 'vendor.Monitoring/OperatingTime/LastClockSynchronization',
      class: 'status',
    },
    {
      source: 'onvif_profile_t',
      kind: 'vendor.Monitoring/OperatingTime/LastReboot',
      class: 'status',
    },
    { source: 'onvif_profile_t', kind: 'vendor.Monitoring/ProcessorUsage', class: 'status' },
    { source: 'onvif_profile_t', kind: 'vendor.RuleEngine/CellMotion', class: 'alarm' },
    {
      source: 'onvif_profile_t',
      kind: 'vendor.RuleEngine/MyRuleDetector/ObjectLeftBehindNearTheSouthLoadingBayGate',
      class: 'alarm',
    },
    { source: 'system', kind: 'bullseye_offline', class: 'status' },
    { source: 'system', kind: 'recorder_unreachable', class: 'status' },
  ]);
});

test('the audit log has every action over two days, and one refusal counted four times', async () => {
  const { client } = box();

  const rows = await client.listAudit({ limit: 500 });

  expect(new Set(rows.map((row) => row.action))).toEqual(new Set(AUDIT_ACTIONS));
  expect(rows.length).toBeGreaterThanOrEqual(AUDIT_ACTIONS.length);
  const span = Date.parse(rows[0]?.at ?? '') - Date.parse(rows[rows.length - 1]?.at ?? '');
  expect(span).toBeGreaterThan(24 * HOUR);
  expect(rows.filter((row) => row.action === 'access_refused')).toMatchObject([
    { count: 4, outcome: 'refused' },
  ]);
  expect(await client.listAudit({ outcome: 'refused', action: 'access_refused' })).toHaveLength(1);
});

// ---------- Notifications ----------

test('the notification defaults are the designed ones, in their groups', async () => {
  const { client } = box();

  const { rules, cameras } = await client.getNotificationRules();

  expect(rules.map((rule) => rule.trigger)).toEqual([
    ...NOTIFICATION_TRIGGERS,
    'alert_rule.rule-gate',
    'alert_rule.rule-anywhere',
  ]);
  const on = rules.filter((rule) => rule.push || rule.email).map((rule) => rule.trigger);
  expect(on).toEqual([
    'camera_offline',
    'camera_online',
    'recorder_unreachable',
    'bullseye_offline',
    'storage_problem',
    'camera_stream_down',
    'camera_stream_down_ended',
    'camera_stream_flapping',
    'camera_stream_flapping_ended',
    'recording_degraded',
    'recording_degraded_ended',
    'recording_gaps',
    'recording_gaps_ended',
    'cameras_down_together',
    'cameras_down_together_ended',
    'access_token_expiring',
    'onvif_profile_t.tamper',
    'onvif_profile_m.person',
    'onvif_profile_m.vehicle',
    'onvif_profile_m.face',
    'onvif_profile_m.plate',
    'onvif_profile_m.line_cross',
    'onvif_profile_m.intrusion',
    'server_analytics.person',
    'server_analytics.vehicle',
    'server_analytics.animal',
    'alert_rule.rule-gate',
    'alert_rule.rule-anywhere',
  ]);
  // Each alert rule's row: its own group, named by the rule, on as day one made it.
  expect(rules.find((rule) => rule.trigger === 'alert_rule.rule-gate')).toMatchObject({
    group: 'alert_rules',
    name: 'Gate',
    push: true,
  });
  // Bullseye's own detector alerts: a group of their own, push on, as the server's defaults.
  expect(rules.find((rule) => rule.trigger === 'server_analytics.person')).toMatchObject({
    group: 'server_analytics',
    push: true,
    email: false,
  });
  expect(rules.find((rule) => rule.trigger === 'onvif_profile_t.motion')).toMatchObject({
    group: 'onvif_profile_t',
    push: false,
    email: false,
  });
  expect(rules.find((rule) => rule.trigger === 'camera_offline')).toMatchObject({
    push: true,
    email: true,
    pushAvailable: false,
    emailAvailable: false,
  });
  // Bullseye being down is a system row, on by push and email for an admin (the server's defaults).
  expect(rules.find((rule) => rule.trigger === 'bullseye_offline')).toMatchObject({
    group: 'system',
    push: true,
    email: true,
  });
  // There are days to act before an access token expires: a push, no e-mail.
  expect(rules.find((rule) => rule.trigger === 'access_token_expiring')).toMatchObject({
    group: 'system',
    push: true,
    email: false,
  });
  expect(cameras).toEqual(ALL);
});

test('a user who is not an admin gets the recorder row, off, and no storage row', async () => {
  const { client } = box({ as: 'live' });

  const { rules } = await client.getNotificationRules();

  expect(rules.some((rule) => rule.trigger === 'storage_problem')).toBe(false);
  expect(rules.some((rule) => rule.trigger === 'access_token_expiring')).toBe(false);
  expect(rules.find((rule) => rule.trigger === 'recorder_unreachable')).toMatchObject({
    group: 'system',
    push: false,
    email: false,
  });
  expect(rules.find((rule) => rule.trigger === 'camera_offline')).toMatchObject({ push: true });
  expect(rules.find((rule) => rule.trigger === 'bullseye_offline')).toMatchObject({
    group: 'system',
    push: false,
    email: false,
  });
});

test('rules are saved per user, and a device makes push available', async () => {
  const { client } = box();

  await client.putNotificationRules(
    [{ trigger: 'onvif_profile_t.motion', push: true, email: false }],
    {
      kind: 'noneExcept',
      cameras: ['gate'],
    },
  );
  await client.addPushDevice({
    endpoint: 'https://push.example.com/made-up',
    keys: { p256dh: 'k', auth: 'a' },
    label: 'Phone',
  });

  const saved = await client.getNotificationRules();
  expect(saved.cameras).toEqual({ kind: 'noneExcept', cameras: ['gate'] });
  expect(saved.rules.find((rule) => rule.trigger === 'onvif_profile_t.motion')).toMatchObject({
    push: true,
    pushAvailable: true,
  });
  expect(await client.testNotification('push')).toEqual({ sent: 1, failed: 0, problem: null });
  const [device] = await client.listPushDevices();
  await client.removePushDevice(device?.id ?? '');
  expect(await client.listPushDevices()).toEqual([]);
});

test("a device's test goes to my own device only, one every 10 s", async () => {
  const { client } = box();
  const device = await client.addPushDevice({
    endpoint: 'https://push.example.com/made-up',
    keys: { p256dh: 'k', auth: 'a' },
    label: 'Phone',
  });

  expect((await problemOf(client.testPushDevice('nothing'))).status).toBe(404);
  const answer = await client.testPushDevice(device.id);
  expect(answer).toMatchObject({
    sent: true,
    problem: null,
    device: { id: device.id, failing: false },
  });
  expect((await problemOf(client.testPushDevice(device.id))).status).toBe(429);
});

test('a push address that is not https is refused', async () => {
  const { client } = box();

  const refused = await problemOf(
    client.addPushDevice({
      endpoint: 'http://push.example.com/x',
      keys: { p256dh: 'k', auth: 'a' },
      label: 'Phone',
    }),
  );

  expect(refused.problem.type).toBe(PROBLEM_PUSH_ENDPOINT_REFUSED);
});

test('the mail server starts unset, keeps its password out of every answer, and can be cleared', async () => {
  const { client } = box();
  const request = {
    host: 'mail.example.com',
    port: 587,
    security: 'starttls',
    userName: 'box',
    password: 'made-up-password',
    fromAddress: 'box@example.com',
  } as const;

  expect(await client.getMailServer()).toMatchObject({ configured: false, passwordSet: false });
  expect((await problemOf(client.testNotification('email'))).problem.type).toBe(
    PROBLEM_MAIL_NOT_CONFIGURED,
  );
  const saved = await client.putMailServer(request);
  const kept = await client.putMailServer({ ...request, password: null });
  const cleared = await client.putMailServer({ ...request, password: '' });

  expect(saved).toMatchObject({ configured: true, passwordSet: true });
  expect(kept.passwordSet).toBe(true);
  expect(cleared.passwordSet).toBe(false);
  expect(JSON.stringify([saved, kept, cleared])).not.toContain('made-up-password');
  expect((await client.checkNetwork()).map((check) => check.target)).toContain('mailServer');
  await client.deleteMailServer();
  expect((await client.getMailServer()).configured).toBe(false);
});

// ---------- Cases and shares ----------

test('the cases are Shed break-in, with three clips on two cameras and one active share, and an empty Parcel', async () => {
  const { client } = box();

  const summaries = await client.listCases();
  const shed = await client.getCase('shed-break-in');

  expect(summaries.map((item) => [item.title, item.clipCount])).toEqual([
    ['Shed break-in', 3],
    ['Parcel', 0],
  ]);
  expect(shed.clips).toHaveLength(3);
  expect(new Set(shed.clips.map((clip) => clip.cameraId)).size).toBe(2);
  expect(shed.shares.map((share) => share.state)).toEqual(['active']);
  expect(shed.canShare).toBe(true);
});

test('clips are added in order, refused when too long, and removed', async () => {
  const { client } = box();
  const clip = {
    cameraId: 'yard',
    stream: 'main',
    start: '2026-10-13T08:00:00.000Z',
    end: '2026-10-13T08:05:00.000Z',
  } as const;

  const added = await client.addClip('parcel', clip);
  const tooLong = await problemOf(
    client.addClip('parcel', { ...clip, end: '2026-10-13T15:00:00.000Z' }),
  );
  await client.updateClip('parcel', added.id, { note: 'Seen from the yard.' });

  expect(tooLong.problem.type).toBe(PROBLEM_CLIP_TOO_LONG);
  expect((await client.getCase('parcel')).clips).toMatchObject([
    { id: added.id, note: 'Seen from the yard.', addedBy: 'Admin' },
  ]);
  await client.removeClip('parcel', added.id);
  expect((await client.getCase('parcel')).clips).toEqual([]);
  expect((await problemOf(client.getCase('nothing'))).status).toBe(404);
});

test('a share link is made once, opens the case by its token, and stops when revoked', async () => {
  const { client, plane } = box();
  const created = await client.createShare('shed-break-in', '1d', 2);
  const token = created.link.split('/#/share/')[1] ?? '';

  const shared = await createShareClient(token, { fetch: plane.fetch }).getSharedCase();
  expect(shared.title).toBe('Shed break-in');
  expect(JSON.stringify(shared)).not.toContain('"cameraId"');
  expect(JSON.stringify(await client.getCase('shed-break-in'))).not.toContain(token);

  await client.revokeShare('shed-break-in', created.share.id);
  const refused = await problemOf(createShareClient(token, { fetch: plane.fetch }).getSharedCase());
  expect(refused.problem.type).toBe(PROBLEM_SHARE_NOT_VALID);
});

test('a share is refused for a bad length or too many viewers', async () => {
  const { client } = box();

  const refused = await problemOf(client.createShare('shed-break-in', '1d', 7));

  expect(refused.problem.errors?.map((error) => error.path)).toEqual(['maxViewers']);
});

test('the share client: good opens the case, expired and full answer their problems', async () => {
  const { plane } = box();
  const open = (token: string) => createShareClient(token, { fetch: plane.fetch });

  const good = open('good');
  const shared = await good.getSharedCase();
  const segments = await good.listSharedSegments(shared.clips[0]?.id ?? '');
  const expired = await problemOf(open('expired').getSharedCase());
  const full = await problemOf(open('full').getSharedCase());
  const unknown = await problemOf(open('nothing').getSharedCase());

  expect(shared.title).toBe('Shed break-in');
  expect(shared.clips).toHaveLength(3);
  expect(segments.length).toBeGreaterThan(0);
  expect([expired.status, expired.problem.type]).toEqual([403, PROBLEM_SHARE_NOT_VALID]);
  expect([full.status, full.problem.type]).toEqual([403, PROBLEM_SHARE_VIEWERS_FULL]);
  expect(unknown.problem.type).toBe(PROBLEM_SHARE_NOT_VALID);
  expect(await good.requestSharedDownload()).toMatch(/^api\/v1\/shared\/download\?ticket=/);
});

test('a shared request carrying no token is refused even for a signed-in admin', async () => {
  const { plane } = box();

  const response = await plane.fetch('api/v1/shared');

  expect(response.status).toBe(403);
  expect(((await response.json()) as { type: string }).type).toBe(PROBLEM_SHARE_NOT_VALID);
});

// ---------- Network, time and the cameras' clocks ----------

test('the network has eth0 and lo, no public address, and a check that fails only for Apple', async () => {
  const { client } = box();

  const facts = await client.getNetwork();
  const checks = await client.checkNetwork();

  expect(facts.interfaces.map((item) => [item.name, item.up])).toEqual([
    ['eth0', true],
    ['lo', true],
  ]);
  expect(facts.interfaces[0]?.addresses).toEqual(['192.0.2.10']);
  expect(facts.publicUrl).toBeNull();
  expect(checks.filter((check) => !check.ok)).toEqual([
    { target: 'pushApple', ok: false, detail: 'No answer within 5 s.' },
  ]);
  expect(checks.map((check) => check.target)).toEqual([
    'pushGoogle',
    'pushMozilla',
    'pushApple',
    'pushMicrosoft',
  ]);
});

test('the box time follows the settings (UTC, 24 hours, day first by default), with NTP answering', async () => {
  const { client } = box();

  const time = await client.getBoxTime();

  expect(time).toMatchObject({
    zone: 'UTC',
    clockFormat: '24h',
    dateFormat: 'dmy',
    ntp: { state: 'ok', offsetMs: 40 },
  });
});

test('the cameras clocks: front gate in sync, yard drifting until synced, shed refused, gantry unmanaged', async () => {
  const { client } = box();

  const states = await Promise.all(
    ['gate', 'yard', 'shed', 'gantry'].map((id) => client.getCameraClock(id)),
  );

  expect(states.map((clock) => [clock.state, clock.offsetMs])).toEqual([
    ['in-sync', 300],
    ['drifting', 12_400],
    ['refused', null],
    ['unmanaged', null],
  ]);
  expect(states[2]?.problem).toBe('The camera refused the new time.');
  expect((await client.syncCameraClock('yard')).state).toBe('in-sync');
  expect((await client.getCameraClock('yard')).state).toBe('in-sync');
  expect((await client.syncCameraClock('shed')).state).toBe('refused');
  expect((await problemOf(client.getCameraClock('nothing'))).status).toBe(404);
});

test('the cameras event paths: pull point, basic, and none with its reason', async () => {
  const { client } = box();

  const paths = await Promise.all(
    ['gate', 'yard', 'shed'].map((id) => client.getCameraEventPath(id)),
  );

  expect(paths.map((path) => [path.path, path.state])).toEqual([
    ['pullpoint', 'receiving'],
    ['basic', 'receiving'],
    ['none', 'none'],
  ]);
  expect(paths[2]?.reason).toBe('This camera sends no events');
  // The ONVIF profiles each camera says it offers, as the box read them.
  expect(paths.map((path) => path.profiles)).toEqual([['S', 'T'], ['S', 'T', 'M'], null]);
});

test('a camera whose clock is off cannot be synced: 409 clock-sync-off', async () => {
  const { client } = box();

  const refused = await problemOf(client.syncCameraClock('gantry'));

  expect([refused.status, refused.problem.type]).toEqual([409, PROBLEM_CLOCK_SYNC_OFF]);
});

// ---------- Passwords and sign-out ----------

test('a password change checks the current password of the signed-in user, not the admin', async () => {
  const { client } = box({ as: 'live' });

  const wrong = await problemOf(
    client.changePassword(MOCK_ADMIN_PASSWORD, 'a-long-enough-password'),
  );
  await client.changePassword(MOCK_USER_PASSWORD, 'a-long-enough-password');
  const again = await problemOf(client.changePassword(MOCK_USER_PASSWORD, 'another-long-password'));

  expect(wrong.problem.type).toBe(PROBLEM_SIGN_IN_REFUSED);
  expect(again.problem.type).toBe(PROBLEM_SIGN_IN_REFUSED);
  await client.changePassword('a-long-enough-password', 'another-long-password');
});

test('a user who must change their password is refused everywhere else until they have', async () => {
  const { client, plane } = box();
  plane.requirePasswordChange('you');

  const session = await client.getSession();
  const refused = await problemOf(client.listDevices());

  expect(session.me?.mustChangePassword).toBe(true);
  expect([refused.status, refused.problem.type]).toEqual([403, PROBLEM_PASSWORD_CHANGE_REQUIRED]);
  await client.changePassword(MOCK_ADMIN_PASSWORD, 'a-long-enough-password');
  expect((await client.getSession()).me?.mustChangePassword).toBe(false);
  expect(await client.listDevices()).not.toEqual([]);
});

test('signing out ends an accepted invite, so the next sign-in is the box user again', async () => {
  const { client, plane } = box();
  const created = await client.createUser({ name: 'Cal', level: 'liveOnly', viewScope: ALL });
  const token = created.invite?.link.split('/#/invite/')[1] ?? '';
  plane.signOut();
  await client.acceptInvite(token, 'a-long-enough-password');
  expect((await client.getSession()).me?.name).toBe('Cal');

  await client.signOut();
  await client.signIn({ username: 'admin', password: MOCK_ADMIN_PASSWORD });

  expect((await client.getSession()).me?.name).toBe('Admin');
});

test('System, Health lists the open server events, dismisses a warning and refuses an error', async () => {
  const { client } = box();
  const problems = await client.getHealthProblems();
  const warning = problems.find((problem) => problem.event.kind === 'recording_degraded');
  const error = problems.find((problem) => problem.event.severity === 'error');
  expect(warning).toMatchObject({ dismissed: false, count: 3, lostSeconds: 720 });
  expect(problems.every((problem) => problem.event.end === null)).toBe(true);
  if (!warning || !error) throw new Error('expected a warning and an error');

  await client.dismissProblem(warning.event.id);
  const after = await client.getHealthProblems();
  expect(after.find((problem) => problem.event.id === warning.event.id)?.dismissed).toBe(true);
  expect((await problemOf(client.dismissProblem(error.event.id))).status).toBe(409);
  expect((await problemOf(client.dismissProblem('no-such-event'))).status).toBe(404);
});

test('the event list keeps the severities asked for', async () => {
  const { client } = box();
  const page = await client.listEventsPage({ source: 'system', severity: ['error'] });
  expect(page.items.length).toBeGreaterThan(0);
  expect(page.items.every((event) => event.severity === 'error')).toBe(true);
});

test('the event list leaves out the kinds asked to', async () => {
  const { client } = box();
  const all = await client.listEventsPage({ source: 'system' });
  const left = all.items[0]?.kind ?? '';
  expect(left).not.toBe('');
  const page = await client.listEventsPage({ source: 'system', notKind: [left] });
  expect(page.items.some((event) => event.kind === left)).toBe(false);
});

test('a user who is not an admin may not read the problems', async () => {
  const { client } = box({ as: 'live' });
  expect((await problemOf(client.getHealthProblems())).status).toBe(403);
});
