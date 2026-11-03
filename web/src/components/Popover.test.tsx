import { render } from '@testing-library/react';
import { expect, test } from 'vitest';
import { Popover } from './Popover';

/*
 * A popover holds controls whose own popups are fixed to the screen (a Select's list). A transform
 * on the box would make it the frame of those, so the list would be placed against the box and push
 * it sideways; the box is placed by top and left instead.
 */
test('the box is placed by top and left, never by a transform', () => {
  const anchor = document.createElement('button');
  document.body.append(anchor);

  render(
    <Popover anchor={anchor} id="box">
      <p>inside</p>
    </Popover>,
  );

  const box = document.getElementById('box');
  expect(box?.style.position).toBe('fixed');
  expect(box?.style.transform).toBe('');
  anchor.remove();
});
