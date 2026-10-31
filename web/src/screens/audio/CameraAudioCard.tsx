import { useState } from 'react';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type { CameraAudio, StreamAudio, TalkFacts } from '../../api/types';
import { audioCodecWords, kilohertz } from '../../audio/audioWords';
import { useCameraAudio } from '../../audio/useCameraAudio';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { KeyValueList, type KeyValueItem } from '../../components/SidePanel';
import { Problem } from '../AdoptModal';
import { describeError, type ErrorMessage } from '../errors';
import styles from './CameraAudioCard.module.css';

/** What a stream carries, as the card says it: "AAC, 16 kHz", or "none" when it carries no audio. */
export function streamAudioText(stream: StreamAudio): string {
  if (stream.state !== 'on' || stream.codec === null) return 'none';
  const words = audioCodecWords(stream.codec);
  return stream.sampleRate ? `${words}, ${kilohertz(stream.sampleRate)}` : words;
}

/**
 * How the camera takes a voice, as the card says it: "ONVIF backchannel, G.711 µ-law, 8 kHz",
 * "Dahua audio API, G.711 A-law, 8 kHz", "not supported", or "not checked" before the box looked.
 */
export function talkText(talk: TalkFacts | null): string {
  if (talk === null) return 'not checked';
  if (!talk.supported) return 'not supported';
  const how =
    talk.how === 'onvif_backchannel'
      ? 'ONVIF backchannel'
      : talk.vendorApi
        ? `${talk.vendorApi.charAt(0).toUpperCase()}${talk.vendorApi.slice(1)} audio API`
        : 'the maker’s audio API';
  const codec = talk.codec ? audioCodecWords(talk.codec) : null;
  const rate = talk.sampleRate ? kilohertz(talk.sampleRate) : null;
  return [how, codec, rate].filter((part) => part !== null).join(', ');
}

/**
 * "Audio" in the camera's panel Overview: what the camera's streams carry as audio ("Audio: AAC,
 * 16 kHz" or "Audio: none"), whether it can be talked through ("Talk"), and a warning when the box
 * says it cannot record its audio (a codec it does not know, `unsupported:<x>`). An editor can have
 * the box check the camera again (`POST devices/{id}/audio/refresh`). A camera with no audio input
 * and no speaker, once checked, has no card.
 */
export function CameraAudioCard({ deviceId }: { deviceId: string }) {
  const api = useApi();
  const canEdit = usePermissions().has('editDeviceSettings');
  const { audio: read } = useCameraAudio(deviceId, true);
  // A check belongs to the camera it was made for: its answer, its wait and its failure never show on
  // another camera the panel switches to.
  const [check, setCheck] = useState<{
    deviceId: string;
    busy: boolean;
    failure: ErrorMessage | null;
    answer: CameraAudio | null;
  } | null>(null);
  const mine = check?.deviceId === deviceId ? check : null;
  const checking = mine?.busy ?? false;
  const failure = mine?.failure ?? null;
  const audio = mine?.answer ?? read;
  if (audio === null) return null;
  const talk = audio.talk;
  if (!audio.hasInput && talk !== null && !talk.supported) return null;

  const items: KeyValueItem[] = [];
  if (audio.hasInput) {
    const main = audio.streams.find((stream) => stream.role === 'main');
    const sub = audio.streams.find((stream) => stream.role === 'sub');
    if (main) items.push({ key: 'main', label: 'Audio', value: streamAudioText(main) });
    // The sub stream has a line of its own only when it carries something else.
    if (sub && (!main || streamAudioText(sub) !== streamAudioText(main))) {
      items.push({ key: 'sub', label: 'Sub stream audio', value: streamAudioText(sub) });
    }
  }
  items.push({ key: 'talk', label: 'Talk', value: talkText(talk) });
  const unrecordable = audio.hasInput
    ? audio.streams.find((stream) => stream.state === 'on' && !stream.recordable)
    : undefined;

  function startCheck() {
    const asked = deviceId;
    const kept = mine?.answer ?? null;
    setCheck({ deviceId: asked, busy: true, failure: null, answer: kept });
    // An answer that comes after the panel moved to another camera is dropped.
    const settle = (next: { failure: ErrorMessage | null; answer: CameraAudio | null }) => {
      setCheck((current) =>
        current?.deviceId === asked ? { deviceId: asked, busy: false, ...next } : current,
      );
    };
    api.refreshCameraAudio(asked).then(
      (answer) => {
        settle({ failure: null, answer });
      },
      (error: unknown) => {
        settle({ failure: describeError(error), answer: kept });
      },
    );
  }

  return (
    <section aria-label="Audio" className={styles.card}>
      <KeyValueList items={items} />
      {unrecordable && (
        <Callout tone="warning">
          {`The server cannot record ${unrecordable.codec ? audioCodecWords(unrecordable.codec) : 'this'} audio, so this camera’s footage has no sound.`}
        </Callout>
      )}
      {canEdit && (
        <div className={styles.actions}>
          <Button disabled={checking} onClick={startCheck}>
            Check again
          </Button>
        </div>
      )}
      {failure && <Problem message={failure} />}
    </section>
  );
}
