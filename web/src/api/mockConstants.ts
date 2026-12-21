/*
 * The values of the mocked server that a test types or counts from. They stand apart from the mock
 * so that a browser test can import them: Playwright loads its files with Node alone, which cannot
 * load what the mock imports (JSON manifests, `import.meta.glob`).
 */

/** The only login the simulated cameras accept. Test values, not real credentials. */
export const MOCK_ONVIF_USERNAME = 'onvif';
export const MOCK_ONVIF_PASSWORD = 'sim-camera-1';

/** The mock's only account. Test values, not real credentials. */
export const MOCK_ADMIN_USERNAME = 'admin';
export const MOCK_ADMIN_PASSWORD = 'sim-admin-1';

/**
 * A stall of the camera's main stream, as the mocked box has it: `MOCK_STALL_AGO_MS`
 * before the box was made, for `MOCK_STALL_MS`, main has no footage and sub has. A browser test
 * opens Playback inside it.
 */
export const MOCK_STALL_AGO_MS = 5 * 3_600_000 + 23 * 60_000;
export const MOCK_STALL_MS = 10_000;
