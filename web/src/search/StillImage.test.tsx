import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { act, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { STILL_ASPECT_RATIO, StillImage } from './StillImage';
import { STILL_NOT_YET_RETRY_MS } from './useStill';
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

test('the slot is a skeleton until the picture is ready and keeps its size', () => {
  const { container } = withLoader(
    () => new Promise(() => undefined),
    <StillImage cameraName="Gate" time="3:05:12 PM" still={{ url: '/s', atMs: 0 }} />,
  );
  const slot = container.querySelector<HTMLElement>('[data-still]');
  expect(slot).not.toBeNull();
  expect(slot).toHaveAttribute('data-still', 'loading');
  expect(slot?.querySelector('[data-testid="skeleton-bone"]')).not.toBeNull();
  expect(slot).not.toHaveTextContent('Gate');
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
  // The keyframe is the moment asked: its time in the chip, with no mark of another moment.
  const chip = container.querySelector('[data-still-caption]');
  expect(chip).not.toBeNull();
  expect(chip).toHaveAttribute('title', 'Picture from 5000');
  expect(chip).not.toHaveAttribute('data-still-off');
  expect(chip?.querySelector('svg')).toBeNull();
  expect(chip?.querySelector('[aria-hidden="true"]')).toHaveTextContent(/^5000$/);
  expect(screen.getByText('Picture from 5000')).toHaveClass('sr-only');
});

test('a small picture can show its time to the minute, its title keeping the seconds', async () => {
  // The CSS shows the minute's words only on a picture narrower than --size-alert-picture.
  const { container } = withLoader(
    () => answer(200, { [STILL_AT_HEADER]: '5000' }),
    <StillImage
      cameraName="Gate"
      time="3:05:12 PM"
      still={{ url: '/s', atMs: 5000 }}
      words={(ms) => `${String(ms)} s`}
      minuteWords={(ms) => `${String(ms)} min`}
    />,
  );
  await screen.findByRole('img', { name: 'Gate at 3:05:12 PM' });
  const chip = container.querySelector('[data-still-caption]');
  expect(chip).toHaveAttribute('title', 'Picture from 5000 s');
  expect(chip).toHaveAttribute('data-still-minute');
  const shown = chip?.querySelector('[aria-hidden="true"]');
  expect(shown?.children[0]).toHaveTextContent(/^5000 s$/);
  expect(shown?.children[1]).toHaveTextContent(/^5000 min$/);
});

test('a picture that does not say its keyframe shows the time it was asked at', async () => {
  const { container } = withLoader(
    () => answer(200),
    <StillImage
      cameraName="Gate"
      time="3:05:12 PM"
      still={{ url: '/s', atMs: 7000 }}
      words={(ms) => `t${String(ms)}`}
    />,
  );
  await screen.findByRole('img', { name: 'Gate at 3:05:12 PM' });
  const chip = container.querySelector('[data-still-caption]');
  expect(chip).toHaveAttribute('title', 'Picture from t7000');
  expect(chip).not.toHaveAttribute('data-still-off');
});

test('a screen that writes the time under the picture leaves the chip out, and only when it says so', async () => {
  const { container } = withLoader(
    () => answer(200, { [STILL_AT_HEADER]: '3000' }),
    <StillImage
      cameraName="Gate"
      time="3:05:12 PM"
      still={{ url: '/s', atMs: 5000 }}
      timeChip={false}
    />,
  );
  await screen.findByRole('img', { name: 'Gate at 3:05:12 PM' });
  expect(container.querySelector('[data-still-caption]')).toBeNull();
  expect(screen.queryByText(/Picture from/)).toBeNull();
});

test('a picture the loader let go while its slot was away is asked again when the slot is back', async () => {
  const observers: ((near: boolean) => void)[] = [];
  vi.stubGlobal(
    'IntersectionObserver',
    class {
      constructor(private readonly callback: (entries: { isIntersecting: boolean }[]) => void) {
        observers.push((near) => {
          this.callback([{ isIntersecting: near }]);
        });
      }
      observe() {}
      disconnect() {}
    },
  );
  let made = 0;
  vi.stubGlobal(
    'URL',
    Object.assign(URL, {
      createObjectURL: () => `blob:still-${String(++made)}`,
      revokeObjectURL: () => undefined,
    }),
  );
  const asked: string[] = [];
  // One picture kept: asking for another evicts and revokes the slot's.
  const loader = new StillLoader({
    fetch: (url) => {
      asked.push(url);
      return answer(200);
    },
    keep: 1,
  });
  render(
    <StillLoaderContext value={loader}>
      <StillImage cameraName="Gate" time="3:05:12 PM" still={{ url: '/a', atMs: 0 }} />
    </StillLoaderContext>,
  );
  const near = (on: boolean) => {
    act(() => {
      for (const observer of observers) observer(on);
    });
  };
  near(true);
  expect(await screen.findByRole('img', { name: 'Gate at 3:05:12 PM' })).toHaveAttribute(
    'src',
    'blob:still-1',
  );
  near(false);
  await act(async () => {
    await loader.load('/b', new AbortController().signal);
  });
  near(true);
  await waitFor(() => {
    expect(screen.getByRole('img', { name: 'Gate at 3:05:12 PM' })).toHaveAttribute(
      'src',
      'blob:still-3',
    );
  });
  expect(asked).toEqual(['/a', '/b', '/a']);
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
  const sentence = 'Picture from t3000, 2 sec before the event';
  const words = await screen.findByText(sentence);
  expect(words).toHaveClass('sr-only');
  // On the picture, the time alone in the same chip, with no mark: how far
  // is said in its title and to a screen reader.
  const chip = words.closest('[data-still-caption]');
  expect(chip).toHaveAttribute('title', sentence);
  expect(chip).toHaveAttribute('data-still-off', '');
  const shown = chip?.querySelector(':scope > [aria-hidden="true"]');
  expect(shown).toHaveTextContent(/^t3000$/);
  expect(chip?.querySelector('svg')).toBeNull();
});

test("an event picture shows the event's time with no mark, and says only in words that it is of another moment", async () => {
  const { container } = withLoader(
    () => answer(200, { [STILL_AT_HEADER]: '5000' }),
    <StillImage
      cameraName="Gate"
      time="16:51:10"
      still={{ url: '/s', atMs: 12_000, eventMs: 10_000 }}
      words={(ms) => `t${String(ms)}`}
    />,
  );
  const sentence = 'Picture from t5000, 5 sec before the event';
  expect(await screen.findByText(sentence)).toHaveClass('sr-only');
  const chip = container.querySelector('[data-still-caption]');
  expect(chip).toHaveAttribute('title', sentence);
  expect(chip?.querySelector(':scope > [aria-hidden="true"]')).toHaveTextContent(/^t10000$/);
  expect(chip?.querySelector('svg')).toBeNull();
});

test("an event picture on the moment asked shows the event's time", async () => {
  const { container } = withLoader(
    () => answer(200, { [STILL_AT_HEADER]: '12000' }),
    <StillImage
      cameraName="Gate"
      time="16:51:10"
      still={{ url: '/s', atMs: 12_000, eventMs: 10_000 }}
      words={(ms) => `t${String(ms)}`}
    />,
  );
  await screen.findByRole('img', { name: 'Gate at 16:51:10' });
  const chip = container.querySelector('[data-still-caption]');
  expect(chip).not.toHaveAttribute('data-still-off');
  expect(chip?.querySelector(':scope > [aria-hidden="true"]')).toHaveTextContent(/^t10000$/);
});

test('a slot with no still to ask shows the camera and the time, not a skeleton', () => {
  const { container } = withLoader(
    () => new Promise(() => undefined),
    <StillImage cameraName="Gate" time="3:05:12 PM" />,
  );
  const slot = container.querySelector<HTMLElement>('[data-still]');
  expect(slot).toHaveAttribute('data-still', 'empty');
  expect(slot).toHaveTextContent('Gate');
  expect(slot).toHaveTextContent('3:05:12 PM');
  expect(slot?.querySelector('[data-testid="skeleton-bone"]')).toBeNull();
});

test('a small slot without a picture shows a glyph, never squeezed words, and keeps its words as its name', async () => {
  // Coordinator, PR 467: below about 96 px the words of an empty slot are cut to "A fac…".
  withLoader(
    () => answer(404),
    <StillImage cameraName="Gate" time="3:05:12 PM" still={{ url: '/s', atMs: 0 }} />,
  );
  const slot = await screen.findByRole('img', {
    name: 'Gate at 3:05:12 PM. No recording at this time',
  });
  const glyph = slot.querySelector('[data-still-glyph]');
  expect(glyph?.querySelector('svg')).not.toBeNull();
  expect(glyph).toHaveAttribute('aria-hidden', 'true');
  expect(slot.querySelector('[data-still-words]')).toHaveTextContent('Gate');

  // The slot measures itself: under 96 px its words give way to the glyph, centred.
  const css = readFileSync(resolve(import.meta.dirname, 'StillImage.module.css'), 'utf8');
  const small = /@container\s*\(width < 96px\)\s*\{([\s\S]*?)\n\}/.exec(css)?.[1] ?? '';
  expect(small).toMatch(/\.words\s*\{[^}]*display:\s*none/);
  expect(small).toMatch(/\.glyph\s*\{[^}]*display:\s*flex/);
  expect(css).toMatch(/\.glyph\s*\{[^}]*display:\s*none/);
});

test('the empty slot measures its whole width: under 96 px the glyph, at 96 px and wider the words', () => {
  // PR 467 review: a container query measures inside the container's padding, so a 96 or 100 px
  // slot with 12 px of padding measured under 96 and lost its words (Search rows, the Alerts feed).
  const css = readFileSync(resolve(import.meta.dirname, 'StillImage.module.css'), 'utf8');
  const slot = /:where\(\.slot\)\s*\{([^}]*)\}/.exec(css)?.[1] ?? '';
  expect(slot).not.toMatch(/padding\s*:/);
  const words = /\n\.words\s*\{([^}]*)\}/.exec(css)?.[1] ?? '';
  expect(words).toMatch(/padding\s*:\s*var\(--space-1\) var\(--space-1-5\)/);
  // The threshold is the slot's own width: 95 px is under it, 96 px is not.
  const threshold = Number(/@container\s*\(width < (\d+)px\)\s*\{\s*\n\s*\.words/.exec(css)?.[1]);
  expect(95 < threshold).toBe(true);
  expect(96 < threshold).toBe(false);
});

