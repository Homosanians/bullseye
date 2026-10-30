import type { StreamAudio } from '../../api/types';
import { audioCodecWords, kilohertz } from '../../audio/audioWords';
import { useCameraAudio } from '../../audio/useCameraAudio';
import { Callout } from '../../components/Callout';
import { KeyValueList, type KeyValueItem } from '../../components/SidePanel';
import styles from './CameraAudioCard.module.css';

/** What a stream carries, as the card says it: "AAC, 16 kHz", or "none" when it carries no audio. */
export function streamAudioText(stream: StreamAudio): string {
  if (stream.state !== 'on' || stream.codec === null) return 'none';
  const words = audioCodecWords(stream.codec);
  return stream.sampleRate ? `${words}, ${kilohertz(stream.sampleRate)}` : words;
}

/**
 * "Audio" in the camera's panel Overview: what the camera's streams carry as audio ("Audio: AAC,
 * 16 kHz" or "Audio: none"), and a warning when the box says it cannot record it (a codec it does
 * not know, `unsupported:<x>`). A camera with no audio input has no card.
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
    <section aria-label="Audio" className={styles.card}>
      <KeyValueList items={items} />
      {unrecordable && (
        <Callout tone="warning">
          {`The server cannot record ${unrecordable.codec ? audioCodecWords(unrecordable.codec) : 'this'} audio, so this camera’s footage has no sound.`}
        </Callout>
      )}
    </section>
  );
}
