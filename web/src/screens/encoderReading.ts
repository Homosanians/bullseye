/**
 * How long a stream's reading from the camera (its video or audio encoder) is used again (owner,
 * 2026-10-29: reading over ONVIF takes long). Kept in this tab only; Refresh reads it again at once.
 */
export const ENCODER_READ_FOR_MS = 10 * 60_000;