test("an empty slot under its caller's chips writes no words, only the picture's time chip and a glyph", async () => {
  // The strip's kind badge sits at the top left and "+N" at the top right: words there ran under them.
  withLoader(
    () => answer(404),
    <StillImage
      cameraName="Camera 2"
      time="5:10:44 PM"
      still={{ url: '/s', atMs: 1_000, eventMs: 61_000 }}
      words={(ms) => `${String(ms)} s`}
      minuteWords={(ms) => `${String(ms)} m`}
      overlaid
    />,
  );
  const slot = await screen.findByRole('img', {
    name: 'Camera 2 at 5:10:44 PM. No recording at this time',
  });
  expect(slot).toHaveAttribute('data-still-overlaid');
  expect(slot.querySelector('[data-still-words]')).toBeNull();
  expect(slot).not.toHaveTextContent('Camera 2');
  expect(slot).not.toHaveTextContent('No recording');
  // The time sits where a picture's does, said as a picture's: the event's moment, by the minute when small.
  const chip = slot.querySelector('[data-still-caption]');
  expect(chip).toHaveAttribute('data-still-minute');
  expect(chip).toHaveTextContent('61000 s');
  expect(chip).toHaveTextContent('61000 m');
  expect(slot.querySelector('[data-still-glyph] svg')).not.toBeNull();
  // Every child is a chip or the glyph: nothing else to run under the caller's corners.
  for (const child of slot.children) {
    expect(child.matches('[data-still-caption], [data-still-glyph]')).toBe(true);
  }

  // The glyph is centred at any size, on the picture's dark base.
  const css = readFileSync(resolve(import.meta.dirname, 'StillImage.module.css'), 'utf8');
  expect(css).toMatch(/\.stillOverlaid \.glyph\s*\{[^}]*position:\s*absolute[^}]*display:\s*flex/);
  expect(css).toMatch(/:where\(\.slot\)\s*\{[^}]*background:\s*var\(--color-surface-inverse\);/);
});

