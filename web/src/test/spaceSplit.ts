import { fireEvent, within } from '@testing-library/react';

/**
 * Opens the retention's "Space split" block (retention grid plan, Task 6) when it is there and closed: the split, the
 * slider and the event share are under it. Under Fixed days without an event share there is none, and nothing happens.
 */
export function openSpaceSplit(container: HTMLElement): HTMLElement {
  const toggle = within(container).queryByRole('button', { name: 'Space split' });
  if (toggle && toggle.getAttribute('aria-expanded') !== 'true') fireEvent.click(toggle);
  return container;
}
