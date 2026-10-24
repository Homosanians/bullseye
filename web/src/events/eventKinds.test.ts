import { expect, test } from 'vitest';
import { PROFILE_M_KINDS, PROFILE_T_KINDS } from '../api/types';
import { kindLook } from './eventKinds';

const ROWS = [
  ...PROFILE_T_KINDS.map((kind) => ['onvif_profile_t', kind] as const),
  ...PROFILE_M_KINDS.map((kind) => ['onvif_profile_m', kind] as const),
];

test('Every_kind_with_a_matrix_row_has_a_label_a_glyph_and_a_colour', () => {
  for (const [source, kind] of ROWS) {
    const look = kindLook(source, kind);
    expect(look.known, `${source}.${kind}`).toBe(true);
    expect(look.label).not.toBe('');
    expect(look.shape).not.toBe('dot');
    expect(look.tone).not.toBe('neutral');
  }
});

test('Two_sources_never_share_a_glyph_and_colour_for_the_same_kind', () => {
  // The source is the fill, so no two kinds of the whole set share a shape with the same fill.
  const seen = new Map<string, string>();
  for (const [source, kind] of ROWS) {
    const look = kindLook(source, kind);
    const key = `${look.shape}/${look.filled ? 'filled' : 'outlined'}`;
    expect(seen.get(key), `${source}.${kind} repeats ${seen.get(key) ?? ''}`).toBeUndefined();
    seen.set(key, `${source}.${kind}`);
  }
  // A kind name both sources send is drawn with a different fill.
  expect(kindLook('onvif_profile_t', 'person').filled).not.toBe(
    kindLook('onvif_profile_m', 'person').filled,
  );
  expect(kindLook('onvif_profile_t', 'motion').filled).toBe(false);
  expect(kindLook('onvif_profile_m', 'person').filled).toBe(true);
});

test('An_unknown_kind_gets_the_neutral_mark_and_its_own_text', () => {
  const look = kindLook('onvif_profile_t', 'vendor.RuleEngine/CellMotion');
  expect(look.known).toBe(false);
  expect(look.shape).toBe('dot');
  expect(look.tone).toBe('neutral');
  expect(look.label).toBe('Cell motion');
  expect(look.filled).toBe(false);
});