test('an empty slot under chips with no time chip asked shows the glyph alone', () => {
  const { container } = withLoader(
    () => new Promise(() => undefined),
    <StillImage cameraName="Camera 2" time="5:10:44 PM" timeChip={false} overlaid />,
  );
  const slot = container.querySelector<HTMLElement>('[data-still]');
  expect(slot).toHaveAttribute('data-still', 'empty');
  expect(slot).toHaveTextContent('');
  expect(slot?.querySelector('[data-still-caption]')).toBeNull();
  expect(slot?.querySelector('[data-still-glyph]')).not.toBeNull();
});

test('a result off the screen gets its picture too, without coming into view', async () => {
  vi.stubGlobal(
    'IntersectionObserver',
    class {
      constructor(private readonly callback: (entries: { isIntersecting: boolean }[]) => void) {}
      observe() {
        // Reported off the screen, and it never scrolls into view.
        queueMicrotask(() => {
          this.callback([{ isIntersecting: false }]);
        });
      }
      disconnect() {}
    },
  );
  withLoader(
    () => answer(200),
    <StillImage cameraName="Gate" time="3:05:12 PM" still={{ url: '/far', atMs: 0 }} />,
  );
  expect(await screen.findByRole('img', { name: 'Gate at 3:05:12 PM' })).toHaveAttribute(
    'src',
    'blob:still',
  );
});

