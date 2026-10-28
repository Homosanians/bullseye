/** Where the one-camera view and the Live grid put their time scroller, by the screen's shape. */
export interface LiveLayoutInput {
  /** PHONE_UPRIGHT_QUERY: a phone held upright. */
  phoneUpright: boolean;
  /** STACKED_QUERY: a phone, or a tablet held upright. */
  stacked: boolean;
  /** PHONE_LANDSCAPE_QUERY: a phone held sideways. */
  landscape: boolean;
  /** View options, this browser: the grid's timeline on a phone held upright (`livePrefs`). */
  gridTimeline?: boolean;
  /** The grid plays a recording (Recordings): on a phone its timeline shows whatever the option. */
  gridPlayback?: boolean;
  /** View options, this browser: the other cameras' strip over one camera on a phone held upright. */
  otherStrip?: boolean;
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
   * grid's Playback reads the footage it loads. Where View options ask for it, or while the grid
   * plays a recording, it stands under a compact block of the cameras, down to the bottom bar:
   * the one-camera view's phone scale.
   */
  gridScroller: 'column' | 'row' | 'hidden' | 'phoneVertical';
  /**
   * The event pictures beside the standing scale are open until this browser closes them: on a
   * phone held upright the scale has the width for them, and they are the point of it.
   */
  picturesByDefault: boolean;
  /**
   * A phone held upright reads today's Alerts once for its grid: for the counts and the strip over
   * the cameras, and for the pictures of the grid's standing scale.
   */
  alerts: boolean;
  /**
   * Today's Alert counts and the strip of recent Alerts over the grid: only while the grid shows
   * no timeline. With the standing scale the block of cameras takes their place, and the scale's
   * pictures show the Alerts.
   */
  alertsOverGrid: boolean;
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

export function liveLayout({
  phoneUpright,
  stacked,
  landscape,
  gridTimeline = false,
  gridPlayback = false,
  otherStrip = false,
}: LiveLayoutInput): LiveLayout {
  // A small phone held sideways can match both; sideways wins, as in the style sheets.
  const upright = phoneUpright && !landscape;
  const gridScroller: LiveLayout['gridScroller'] = upright
    ? gridTimeline || gridPlayback
      ? 'phoneVertical'
      : 'hidden'
    : stacked || landscape
      ? 'row'
      : 'column';
  return {
    stageScroller: upright ? 'vertical' : stacked || landscape ? 'horizontal' : 'vertical',
    gridScroller,
    picturesByDefault: upright,
    alerts: upright,
    alertsOverGrid: upright && gridScroller === 'hidden',
    stageStrip: !upright || otherStrip,
    phoneScroller: upright,
  };
}
