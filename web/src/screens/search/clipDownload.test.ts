import { act, renderHook } from '@testing-library/react';
import i18next from 'i18next';
import type { ReactNode } from 'react';
import { createElement } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { ApiError, createApiClient, DownloadBrokenError, NetworkError } from '../../api/client';
import { ApiContext } from '../../api/context';
import { PROBLEM_MEDIA_UNAVAILABLE, PROBLEM_RECORDINGS_INDEXING } from '../../api/types';
import { downloadWords, useClipDownload } from './clipDownload';

const t = i18next.t.bind(i18next);

function problem(status: number, detail?: string, type = 'about:blank'): ApiError {
  return new ApiError({
    type,
    title: 'Refused',
    status,
    ...(detail === undefined ? {} : { detail }),
  });
}

test('the refusals the UI knows keep their own words', () => {
  expect(downloadWords(problem(403), t)).toBe('You may not download footage of this camera.');
  expect(downloadWords(problem(404), t)).toBe('No footage was kept of this clip.');
  expect(downloadWords(problem(429), t)).toBe(
    'Another download is under way. Try again when it ends.',
  );
  expect(downloadWords(problem(422), t)).toBe('The server will not make a clip of this span.');
});

test('a typed answer of the clip route says the reason the box gave', () => {
  expect(
    downloadWords(
      problem(
        503,
        'The footage could not be read. Try the download again in a moment.',
        PROBLEM_MEDIA_UNAVAILABLE,
      ),
      t,
    ),
  ).toBe('The footage could not be read. Try the download again in a moment.');
});

test('a typed answer with no reason says its title', () => {
  expect(downloadWords(problem(503, undefined, PROBLEM_MEDIA_UNAVAILABLE), t)).toBe('Refused');
});

test('an uncaught failure does not show its trace id', () => {
  expect(
    downloadWords(
      problem(500, 'Trace 0HNQ025PDQQ4Q:0000020F.', 'urn:bullseye:problem:internal'),
      t,
    ),
  ).toBe('The clip could not be downloaded. Try again.');
});

test('an error page of a proxy keeps the general words', () => {
  expect(downloadWords(problem(502), t)).toBe('The clip could not be downloaded. Try again.');
});

test('no answer at all says the box did not answer', () => {
  expect(downloadWords(new NetworkError(new TypeError('Failed to fetch')), t)).toBe(
    'Bullseye did not answer. Check the connection, then try again.',
  );
});

test('a download that broke off says so', () => {
  expect(downloadWords(new DownloadBrokenError(new TypeError('network error')), t)).toBe(
    'The download broke off before the whole clip came. Try again.',
  );
});

test('anything else keeps the general words', () => {
  expect(downloadWords(new Error('?'), t)).toBe('The clip could not be downloaded. Try again.');
});

test('a body that breaks mid-stream is a DownloadBrokenError', async () => {
  const body = new ReadableStream<Uint8Array>({
    start(controller) {
      controller.enqueue(new Uint8Array([0, 0, 0, 8]));
      controller.error(new TypeError('network error'));
    },
  });
  const api = createApiClient({
    fetch: () => Promise.resolve(new Response(body, { status: 200 })),
  });
  await expect(
    api.downloadClip('gate', { from: '2026-11-11T16:00:00Z', to: '2026-11-11T16:01:00Z' }),
  ).rejects.toBeInstanceOf(DownloadBrokenError);
});

/*
 * After a restart the box's recorder indexes its recordings for a minute or two and the clip route
 * answers 503 recordings-indexing with a Retry-After: the download waits that out, busy, and is
 * then made, instead of failing.
 */
let saved: ReturnType<typeof vi.spyOn>;

beforeEach(() => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:clip');
  vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);
  saved = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
});

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
});

function indexing(): Response {
  return new Response(
    JSON.stringify({
      type: PROBLEM_RECORDINGS_INDEXING,
      title: 'Recordings are being indexed after a restart',
      status: 503,
      detail: 'Older footage appears as it is found. Try again in a moment.',
    }),
    {
      status: 503,
      headers: { 'Content-Type': 'application/problem+json', 'Retry-After': '10' },
    },
  );
}

function clip(): Response {
  return new Response(new Uint8Array([0, 0, 0, 8]), {
    status: 200,
    headers: { 'Content-Disposition': 'attachment; filename="gate.mp4"' },
  });
}

function hook(fetch: () => Promise<Response>) {
  const api = createApiClient({ fetch });
  const wrapper = ({ children }: { children: ReactNode }) =>
    createElement(ApiContext.Provider, { value: api }, children);
  return renderHook(() => useClipDownload(), { wrapper });
}

test('a download asked while the recordings are indexed waits, then saves the clip', async () => {
  const fetch = vi
    .fn<() => Promise<Response>>()
    .mockResolvedValueOnce(indexing())
    .mockResolvedValueOnce(clip());
  const { result } = hook(fetch);

  act(() => {
    result.current.start({ cameraId: 'gate', fromMs: 0, toMs: 60_000 });
  });
  await act(async () => {
    await vi.advanceTimersByTimeAsync(1000);
  });
  expect(result.current.state).toEqual({ kind: 'busy' });
  expect(fetch).toHaveBeenCalledTimes(1);

  await act(async () => {
    await vi.advanceTimersByTimeAsync(10_000);
  });
  expect(fetch).toHaveBeenCalledTimes(2);
  expect(saved).toHaveBeenCalled();
  expect(result.current.state).toEqual({ kind: 'idle' });
});

test('a download cancelled while it waits for the index asks no more', async () => {
  const fetch = vi.fn<() => Promise<Response>>().mockResolvedValue(indexing());
  const { result } = hook(fetch);

  act(() => {
    result.current.start({ cameraId: 'gate', fromMs: 0, toMs: 60_000 });
  });
  await act(async () => {
    await vi.advanceTimersByTimeAsync(1000);
  });
  act(() => {
    result.current.cancel();
  });
  await act(async () => {
    await vi.advanceTimersByTimeAsync(60_000);
  });
  expect(fetch).toHaveBeenCalledTimes(1);
  expect(result.current.state).toEqual({ kind: 'idle' });
});

test('an index that stays incomplete for minutes ends in the box’s words', async () => {
  const fetch = vi
    .fn<() => Promise<Response>>()
    .mockImplementation(() => Promise.resolve(indexing()));
  const { result } = hook(fetch);

  act(() => {
    result.current.start({ cameraId: 'gate', fromMs: 0, toMs: 60_000 });
  });
  for (let second = 0; second < 10 * 60 && result.current.state.kind === 'busy'; second += 1) {
    await act(async () => {
      await vi.advanceTimersByTimeAsync(1000);
    });
  }
  expect(result.current.state).toEqual({
    kind: 'failed',
    words: 'Older footage appears as it is found. Try again in a moment.',
  });
  expect(fetch.mock.calls.length).toBeGreaterThan(5);
});
