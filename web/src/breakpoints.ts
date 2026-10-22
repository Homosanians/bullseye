/**
 * The app's three layouts, defined once. Every media query on width, in the style sheets and
 * here, uses these numbers (a test reads the style sheets and refuses any other). A style sheet
 * cannot import a constant, so its queries repeat the numbers: 599 px is the phone's last width,
 * 1023 px the tablet's, 1024 px the desktop's first.
 *
 * - phone, below 600 px: a bottom navigation bar, one column, full-screen sheets;
 * - tablet, 600 to 1023 px: the icon-only rail (names are tooltips), the desktop's pages;
 * - desktop, 1024 px and up: as the design shows.
 */
export const PHONE_MAX_PX = 599;
export const TABLET_MIN_PX = 600;
export const TABLET_MAX_PX = 1023;
export const DESKTOP_MIN_PX = 1024;

export const PHONE_QUERY = `(max-width: ${String(PHONE_MAX_PX)}px)`;
export const TABLET_QUERY = `(min-width: ${String(TABLET_MIN_PX)}px) and (max-width: ${String(TABLET_MAX_PX)}px)`;
export const DESKTOP_QUERY = `(min-width: ${String(DESKTOP_MIN_PX)}px)`;

/**
 * A phone held sideways: low as well as narrow-ish. A tablet in landscape is not one (it is over
 * 500 px high), and neither is a desktop window.
 */
export const PHONE_LANDSCAPE_QUERY =
  '(orientation: landscape) and (max-height: 500px) and (pointer: coarse)';

/**
 * Where the one-camera view stacks its parts (picture on top, the time scroller lying on its
 * side under it, the thumbnails as a strip): on a phone, and on a tablet held upright, where the
 * wide layout would leave a picture the size of a postage stamp.
 */
export const STACKED_QUERY = `(max-width: ${String(PHONE_MAX_PX)}px), (max-width: ${String(TABLET_MAX_PX)}px) and (orientation: portrait)`;
