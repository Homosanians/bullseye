import { expect, test } from 'vitest';
import { DETECTOR_LABELS, PROFILE_M_KINDS, PROFILE_T_KINDS } from '../api/types';
import { KIND_ICONS, Walking } from './EventGlyph';
import { isDrawnSource, kindLook } from './eventKinds';

const ROWS = [
  ...PROFILE_T_KINDS.map((kind) => ['onvif_profile_t', kind] as const),
  ...PROFILE_M_KINDS.map((kind) => ['onvif_profile_m', kind] as const),
  ...DETECTOR_LABELS.map((kind) => ['server_analytics', kind] as const),
];

test('Every_kind_with_a_matrix_row_has_a_label_a_glyph_and_a_colour', () => {
  for (const [source, kind] of ROWS) {
    const look = kindLook(source, kind);
    expect(look.known, `${source}.${kind}`).toBe(true);
    expect(look.label).not.toBe('');
    expect(look.icon).not.toBe('dot');
    expect(look.tone).not.toBe('neutral');
  }
});

test('Every_kind_of_the_catalogue_has_a_pictogram_of_its_own_never_the_fallback_dot', () => {
  const kindOf = new Map<string, string>();
  for (const [source, kind] of ROWS) {
    const { icon } = kindLook(source, kind);
    expect(icon, `${source}.${kind}`).not.toBe('dot');
    expect(KIND_ICONS[icon], `${source}.${kind}`).toBeDefined();
    expect(KIND_ICONS[icon]).not.toBe(KIND_ICONS.dot);
    // One pictogram is one kind: two kinds never share one.
    expect(kindOf.get(icon) ?? kind, `${source}.${kind} shares ${icon}`).toBe(kind);
    kindOf.set(icon, kind);
  }
});

test('Two_sources_never_share_a_glyph_and_colour_for_the_same_kind', () => {
  // The source is the fill, so no two kinds of the whole set share a pictogram with the same fill.
  const seen = new Map<string, string>();
  for (const [source, kind] of ROWS) {
    const look = kindLook(source, kind);
    const key = `${look.icon}/${look.fill}`;
    expect(seen.get(key), `${source}.${kind} repeats ${seen.get(key) ?? ''}`).toBeUndefined();
    seen.set(key, `${source}.${kind}`);
  }
  // A kind name both sources send is drawn with a different fill.
  expect(kindLook('onvif_profile_t', 'person').fill).not.toBe(
    kindLook('onvif_profile_m', 'person').fill,
  );
  expect(kindLook('onvif_profile_t', 'motion').fill).toBe('outlined');
  expect(kindLook('onvif_profile_m', 'person').fill).toBe('filled');
});

test('Bullseye_detections_have_a_look_of_their_own_told_apart_from_the_camera_by_the_fill', () => {
  for (const kind of DETECTOR_LABELS) {
    const look = kindLook('server_analytics', kind);
    expect(look.known, kind).toBe(true);
    expect(look.icon).not.toBe('dot');
    expect(look.tone).not.toBe('neutral');
    expect(look.fill).toBe('tinted');
    expect(look.sourceLabel).toBe('Bullseye detections');
  }
  // The same kind keeps its pictogram: the fill says the source.
  expect(kindLook('server_analytics', 'person').icon).toBe(
    kindLook('onvif_profile_m', 'person').icon,
  );
  for (const kind of ['plate', 'face']) {
    expect(kindLook('server_analytics', kind).icon).toBe(kindLook('onvif_profile_m', kind).icon);
  }
  expect(kindLook('onvif_profile_m', 'person').fill).toBe('filled');
  expect(kindLook('onvif_profile_t', 'motion').fill).toBe('outlined');
});

test('Only_detections_are_drawn_never_plain_motion_of_our_own_nor_the_system', () => {
  expect(isDrawnSource('onvif_profile_t')).toBe(true);
  expect(isDrawnSource('onvif_profile_m')).toBe(true);
  expect(isDrawnSource('server_analytics')).toBe(true);
  expect(isDrawnSource('server_motion')).toBe(false);
  expect(isDrawnSource('system')).toBe(false);
});

test('An_unknown_kind_gets_the_neutral_mark_and_its_own_text', () => {
  const look = kindLook('onvif_profile_t', 'vendor.RuleEngine/CellMotion');
  expect(look.known).toBe(false);
  expect(look.icon).toBe('dot');
  expect(look.tone).toBe('neutral');
  expect(look.label).toBe('Cell motion');
  expect(look.fill).toBe('outlined');
});

test('A_person_is_our_own_walking_figure', () => {
  expect(KIND_ICONS.person).toBe(Walking);
  expect(KIND_ICONS[kindLook('server_analytics', 'person').icon]).toBe(Walking);
});
