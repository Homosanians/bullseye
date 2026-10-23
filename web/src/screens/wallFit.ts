/** A tile is never narrower than this: the minimum of the normal grid (screens.module.css). */
export const MIN_TILE_PX = 200;

/**
 * The number of columns that lets `count` tiles of 16:9 fill a screen of `width` by `height`
 * pixels with `gap` between them, with the biggest tiles that still fit without scrolling. Where
 * even the smallest allowed tiles do not fit, the most columns the minimum width allows: the
 * smallest tiles, and the wall scrolls. Without a size to fit, the caller's `fallback`.
 */
export function wallColumns(
  count: number,
  size: { width: number; height: number } | null,
  gap: number,
  fallback: number,
): number {
  if (size === null || size.width <= 0 || size.height <= 0 || count <= 0) return fallback;
  let widest = 1;
  for (let columns = 1; columns <= count; columns += 1) {
    const tile = (size.width - (columns - 1) * gap) / columns;
    if (tile < MIN_TILE_PX && columns > 1) break;
    widest = columns;
    const rows = Math.ceil(count / columns);
    if (rows * ((tile * 9) / 16) + (rows - 1) * gap <= size.height) return columns;
  }
  return widest;
}
