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
   * tablet, a phone held sideways), or hidden in a sheet a button opens (a phone held upright).
   */
  gridScroller: 'column' | 'row' | 'sheet';
  /**
   * The event pictures beside the standing scale are open until this browser closes them: on a
   * phone held upright the scale has the width for them, and they are the point of it.
   */
  picturesByDefault: boolean;
  /** One row of controls under the picture, the rarer ones behind a "⋯". */
  compactBar: boolean;
}

export function liveLayout({ phoneUpright, stacked, landscape }: LiveLayoutInput): LiveLayout {
  // A small phone held sideways can match both; sideways wins, as in the style sheets.
  const upright = phoneUpright && !landscape;
  return {
    stageScroller: upright ? 'vertical' : stacked || landscape ? 'horizontal' : 'vertical',
    gridScroller: upright ? 'sheet' : stacked || landscape ? 'row' : 'column',
    picturesByDefault: upright,
    compactBar: upright,
  };
}
