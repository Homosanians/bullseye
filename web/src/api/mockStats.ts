import type { DeviceStream, StreamAudio, StreamAudioStats, StreamStats } from './types';

/** G.711 is transcoded to Opus for a browser that cannot play it; the mock has one such listener. */
function mockAudioStats(audio: StreamAudio, seconds: number): StreamAudioStats | null {
  if (audio.state !== 'on' || audio.codec === null) return null;
  const rate = audio.sampleRate ?? 8000;
  const g711 = audio.codec === 'PCMA' || audio.codec === 'PCMU';
  return {
    codec: audio.codec,
    sampleRate: rate,
    channels: audio.channels ?? 1,
    bitrateKbps: g711 ? (rate * 8) / 1000 : 32,
    framesReceived: seconds * 50,
    framesFilled: 0,
    framesDropped: 0,
    recorded: !audio.codec.startsWith('unsupported:'),
    listeners: g711 ? 0 : 1,
    transcodes: g711
      ? [
          {
            target: 'opus',
            sampleRate: 48_000,
            channels: 1,
            bitrateKbps: 24.1,
            listeners: 1,
            cpuSecondsPerSecond: 0.004,
          },
        ]
      : [],
  };
}

/**
 * What the mock says of a stream for the stats overlay: the figures the stream was measured at,
 * a little over a socket or two, and a box that is not busy. The numbers move with the clock so
 * that a poll differs from the one before. `audio` is what the stream carries as audio.
 */
export function mockStreamStats(
  stream: DeviceStream,
  nowMs: number,
  audio: StreamAudio | null = null,
): StreamStats {
  const fps = stream.frameRate ?? 25;
  const seconds = Math.floor((nowMs % 3_600_000) / 1000);
  return {
    audio: audio === null ? null : mockAudioStats(audio, seconds),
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
