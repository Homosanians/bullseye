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

/**
 * The two wide classes of the Live grid's Auto columns (`autoClassColumns` in
 * screens/live/layout.ts): a Full HD wall or TV from 1920 px, and 1440p or a 4K TV at 100 % from
 * 2560 px. They are not layouts of the app, and they are used in TypeScript only: no style sheet
 * needs a query on them.
 */
export const WIDE_MIN_PX = 1920;
export const XWIDE_MIN_PX = 2560;

/**
 * At this width and below, the one-camera view's other cameras lie in one row under the picture
 * whatever View options say: beside the scroller and the picture, a column of them
 * leaves the picture too small. Used in TypeScript only (Live sets `data-thumbs`).
 */
export const THUMBS_BOTTOM_MAX_PX = 1300;

/**
 * From this width a side panel docks beside its page; below it the panel is modal, over the page
 * (layout.md: "Side panels dock from 1230"). Devices' columns: rail 50 + folded filters 48 +
 * padding 32 + panel 400 + 700 = 1230 px. Settings: rail 50 + menu 248 + padding 48 + panel 400
 * leaves the content 484 px here, and only 22 px at 768 (a column one letter wide). Used in
 * TypeScript only (`usePanelDocks`).
 */
export const PANEL_DOCK_MIN_PX = 1230;

/**
 * A camera's panel (560 px, `--size-camera-panel`) docks only where the page column beside it keeps
 * at least 600 px; narrower, it opens over the page (owner, PR 478 review: at 1230 px Settings ›
 * Cameras kept 484 px and its table scrolled inside). Devices: rail 50 + folded filters 48 +
 * padding 32 + 560 + the docked table's own 700 = 1390 px (with 600 the docked table, 700 wide,
 * scrolled inside at 1366). Settings › Cameras: rail 50 + menu 248 + padding 48 + 560 +
 * 600 = 1506 px. Used in TypeScript only.
 */
export const DEVICES_CAMERA_DOCK_MIN_PX = 1390;
export const SETTINGS_CAMERA_DOCK_MIN_PX = 1506;
export const DEVICES_CAMERA_UNDOCKED_QUERY = `(max-width: ${String(DEVICES_CAMERA_DOCK_MIN_PX - 1)}px)`;
export const SETTINGS_CAMERA_UNDOCKED_QUERY = `(max-width: ${String(SETTINGS_CAMERA_DOCK_MIN_PX - 1)}px)`;

/**
 * Below 820 px the settings use the phone's list-then-page navigation: the section list is a page
 * of its own and a section takes the whole width (owner, PR 478 re-review: beside the 248 px menu
 * a 640 px window left the rows 202 px). A style sheet may use it (`SettingsLayout.module.css`).
 */
export const SETTINGS_MENU_PAGE_MAX_PX = 819;
export const SETTINGS_MENU_PAGE_QUERY = `(max-width: ${String(SETTINGS_MENU_PAGE_MAX_PX)}px)`;

/**
 * Up to 767 px a tablet's top bar shows the health status as the phone's dot and icon: beside the
 * mode, the theme, View options and Full screen its words would be cut. From
 * 768 px the words are whole. A style sheet may use it (`screens.module.css`, the health button).
 */
export const TOP_BAR_HEALTH_ICON_MAX_PX = 767;

export const PHONE_QUERY = `(max-width: ${String(PHONE_MAX_PX)}px)`;
/** Too narrow for a side panel to dock beside its page: it opens over the page instead. */
export const PANEL_UNDOCKED_QUERY = `(max-width: ${String(PANEL_DOCK_MIN_PX - 1)}px)`;
export const TABLET_QUERY = `(min-width: ${String(TABLET_MIN_PX)}px) and (max-width: ${String(TABLET_MAX_PX)}px)`;
export const DESKTOP_QUERY = `(min-width: ${String(DESKTOP_MIN_PX)}px)`;
export const THUMBS_BOTTOM_QUERY = `(max-width: ${String(THUMBS_BOTTOM_MAX_PX)}px)`;

/**
 * A phone held sideways: low as well as narrow-ish. A tablet in landscape is not one (it is over
 * 500 px high), and neither is a desktop window.
 */
export const PHONE_LANDSCAPE_QUERY =
  '(orientation: landscape) and (max-height: 500px) and (pointer: coarse)';

/** A precise pointer (a mouse): the speaker's volume slider, the wheel over a player control. */
export const FINE_POINTER_QUERY = '(pointer: fine)';

/** A finger on a touch screen: a menu opens in a sheet there (`MenuButton` `sheet`). */
export const COARSE_POINTER_QUERY = '(pointer: coarse)';

/**
 * Where the one-camera view stacks its parts (picture on top, the time scroller standing under it
 * in the rest of the height, the thumbnails as a strip): on a phone, and on a tablet held upright, where the
 * wide layout would leave a picture the size of a postage stamp.
 */
export const STACKED_QUERY = `(max-width: ${String(PHONE_MAX_PX)}px), (max-width: ${String(TABLET_MAX_PX)}px) and (orientation: portrait)`;

/**
 * A phone held upright: the one-camera view puts the other cameras in a strip on top, the picture
 * under them, one row of controls, and the time scroller standing up in the rest of the height;
 * the Live grid hides its time scroller in a sheet. A phone held sideways is PHONE_LANDSCAPE_QUERY.
 */
export const PHONE_UPRIGHT_QUERY = `(max-width: ${String(PHONE_MAX_PX)}px) and (orientation: portrait)`;
