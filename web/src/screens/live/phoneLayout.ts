/** Where the one-camera view and the Live grid put their time scroller, by the screen's shape. */
export interface LiveLayoutInput {
  /** PHONE_UPRIGHT_QUERY: a phone held upright. */
  phoneUpright: boolean;
  /** STACKED_QUERY: a phone, or a tablet held upright. */
  stacked: boolean;
  /** PHONE_LANDSCAPE_QUERY: a phone held sideways. */
  landscape: boolean;
}

export interface LiveLayout {
  /**
   * The one-camera view's scroller: standing up beside the picture (the wide layout), and on a
   * phone held upright, where it fills the height under the picture; lying on its side under the
   * picture of an upright tablet, and over the picture of a phone held sideways.
   */
  stageScroller: 'vertical' | 'horizontal';
  /**
   * The grid's scroller: a column beside the pictures (wide), a row above them (an upright
   * tablet, a phone held sideways), or out of sight on a phone held upright, where the grid is
   * today's Alerts and the cameras. Out of sight it stays mounted: the
   * grid's Playback reads the footage it loads.
   */
  gridScroller: 'column' | 'row' | 'hidden';
  /**
   * The event pictures beside the standing scale are open until this browser closes them: on a
   * phone held upright the scale has the width for them, and they are the point of it.
   */
  picturesByDefault: boolean;
  /** Over the grid of a phone held upright: today's Alert counts and the strip of recent Alerts. */
  alerts: boolean;
  /**
   * The one-camera view's strip of the other cameras: on a phone held upright it is left out (owner,
   * 2026-10-28), the picture alone on top; elsewhere it is where the layout puts it.
   */
  stageStrip: boolean;
  /**
   * The standing scroller of a phone held upright: LIVE at the top, a zoom button at the top right,
   * the date as a chip at the bottom left and a round Live button at the bottom right, the event
   * filter in the bar's "⋯".
   */
  phoneScroller: boolean;
}

export function liveLayout({ phoneUpright, stacked, landscape }: LiveLayoutInput): LiveLayout {
  // A small phone held sideways can match both; sideways wins, as in the style sheets.
  const upright = phoneUpright && !landscape;
  return {
    stageScroller: upright ? 'vertical' : stacked || landscape ? 'horizontal' : 'vertical',
    gridScroller: upright ? 'hidden' : stacked || landscape ? 'row' : 'column',
    picturesByDefault: upright,
    alerts: upright,
    stageStrip: !upright,
    phoneScroller: upright,
  };
}
