import { render, screen } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { STILL_ASPECT_RATIO, StillImage } from './StillImage';
import { STILL_AT_HEADER, StillLoader, StillLoaderContext, type StillFetch } from './stills';

beforeEach(() => {
  vi.stubGlobal(
    'URL',
    Object.assign(URL, { createObjectURL: () => 'blob:still', revokeObjectURL: () => undefined }),
  );
});

afterEach(() => {
  vi.unstubAllGlobals();
});

function withLoader(fetch: StillFetch, node: React.ReactNode) {
  return render(<StillLoaderContext value={new StillLoader({ fetch })}>{node}</StillLoaderContext>);
}

const answer = (status: number, headers: Record<string, string> = {}) =>
  Promise.resolve({
    status,
    headers: { get: (name: string) => headers[name] ?? null },
    blob: () => Promise.resolve(new Blob(['jpeg'])),
  });

test('the slot shows the camera and the time until the picture is ready and keeps its size', () => {
  const { container } = withLoader(
    () => new Promise(() => undefined),
    <StillImage cameraName="Gate" time="3:05:12 PM" still={{ url: '/s', atMs: 0 }} />,
  );
  const slot = container.querySelector<HTMLElement>('[data-still]');
  expect(slot).not.toBeNull();
  expect(slot).toHaveAttribute('data-still', 'empty');
  expect(slot).toHaveTextContent('Gate');
  expect(slot).toHaveTextContent('3:05:12 PM');
  // The size is the picture's, set on the element and not by the text inside it.
  expect(slot?.style.aspectRatio).toBe('16 / 9');
  expect(STILL_ASPECT_RATIO).toBe('16 / 9');
  // Decorative: the row around it says the same in words.
  expect(slot).toHaveAttribute('aria-hidden', 'true');
});

test('the slot without a picture is read out with the camera, the time and the reason', async () => {
  withLoader(
    () => answer(404),
    <StillImage cameraName="Gate" time="3:05:12 PM" still={{ url: '/s', atMs: 0 }} />,
  );
  const slot = await screen.findByRole('img', {
    name: 'Gate at 3:05:12 PM. No recording at this time',
  });
  expect(slot).toHaveTextContent('No recording at this time');
  expect(slot.style.aspectRatio).toBe('16 / 9');
});

test('the picture names the camera and the time and keeps the slot size', async () => {
  const { container } = withLoader(
    () => answer(200, { [STILL_AT_HEADER]: '5000' }),
    <StillImage
      cameraName="Gate"
      time="3:05:12 PM"
      still={{ url: '/s', atMs: 5000 }}
      words={(ms) => String(ms)}
    />,
  );
  const picture = await screen.findByRole('img', { name: 'Gate at 3:05:12 PM' });
  expect(picture).toHaveAttribute('src', 'blob:still');
  expect(container.querySelector('[data-still]')).toHaveStyle({ aspectRatio: '16 / 9' });
  // The keyframe is the moment asked: no caption.
  expect(screen.queryByText(/Picture from/)).toBeNull();
});

test('a picture from another second than the one asked says when it is from', async () => {
  withLoader(
    () => answer(200, { [STILL_AT_HEADER]: '3000' }),
    <StillImage
      cameraName="Gate"
      time="3:05:12 PM"
      still={{ url: '/s', atMs: 5000 }}
      words={(ms) => `t${String(ms)}`}
    />,
  );
  expect(await screen.findByText('Picture from t3000')).toBeInTheDocument();
});
