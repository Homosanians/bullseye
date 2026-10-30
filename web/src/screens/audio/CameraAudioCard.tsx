import type { StreamAudio } from '../../api/types';
import { useCameraAudio } from '../../audio/useCameraAudio';
import { Callout } from '../../components/Callout';
import { KeyValueList, type KeyValueItem } from '../../components/SidePanel';
import timeStyles from '../settings/time.module.css';

/** A camera's or an encoder's audio codec in words: 'PCMA' and 'G711' are G.711, 'unsupported:x' is x. */
export function audioCodecWords(codec: string): string {
  const name = codec.startsWith('unsupported:') ? codec.slice('unsupported:'.length) : codec;
  switch (name.toUpperCase()) {
    case 'PCMA':
    case 'PCMU':
    case 'G711':
      return 'G.711';
    case 'G726':
      return 'G.726';
    case 'OPUS':
      return 'Opus';
    case 'AAC':
      return 'AAC';
    default:
      return name;
  }
}

/** What a stream carries, as the card says it: "AAC, 16 kHz", or "none" when it carries no audio. */
export function streamAudioText(stream: StreamAudio): string {
  if (stream.state !== 'on' || stream.codec === null) return 'none';
  const words = audioCodecWords(stream.codec);
  return stream.sampleRate ? `${words}, ${String(stream.sampleRate / 1000)} kHz` : words;
}

/**
 * "Audio" in the camera's panel Overview: what the camera's streams carry as audio ("Audio: AAC,
 * 16 kHz" or "Audio: none"), and a warning when the box says it cannot record it (G.726, D4). A
 * camera with no audio input has no card.
 */
export function CameraAudioCard({ deviceId }: { deviceId: string }) {
  const { audio } = useCameraAudio(deviceId, true);
  if (audio === null || !audio.hasInput) return null;

  const main = audio.streams.find((stream) => stream.role === 'main');
  const sub = audio.streams.find((stream) => stream.role === 'sub');
  const items: KeyValueItem[] = [];
  if (main) items.push({ key: 'main', label: 'Audio', value: streamAudioText(main) });
  // The sub stream has a line of its own only when it carries something else.
  if (sub && (!main || streamAudioText(sub) !== streamAudioText(main))) {
    items.push({ key: 'sub', label: 'Sub stream audio', value: streamAudioText(sub) });
  }
  const unrecordable = audio.streams.find((stream) => stream.state === 'on' && !stream.recordable);

  return (
    <section aria-label="Audio" className={timeStyles.clockCard}>
      <KeyValueList items={items} />
      {unrecordable && (
        <Callout tone="warning">
          {`The server cannot record ${unrecordable.codec ? audioCodecWords(unrecordable.codec) : 'this'} audio, so this camera’s footage has no sound.`}
        </Callout>
      )}
    </section>
  );
}
