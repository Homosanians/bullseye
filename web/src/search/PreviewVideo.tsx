import { useContext, useEffect, useRef, useState } from 'react';
import { useApi } from '../api/context';
import { FetchBytesContext } from '../video/context';
import { PrivacyMaskLayer } from '../video/PrivacyMaskLayer';
import { usePrivacyMasks } from '../video/privacyMasks';
import { playPreview, type PreviewClip } from './hoverPreview';
import styles from './StillImage.module.css';

/**
 * The video of a picture's hover preview (`useHoverPreview`), over its still: transparent until
 * its first frame is up, so the still shows through and never a grey box; gone when the clip
 * cannot play, the still then staying. Made only while the preview plays: its player is freed
 * when it goes. The camera's privacy masks are laid over it once it shows (the still under it is
 * masked by the box).
 */
export function PreviewVideo({ clip }: { clip: PreviewClip }) {
  const api = useApi();
  const fetchBytes = useContext(FetchBytesContext);
  const video = useRef<HTMLVideoElement>(null);
  const [shown, setShown] = useState(false);
  const [gone, setGone] = useState(false);
  const masks = usePrivacyMasks(clip.cameraId);

  useEffect(() => {
    const element = video.current;
    if (!element) return;
    const preview = playPreview({
      api,
      video: element,
      clip,
      fetchBytes,
      onShown: () => {
        setShown(true);
      },
      onGone: () => {
        setGone(true);
      },
    });
    return () => {
      preview.stop();
    };
  }, [api, fetchBytes, clip]);

  if (gone) return null;
  return (
    <>
      <video
        ref={video}
        className={styles.stillPreviewVideo}
        muted
        playsInline
        disablePictureInPicture
        aria-hidden="true"
        tabIndex={-1}
        data-preview-video=""
        data-shown={shown ? '' : undefined}
      />
      {shown && <PrivacyMaskLayer masks={masks} fit="cover" />}
    </>
  );
}
