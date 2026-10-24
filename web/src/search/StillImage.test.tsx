import { render } from '@testing-library/react';
import { expect, test } from 'vitest';
import { STILL_ASPECT_RATIO, StillImage } from './StillImage';

test('the slot shows the camera and the time until the picture is ready and keeps its size', () => {
  const { container } = render(<StillImage cameraName="Gate" time="3:05:12 PM" />);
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
