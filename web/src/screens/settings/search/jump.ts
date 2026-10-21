import type { SearchCard } from './catalog';

/** The global layer's part of the page: not a camera's panel. */
const globalLayer = () => document.querySelector<HTMLElement>('[data-scope="global"]');

/** The first of these rows that is drawn in the global layer, with its key. */
export function drawnRow(keys: readonly string[]): { key: string; row: HTMLElement } | null {
  const layer = globalLayer();
  if (!layer) return null;
  for (const key of keys) {
    const row = Array.from(
      layer.querySelectorAll<HTMLElement>(`[data-setting-row="${CSS.escape(key)}"]`),
    ).find((candidate) => candidate.closest('[data-scope]') === layer);
    if (row) return { key, row };
  }
  return null;
}

/**
 * Focuses a card's heading on its page (an Advanced card's is its button); a card without a
 * heading of its own, the page's title. The heading scrolls into view as it takes the focus.
 */
export function focusCardHeading(card: SearchCard) {
  const layer = globalLayer();
  let target: HTMLElement | null = null;
  if (card.title !== null && layer) {
    const heading = Array.from(layer.querySelectorAll<HTMLElement>('h3')).find(
      (candidate) =>
        candidate.textContent.trim() === card.title && candidate.closest('[data-scope]') === layer,
    );
    target = heading?.querySelector<HTMLElement>('button') ?? heading ?? null;
  }
  target ??= document.querySelector<HTMLElement>('[data-settings-title]');
  if (!target) return;
  if (target.tagName !== 'BUTTON' && !target.hasAttribute('tabindex')) {
    target.setAttribute('tabindex', '-1');
  }
  target.focus();
}
