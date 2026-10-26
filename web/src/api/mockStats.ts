import type { DeviceStream, StreamStats } from './types';

/**
 * What the mock says of a stream for the stats overlay: the figures the stream was measured at,
 * a little over a socket or two, and a box that is not busy. The numbers move with the clock so
 * that a poll differs from the one before.
 */
export function mockStreamStats(stream: DeviceStream, nowMs: number): StreamStats {
  const fps = stream.frameRate ?? 25;
  const seconds = Math.floor((nowMs % 3_600_000) / 1000);
  return {
    role: stream.role,
    state: stream.state,
    at: new Date(nowMs).toISOString(),
    ingest: {
      codec: stream.codec,
      width: stream.width,
      height: stream.height,
      framesPerSecond: fps,
      bitrateKbps: stream.bitrateKbps ?? 4096,
      gopSeconds: stream.gopSeconds ?? 2,
      framesReceived: Math.round(seconds * fps),
      framesWritten: Math.round(seconds * fps),
      framesDropped: 0,
      lastFrameAgeMs: 40,
      clockDriftMs: 12.5,
      reconnects: 0,
      lastStall: null,
    },
    relay: {
      viewers: 1,
      waitingBytes: 0,
      viewersTooSlow: 0,
      sockets: 1,
      items: [
        {
          bytesSent: seconds * 512_000,
          sendingForMs: 0,
          slowSends: 0,
          longestSendMs: 18,
          openMs: 60_000,
        },
      ],
    },
    box: {
      mediaCpuPercent: 7.5,
      controlCpuPercent: 2.1,
      systemCpuPercent: 18.4,
      mediaWorkingSetBytes: 180_000_000,
      controlWorkingSetBytes: 95_000_000,
    },
  };
}
