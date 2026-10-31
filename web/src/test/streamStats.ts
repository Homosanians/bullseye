import type { StreamStats } from '../api/types';

/** A healthy stream's stats; a test changes what it is about. */
export function stats(change: Partial<StreamStats['ingest']> = {}): StreamStats {
  return {
    role: 'main',
    state: 'receiving',
    at: '2026-10-24T08:00:00.000Z',
    ingest: {
      codec: 'avc1.640028',
      width: 2560,
      height: 1440,
      framesPerSecond: 20,
      bitrateKbps: 6000,
      gopSeconds: 2,
      framesReceived: 1000,
      framesWritten: 1000,
      framesDropped: 0,
      lastFrameAgeMs: 50,
      clockDriftMs: 4.2,
      reconnects: 0,
      lastStall: null,
      ...change,
    },
    relay: {
      viewers: 1,
      waitingBytes: 0,
      viewersTooSlow: 0,
      sockets: 1,
      items: [
        { bytesSent: 5_000_000, sendingForMs: 0, slowSends: 0, longestSendMs: 10, openMs: 30_000 },
      ],
    },
    box: {
      mediaCpuPercent: 10,
      controlCpuPercent: 3,
      systemCpuPercent: 25,
      mediaWorkingSetBytes: 200 * 1024 * 1024,
      controlWorkingSetBytes: 100 * 1024 * 1024,
    },
    audio: null,
  };
}
