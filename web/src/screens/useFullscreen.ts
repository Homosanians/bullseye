import { useEffect, useState, type RefObject } from 'react';

/** Whether this browser can show an element full screen (not, for one, Safari on an iPhone). */
export function canFullscreen(): boolean {
  // Not there at all in some browsers, whatever the types say.
  return (
    typeof document !== 'undefined' && (document.fullscreenEnabled as boolean | undefined) === true
  );
}

/**
 * Full screen for the figure of the one-camera view: whether it is, whether the browser can,
 * and the toggle. Leaving the view leaves full screen too.
 */
export function useFullscreen(figure: RefObject<HTMLElement | null>) {
  const [full, setFull] = useState(false);

  useEffect(() => {
    const onChange = () => {
      setFull(document.fullscreenElement != null && document.fullscreenElement === figure.current);
    };
    document.addEventListener('fullscreenchange', onChange);
    return () => {
      document.removeEventListener('fullscreenchange', onChange);
    };
  }, [figure]);

  useEffect(
    () => () => {
      if (document.fullscreenElement != null && document.fullscreenElement === figure.current) {
        document.exitFullscreen().catch(() => undefined);
      }
    },
    [figure],
  );

  const toggle = () => {
    const element = figure.current;
    if (!element) return;
    if (full) {
      document.exitFullscreen().catch(() => undefined);
    } else {
      element.requestFullscreen().catch(() => undefined);
    }
  };

  return { supported: canFullscreen(), full, toggle };
}
