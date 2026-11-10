import { act, render, screen } from '@testing-library/react';
import { afterEach, expect, test, vi } from 'vitest';
import { HeldPicture } from './HeldPicture';
import { PictureLayer, type ReadyPicture } from './pictureLayer';

/*
 * A picture over a tile is replaced only by one that is ready (the phone's
 * scrub flickered the background between two pictures): decoded off the screen, then drawn over
 * the last one; never cleared in between, a late or broken one dropped.
 */

afterEach(() => {
  vi.restoreAllMocks();
  // A test that stood in for the browser's decode takes it away again, whatever it came to.
  delete (HTMLImageElement.prototype as Partial<HTMLImageElement>).decode;
});

/** The browser's decode of each picture, let through one by one by the test. */
function holdDecodes(): (() => void)[] {
  const waits: (() => void)[] = [];
  Object.defineProperty(HTMLImageElement.prototype, 'decode', {
    configurable: true,
    value: () =>
      new Promise<void>((resolve) => {
        waits.push(resolve);
      }),
  });
  return waits;
}

interface Decoding {
  src: string;
  done: (picture?: Partial<ReadyPicture>) => void;
  fail: () => void;
}

function layer() {
  const decoding: Decoding[] = [];
  const painted: string[] = [];
  const shown: (string | null)[] = [];
  const released: string[] = [];
  const pictures = new PictureLayer({
    decode: (src) =>
      new Promise<ReadyPicture>((resolve, reject) => {
        decoding.push({
          src,
          done: (picture) => {
            resolve({
              image: { src } as unknown as CanvasImageSource,
              width: 640,
              height: 360,
              release: () => released.push(src),
              ...picture,
            });
          },
          fail: () => {
            reject(new Error('broken'));
          },
        });
      }),
    paint: (picture) => {
      painted.push((picture.image as unknown as { src: string }).src);
      return true;
    },
    onShown: (src) => shown.push(src),
  });
  const decoded = (src: string) => decoding.find((each) => each.src === src);
  return { pictures, decoded, painted, shown, released };
}

const settle = () => act(() => Promise.resolve());

test('a picture is drawn only once decoded, and the last stays on screen until then', async () => {
  const { pictures, decoded, painted, shown } = layer();
  pictures.show('blob:1');
  expect(painted).toEqual([]);
  decoded('blob:1')?.done();
  await settle();
  expect(painted).toEqual(['blob:1']);
  expect(pictures.current).toBe('blob:1');

  pictures.show('blob:2');
  await settle();
  // Asked for, not ready: the first is still the one on screen, never nothing.
  expect(pictures.current).toBe('blob:1');
  expect(shown).toEqual(['blob:1']);
  decoded('blob:2')?.done();
  await settle();
  expect(painted).toEqual(['blob:1', 'blob:2']);
  expect(shown).toEqual(['blob:1', 'blob:2']);
});

test('a picture decoded after a newer one was drawn is late, and is let go without a draw', async () => {
  const { pictures, decoded, painted, released } = layer();
  pictures.show('blob:old');
  pictures.show('blob:new');
  decoded('blob:new')?.done();
  await settle();
  decoded('blob:old')?.done();
  await settle();
  expect(painted).toEqual(['blob:new']);
  expect(pictures.current).toBe('blob:new');
  expect(released).toEqual(['blob:new', 'blob:old']);
});

test('an older picture that is ready first is drawn, and the newer one replaces it when ready', async () => {
  const { pictures, decoded, painted } = layer();
  pictures.show('blob:a');
  pictures.show('blob:b');
  decoded('blob:a')?.done();
  await settle();
  decoded('blob:b')?.done();
  await settle();
  expect(painted).toEqual(['blob:a', 'blob:b']);
  expect(pictures.current).toBe('blob:b');
});

test('a picture that cannot be decoded leaves the last one on screen', async () => {
  const { pictures, decoded, painted, shown } = layer();
  pictures.show('blob:good');
  decoded('blob:good')?.done();
  await settle();
  pictures.show('blob:broken');
  decoded('blob:broken')?.fail();
  await settle();
  expect(painted).toEqual(['blob:good']);
  expect(shown).toEqual(['blob:good']);
});

test('none takes the picture away, and what was still on its way is never drawn after', async () => {
  const { pictures, decoded, painted, shown } = layer();
  pictures.show('blob:1');
  decoded('blob:1')?.done();
  await settle();
  pictures.show('blob:2');
  pictures.show(null);
  expect(shown).toEqual(['blob:1', null]);
  decoded('blob:2')?.done();
  await settle();
  expect(painted).toEqual(['blob:1']);
  expect(pictures.current).toBeNull();
});

test('a picture that fails to draw leaves the last one', async () => {
  const shown: (string | null)[] = [];
  let draws = 0;
  const pictures = new PictureLayer({
    decode: () => Promise.resolve({ image: {} as CanvasImageSource, width: 1, height: 1 }),
    paint: () => (draws += 1) === 1,
    onShown: (src) => shown.push(src),
  });
  pictures.show('blob:1');
  await settle();
  pictures.show('blob:2');
  await settle();
  expect(shown).toEqual(['blob:1']);
  expect(pictures.current).toBe('blob:1');
});

test('the canvas is shown only once it holds a picture, and is never emptied between two', async () => {
  const draw = vi.fn();
  vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue({
    drawImage: draw,
  } as unknown as CanvasRenderingContext2D);
  const waits = holdDecodes();
  const view = render(<HeldPicture className="layer" testId="picture" src="blob:1" />);
  const canvas = () => screen.queryByTestId('picture');
  // Made to be drawn on, but not shown: no background stands where the video was.
  expect(canvas()).toBeInTheDocument();
  expect(canvas()).not.toHaveAttribute('data-held');
  await act(async () => {
    waits[0]?.();
    await Promise.resolve();
  });
  expect(canvas()).toHaveAttribute('data-held');
  expect(canvas()).toHaveAttribute('data-picture', 'blob:1');

  view.rerender(<HeldPicture className="layer" testId="picture" src="blob:2" />);
  // The next is on its way: the first stays, shown.
  expect(canvas()).toHaveAttribute('data-held');
  expect(canvas()).toHaveAttribute('data-picture', 'blob:1');
  await act(async () => {
    waits[1]?.();
    await Promise.resolve();
  });
  expect(canvas()).toHaveAttribute('data-picture', 'blob:2');
  expect(draw).toHaveBeenCalledTimes(2);

  view.rerender(<HeldPicture className="layer" testId="picture" src={null} />);
  expect(canvas()).not.toBeInTheDocument();
});

test('the picture is told on screen only once the canvas shows it, so a hold over it can go then', async () => {
  vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue({
    drawImage: vi.fn(),
  } as unknown as CanvasRenderingContext2D);
  const waits = holdDecodes();
  const seen: (string | null)[] = [];
  const onShown = vi.fn((src: string) => {
    // Shown in the same task as it was drawn, before any render: no frame without a picture.
    seen.push(screen.getByTestId('picture').getAttribute('data-held'));
    expect(screen.getByTestId('picture')).toHaveAttribute('data-picture', src);
  });
  render(<HeldPicture className="layer" testId="picture" src="blob:1" onShown={onShown} />);
  expect(onShown).not.toHaveBeenCalled();

  await act(async () => {
    waits[0]?.();
    await Promise.resolve();
  });

  expect(onShown).toHaveBeenCalledWith(
    'blob:1',
    expect.objectContaining({ image: expect.any(HTMLImageElement) as unknown }),
  );
  expect(seen).toEqual(['']);
});