test('a picture not written yet keeps the skeleton and is asked again on screen until it is there', async () => {
  // New events from the socket stayed grey with no skeleton, since their
  // recording was still being written (409) and a slot on screen never asked again.
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  try {
    const answers = [409, 409, 200];
    let asked = 0;
    const { container } = withLoader(
      () => answer(answers[Math.min(asked++, answers.length - 1)] ?? 200),
      <StillImage cameraName="Gate" time="3:05:12 PM" still={{ url: '/s', atMs: 0 }} />,
    );
    const slot = () => container.querySelector('[data-still]');
    await act(async () => {
      await vi.advanceTimersByTimeAsync(0);
    });
    expect(asked).toBe(1);
    expect(slot()).toHaveAttribute('data-still', 'loading');
    await act(async () => {
      await vi.advanceTimersByTimeAsync(STILL_NOT_YET_RETRY_MS * 1.5);
    });
    expect(asked).toBe(2);
    expect(slot()).toHaveAttribute('data-still', 'loading');
    await act(async () => {
      await vi.advanceTimersByTimeAsync(STILL_NOT_YET_RETRY_MS * 1.5);
    });
    expect(asked).toBe(3);
    expect(slot()).toHaveAttribute('data-still', 'picture');
  } finally {
    vi.useRealTimers();
  }
});

/*
 * A moment with no recording whose object left a kept picture (its best frame): the slot shows
 * that picture, marked as one without video, and never plays over it.
 */
const KEPT = { url: '/s', atMs: 1_000, eventMs: 61_000, keptUrl: '/kept' };

function answers(byUrl: Record<string, number>) {
  const asked: string[] = [];
  const fetch: StillFetch = (url) => {
    asked.push(url);
    return answer(byUrl[url] ?? 404);
  };
  return { asked, fetch };
}

