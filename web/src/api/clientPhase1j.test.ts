import { expect, test } from 'vitest';
import { ApiError, createApiClient } from './client';
import { isLiveView, isLiveViewsResponse } from './shapes';
import { PROBLEM_LIVE_VIEW_CHANGED, type SaveLiveViewRequest } from './types';

/*
 * The live views methods of the client: the method, the path, the body, and the answer's guard.
 */

interface Sent {
  method: string;
  url: string;
  body: unknown;
}

/** Answers every request with `body` and notes what was sent. */
function recording(status: number, body: unknown) {
  const sent: Sent[] = [];
  const api = createApiClient({
    fetch: (input: string, init?: RequestInit) => {
      sent.push({
        method: init?.method ?? 'GET',
        url: input,
        body: typeof init?.body === 'string' ? (JSON.parse(init.body) as unknown) : undefined,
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
  });
  return { api, sent };
}

const pathOf = (url: string) => new URL(url, 'https://box.example').pathname;
const WHEN = '2026-10-24T12:00:00.000Z';
const VIEW_ID = '0f'.repeat(16);
const CYCLE = { on: false, seconds: 10 };

function view(overrides: Record<string, unknown> = {}) {
  return {
    id: VIEW_ID,
    name: 'Outside',
    shared: false,
    mine: true,
    ownerName: null,
    mayEdit: true,
    layout: { kind: 'fixed', preset: '2x2', pages: 1 },
    slots: ['front-gate', null, 'yard', null],
    cycle: CYCLE,
    revision: 3,
    updatedAt: WHEN,
    ...overrides,
  };
}

const REQUEST: SaveLiveViewRequest = {
  name: 'Outside',
  shared: false,
  layout: { kind: 'fixed', preset: '2x2', pages: 1 },
  slots: ['front-gate', null, 'yard', null],
  cycle: CYCLE,
  revision: 3,
};

test('saving a view sends its revision and the slots with their empty places', async () => {
  const { api, sent } = recording(200, view());
  await api.saveLiveView(VIEW_ID, REQUEST);
  expect(sent[0]?.method).toBe('PUT');
  expect(pathOf(sent[0]?.url ?? '')).toBe(`/api/v1/live-views/${VIEW_ID}`);
  expect(sent[0]?.body).toMatchObject({ slots: ['front-gate', null, 'yard', null], revision: 3 });
});

test('the order of all cameras is saved to its own path, not as a view', async () => {
  const { api, sent } = recording(200, { order: ['yard'] });
  const saved = await api.saveLiveOrder(['yard']);
  expect(sent[0]?.method).toBe('PUT');
  expect(pathOf(sent[0]?.url ?? '')).toBe('/api/v1/live-views/order');
  expect(sent[0]?.body).toEqual({ order: ['yard'] });
  expect(saved).toEqual({ order: ['yard'] });
});

test('listing, creating, duplicating and deleting a view use their own methods and paths', async () => {
  const list = recording(200, { views: [view()], order: ['yard'] });
  expect((await list.api.listLiveViews()).order).toEqual(['yard']);
  expect(list.sent[0]).toMatchObject({ method: 'GET' });
  expect(pathOf(list.sent[0]?.url ?? '')).toBe('/api/v1/live-views');

  const create = recording(201, view());
  await create.api.createLiveView({ ...REQUEST, revision: undefined });
  expect(create.sent[0]?.method).toBe('POST');
  expect(pathOf(create.sent[0]?.url ?? '')).toBe('/api/v1/live-views');

  const copy = recording(201, view());
  await copy.api.duplicateLiveView(VIEW_ID);
  expect(copy.sent[0]?.method).toBe('POST');
  expect(pathOf(copy.sent[0]?.url ?? '')).toBe(`/api/v1/live-views/${VIEW_ID}/duplicate`);

  const gone = recording(204, undefined);
  await expect(gone.api.deleteLiveView(VIEW_ID)).resolves.toBeUndefined();
  expect(gone.sent[0]?.method).toBe('DELETE');
  expect(pathOf(gone.sent[0]?.url ?? '')).toBe(`/api/v1/live-views/${VIEW_ID}`);
});

test('the view guard refuses a fixed view whose slot count does not match its preset and pages', () => {
  expect(isLiveView(view())).toBe(true);
  expect(isLiveView(view({ slots: ['front-gate', null, 'yard'] }))).toBe(false);
  expect(isLiveView(view({ layout: { kind: 'fixed', preset: '2x2', pages: 2 } }))).toBe(false);
  const twoPagesOfOnePlusFive = view({
    layout: { kind: 'fixed', preset: '1+5', pages: 2 },
    slots: Array.from({ length: 12 }, () => null),
  });
  expect(isLiveView(twoPagesOfOnePlusFive)).toBe(true);
  expect(isLiveView({ ...twoPagesOfOnePlusFive, slots: [] })).toBe(false);
  expect(isLiveViewsResponse({ views: [view({ slots: [] })], order: [] })).toBe(false);
});

test('the view guard refuses an automatic view with an empty slot', () => {
  const auto = view({ layout: { kind: 'auto' }, slots: ['front-gate', 'yard'] });
  expect(isLiveView(auto)).toBe(true);
  expect(isLiveView({ ...auto, slots: ['front-gate', null] })).toBe(false);
});

test('a changed elsewhere answer reaches the caller as its problem type', async () => {
  const { api, sent } = recording(409, {
    type: PROBLEM_LIVE_VIEW_CHANGED,
    title: 'This view was changed on another device.',
    status: 409,
  });
  const error: unknown = await api.saveLiveView(VIEW_ID, REQUEST).then(
    () => null,
    (reason: unknown) => reason,
  );
  expect(error).toBeInstanceOf(ApiError);
  expect((error as ApiError).problem.type).toBe(PROBLEM_LIVE_VIEW_CHANGED);
  // The client does not retry it.
  expect(sent).toHaveLength(1);
});
