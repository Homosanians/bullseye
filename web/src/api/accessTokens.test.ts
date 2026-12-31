import { expect, test } from 'vitest';
import { ApiError, createApiClient } from './client';
import { createMockControlPlane } from './mock';
import { PROBLEM_FORBIDDEN, type AccessTokenRequest } from './types';

/*
 * The access tokens of the client and of the mocked server. A key is compared by whether it is right, never printed: a failing
 * test writes both sides of a comparison to its output.
 */

const REQUEST: AccessTokenRequest = {
  name: 'Gate opener',
  rights: ['read', 'images'],
  cameras: null,
  expiresInDays: null,
};

const TOKEN = {
  id: 'ab'.repeat(16),
  name: 'Gate opener',
  rights: ['read', 'images'],
  cameras: null,
  createdBy: 'Admin',
  createdById: 'you',
  makerActive: true,
  created: '2026-12-01T10:00:00Z',
  expires: null,
  lastUsed: null,
  replacedBy: null,
  refused: null,
};

/** Answers every request with `body` and notes what was sent. */
function recording(status: number, body: unknown) {
  const sent: { method: string; url: string; body: unknown }[] = [];
  const api = createApiClient({
    fetch: (input, init) => {
      sent.push({
        method: init?.method ?? 'GET',
        url: input,
        body: typeof init?.body === 'string' ? (JSON.parse(init.body) as unknown) : undefined,
      });
      return Promise.resolve(
        new Response(body === undefined ? null : JSON.stringify(body), { status }),
      );
    },
  });
  return { api, sent };
}

const mocked = (options: Parameters<typeof createMockControlPlane>[1] = {}) => {
  const box = createMockControlPlane(Date.now(), options);
  return { box, api: createApiClient({ fetch: box.fetch }) };
};

const refusal = async (asked: Promise<unknown>): Promise<ApiError> =>
  asked.then(
    () => {
      throw new Error('It was not refused.');
    },
    (error: unknown) => error as ApiError,
  );

test('no cameras named and no end are both said, never left out', async () => {
  const { api, sent } = recording(201, { token: TOKEN, key: 'made-up' });

  await api.createAccessToken(REQUEST);

  expect(sent[0]).toMatchObject({ method: 'POST', url: 'api/v1/access-tokens' });
  expect(sent[0]?.body).toEqual(REQUEST);
});

test('a token is given another end, replaced and revoked at its own address', async () => {
  const extending = recording(200, TOKEN);
  await extending.api.extendAccessToken(TOKEN.id, null);
  expect(extending.sent[0]).toEqual({
    method: 'PUT',
    url: `api/v1/access-tokens/${TOKEN.id}/expiry`,
    body: { expiresInDays: null },
  });

  const replacing = recording(201, { token: TOKEN, key: 'made-up' });
  await replacing.api.replaceAccessToken(TOKEN.id, { ...REQUEST, oldStops: 'in24Hours' });
  expect(replacing.sent[0]).toEqual({
    method: 'POST',
    url: `api/v1/access-tokens/${TOKEN.id}/replacement`,
    body: { ...REQUEST, oldStops: 'in24Hours' },
  });

  const revoking = recording(204, undefined);
  await revoking.api.revokeAccessToken(TOKEN.id);
  expect(revoking.sent[0]).toMatchObject({
    method: 'DELETE',
    url: `api/v1/access-tokens/${TOKEN.id}`,
  });
});

test('a list that is not a list of tokens is refused', async () => {
  const right = { ...TOKEN, refused: { right: 'see_mode', at: '2026-12-02T10:00:00Z' } };
  await expect(recording(200, { items: [right] }).api.listAccessTokens()).resolves.toEqual([right]);
  for (const wrong of [
    { ...TOKEN, rights: 'read' },
    { ...TOKEN, cameras: 'gate' },
    { ...TOKEN, expires: 'soon' },
    { ...TOKEN, refused: { right: 'see_mode' } },
  ]) {
    await expect(recording(200, { items: [wrong] }).api.listAccessTokens()).rejects.toThrow();
  }
});

test('the OpenAPI file for programs has an address of its own', () => {
  expect(createApiClient().accessTokensOpenApiUrl()).toBe('api/v1/access-tokens/openapi.json');
});

test('the mocked server gives the key once, in the answer that made the token', async () => {
  const { api } = mocked();

  const made = await api.createAccessToken(REQUEST);

  expect(/^bse_/.test(made.key)).toBe(true);
  const listed = await api.listAccessTokens();
  expect(listed).toHaveLength(1);
  expect(JSON.stringify(listed).includes(made.key)).toBe(false);
});

