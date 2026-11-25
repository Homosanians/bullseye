import type { PrivacyPresets } from '../../api/types';

/**
 * The jurisdiction presets as the server lists them (1h Task 10): its presets.json, values and ids
 * the same, reasons shortened. Every preset is unverified until a qualified person checks it.
 */
export const MOCK_PRIVACY_PRESETS: PrivacyPresets = {
  notice:
    "Each preset's values are Bullseye's conservative choices, informed by the sources it names; they are not legal requirements, as none of these laws sets a number of days. A preset is not legal advice and has not been checked by a qualified person. You are responsible for meeting the law where your cameras are.",
  presets: [
    {
      id: 'eu-gdpr',
      name: 'European Union (GDPR)',
      verified: false,
      hostedSearch: false,
      summary: 'Under the GDPR, a face processed to identify someone is biometric data.',
      values: [
        { path: 'analysis.unknown_face_days', value: 3, reason: 'A few days is often enough.' },
        { path: 'analysis.face_embedding_days', value: 3, reason: 'No longer than the pictures.' },
        { path: 'recording.audio', value: false, reason: 'Off, as it is by default.' },
      ],
      sources: ['Regulation (EU) 2016/679 (GDPR), Articles 5 and 9'],
    },
    {
      id: 'uk-gdpr',
      name: 'United Kingdom (UK GDPR)',
      verified: false,
      hostedSearch: false,
      summary:
        'The UK GDPR treats biometric data used to identify someone as special category data.',
      values: [
        { path: 'analysis.unknown_face_days', value: 3, reason: 'UK law names no number of days.' },
        { path: 'analysis.face_embedding_days', value: 3, reason: 'No longer than the pictures.' },
        { path: 'recording.audio', value: false, reason: 'Off, as it is by default.' },
      ],
      sources: ['UK GDPR, Articles 5 and 9, and the Data Protection Act 2018'],
    },
    {
      id: 'us-il-bipa',
      name: 'United States, Illinois (BIPA)',
      verified: false,
      hostedSearch: false,
      summary: 'BIPA asks for informed written consent before face geometry is captured.',
      values: [
        { path: 'analysis.unknown_face_days', value: 0, reason: 'Deleted within about an hour.' },
        { path: 'analysis.face_embedding_days', value: 1, reason: 'The shortest period it takes.' },
        { path: 'recording.audio', value: false, reason: 'Off, as it is by default.' },
      ],
      sources: ['Biometric Information Privacy Act, 740 ILCS 14/15'],
    },
  ],
};
