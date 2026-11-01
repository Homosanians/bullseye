/**
 * Features whose setting exists on the server before the feature itself works. A setting with no
 * working feature behind it is not shown: its rows and its settings search
 * entry wait for its switch here, while the stored value and the API stay as they are.
 */

/**
 * Face recognition (`analysis.face_recognition`). Block 1h switches it on once faces are
 * recognised. Typed as a boolean, not the literal, so the code that waits on it is checked as if
 * it were on.
 */
export const FACE_RECOGNITION_AVAILABLE: boolean = false;