test('the mocked server refuses what the server refuses, at the field', async () => {
  const { api } = mocked();
  await api.createAccessToken(REQUEST);
  const pathsOf = async (request: AccessTokenRequest) =>
    (await refusal(api.createAccessToken(request))).problem.errors?.map((error) => error.path);

  expect(await pathsOf({ ...REQUEST, name: ' ' })).toEqual(['name']);
  expect(await pathsOf({ ...REQUEST, name: 'GATE opener' })).toEqual(['name']);
  expect(await pathsOf({ ...REQUEST, name: 'Other', rights: [] })).toEqual(['rights']);
  expect(await pathsOf({ ...REQUEST, name: 'Other', rights: ['images'] })).toEqual(['rights']);
  expect(await pathsOf({ ...REQUEST, name: 'Other', cameras: [] })).toEqual(['cameras']);
});

test('a replaced token stays a day as (old), or goes at once', async () => {
  const { api } = mocked();
  const { token: first } = await api.createAccessToken(REQUEST);

  const { token: second } = await api.replaceAccessToken(first.id, {
    ...REQUEST,
    oldStops: 'in24Hours',
  });
  const both = await api.listAccessTokens();
  expect(both.map((token) => token.name)).toEqual(['Gate opener (old)', 'Gate opener']);
  expect(both[0]?.replacedBy).toBe(second.id);
  expect(Date.parse(both[0]?.expires ?? '')).toBeLessThanOrEqual(Date.now() + 86_400_000);

  await api.replaceAccessToken(second.id, { ...REQUEST, oldStops: 'now' });
  expect((await api.listAccessTokens()).some((token) => token.id === second.id)).toBe(false);
});

test('a program uses a token of the mocked server when a test says so', async () => {
  const { box, api } = mocked();
  const { token } = await api.createAccessToken(REQUEST);
  expect((await api.listAccessTokens())[0]?.lastUsed).toBeNull();

  box.useAccessToken(token.id);

  expect((await api.listAccessTokens())[0]?.lastUsed).not.toBeNull();
});

test('only an administrator reads the tokens', async () => {
  const { api } = mocked({ as: 'view' });
  expect((await refusal(api.listAccessTokens())).problem.type).toBe(PROBLEM_FORBIDDEN);
});

test('the demo has a token of each kind, and the lines of what they did', async () => {
  const { api } = mocked({ accessTokens: 'demo' });

  const tokens = await api.listAccessTokens();
  expect(tokens.map((token) => token.name)).toEqual([
    'Home automation',
    'Gate opener',
    'Door keypad',
    'Old dashboard',
  ]);
  const opener = tokens[1];
  const lines = await api.listAudit({ actor: opener?.id ?? '' });
  expect(lines.length).toBeGreaterThan(0);
  expect(lines.every((line) => line.actorKind === 'token' && line.actorName === opener?.name)).toBe(
    true,
  );
});

test.each(['createdById', 'makerActive'])(
  'a token without %s is no answer to go by',
  async (missing) => {
    const { api } = recording(200, {
      items: [Object.fromEntries(Object.entries(TOKEN).filter(([key]) => key !== missing))],
    });
    await expect(api.listAccessTokens()).rejects.toThrow();
  },
);

test('the mocked server ends the tokens of an administrator as the server does', async () => {
  const { api } = mocked({ accessTokens: 'team' });
  const ofCleo = async () =>
    (await api.listAccessTokens()).filter((token) => token.createdById === 'cleo');
  expect((await ofCleo()).map((token) => token.makerActive)).toEqual([
    true,
    true,
    true,
    true,
    true,
  ]);

  await api.updateUser('cleo', { disabled: true });
  expect((await ofCleo()).every((token) => !token.makerActive)).toBe(true);
  await api.updateUser('cleo', { disabled: false });
  expect((await ofCleo()).every((token) => token.makerActive)).toBe(true);
  await api.updateUser('cleo', { level: 'viewOnly' });
  expect(await ofCleo()).toEqual([]);
  expect((await api.listAccessTokens()).length).toBeGreaterThan(0);
});

test("the mocked audit log finds a token's own lines and what was done to it, by its id", async () => {
  const { api } = mocked({ accessTokens: 'demo' });
  const { token } = await api.createAccessToken({ ...REQUEST, name: 'Porch light' });
  await api.extendAccessToken(token.id, 30);
  await api.revokeAccessToken(token.id);
  const said = async (actor: string) =>
    (await api.listAudit({ actor })).map((entry) => entry.description);

  expect(await said(token.id)).toEqual([
    'Admin revoked the access token Porch light.',
    'Admin changed when the access token Porch light stops: in 30 days.',
    'Admin made the access token Porch light: read events, see pictures and recordings, on all cameras, with no end.',
  ]);
  const gate = (await api.listAccessTokens()).find((each) => each.name === 'Gate opener');
  expect(await said(gate?.id ?? '')).toEqual([
    'Gate opener was refused GET api/integration/v1/mode: it may not see the mode.',
  ]);
});