test('a moment with no recording shows the picture kept of its object, marked as without video', async () => {
  const { asked, fetch } = answers({ '/s': 404, '/kept': 200 });
  const { container } = withLoader(
    fetch,
    <StillImage
      cameraName="Gate"
      time="3:05:12 PM"
      still={KEPT}
      words={(ms) => `${String(ms)} s`}
      preview={{ cameraId: 'gate', fromMs: 0, toMs: 1 } as never}
    />,
  );
  const name = 'No recording at this time';
  const picture = await screen.findByRole('img', { name: `Gate at 3:05:12 PM. ${name}` });
  expect(picture).toHaveAttribute('src', 'blob:still');
  expect(asked).toEqual(['/s', '/kept']);
  const slot = container.querySelector('[data-still]');
  expect(slot).toHaveAttribute('data-still', 'picture');
  expect(slot?.querySelector('[data-still-no-video] svg')).not.toBeNull();
  expect(slot?.querySelector('[data-still-caption]')).toHaveTextContent('61000 s');
  // When the picture was taken is not known: the chip says what it is, never a wrong moment.
  expect(slot?.querySelector('[data-still-caption]')).toHaveAttribute('title', name);
  expect(slot).not.toHaveTextContent('Picture from');
  expect(slot?.querySelector('video')).toBeNull();
});

test('a kept picture stays when the still is asked again and the recorder is busy', async () => {
  const watchers: ((entries: { isIntersecting: boolean }[]) => void)[] = [];
  vi.stubGlobal(
    'IntersectionObserver',
    class {
      constructor(callback: (typeof watchers)[number]) {
        watchers.push(callback);
      }
      observe() {}
      disconnect() {}
    },
  );
  const scroll = (isIntersecting: boolean) =>
    act(async () => {
      for (const watcher of [...watchers]) watcher([{ isIntersecting }]);
      await new Promise((done) => setTimeout(done, 20));
    });
  let own = 404;
  const asked: string[] = [];
  const { container } = withLoader(
    (url) => {
      asked.push(url);
      return answer(url === '/s' ? own : 200);
    },
    <StillImage cameraName="Gate" time="3:05:12 PM" still={KEPT} />,
  );
  await scroll(true);
  await scroll(true);
  const slot = () => container.querySelector('[data-still]');
  expect(slot()).toHaveAttribute('data-still', 'picture');
  own = 503;
  const before = asked.filter((url) => url === '/s').length;
  await scroll(false);
  await scroll(true);
  expect(asked.filter((url) => url === '/s').length).toBeGreaterThan(before);
  expect(slot()).toHaveAttribute('data-still', 'picture');
  expect(slot()?.querySelector('[data-still-no-video]')).not.toBeNull();
});

test('the skeleton stays until the kept picture has answered: no empty tile in between', async () => {
  const { container } = withLoader(
    (url) => (url === '/s' ? answer(404) : new Promise(() => undefined)),
    <StillImage cameraName="Gate" time="3:05:12 PM" still={KEPT} />,
  );
  await act(async () => {
    await new Promise((done) => setTimeout(done, 20));
  });
  expect(container.querySelector('[data-still]')).toHaveAttribute('data-still', 'loading');
});

test('with no kept picture either, the slot is the empty one of a moment with no recording', async () => {
  const { asked, fetch } = answers({});
  const { container } = withLoader(
    fetch,
    <StillImage cameraName="Gate" time="3:05:12 PM" still={KEPT} overlaid />,
  );
  await screen.findByRole('img', { name: 'Gate at 3:05:12 PM. No recording at this time' });
  expect(asked).toEqual(['/s', '/kept']);
  expect(container.querySelector('[data-still]')).toHaveAttribute('data-still', 'none');
  expect(container.querySelector('img')).toBeNull();
});

test.each([200, 409, 422, 503])(
  'a still that answers %i never asks for the kept picture',
  async (status) => {
    const { asked, fetch } = answers({ '/s': status, '/kept': 200 });
    const { container } = withLoader(
      fetch,
      <StillImage cameraName="Gate" time="3:05:12 PM" still={KEPT} />,
    );
    await act(async () => {
      await new Promise((done) => setTimeout(done, 20));
    });
    expect(asked).not.toContain('/kept');
    expect(container.querySelector('[data-still-no-video]')).toBeNull();
  },
);

test('an empty slot is dark in every place: the lighter gray is not a picture that is missing', () => {
  const css = readFileSync(resolve(import.meta.dirname, 'StillImage.module.css'), 'utf8');
  expect(css).toMatch(/:where\(\.slot\)\s*\{[^}]*background:\s*var\(--color-surface-inverse\);/);
  expect(css).not.toContain('--color-surface-inverse-soft');
});
