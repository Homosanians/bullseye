/** The (i) texts of the talk settings, shared by the panel and the settings search. */
export const TALK_INFO = {
  loudness:
    'Automatic brings your voice to one loud level that stays clear of distortion, whatever the microphone gives: quiet speech up, shouting down, and the noise between words left as it is. Manual: set the boost and the compressor yourself.',
  noiseSuppression:
    "The browser's own: it takes out steady noise, and on some microphones quiet syllables with it. Try it off with the gate on.",
  echoCancellation:
    "The browser's own: it keeps the camera's sound, played by this device, out of your voice.",
  aiNoiseRemoval:
    "A small neural network in this browser takes out noise and keeps quiet syllables. It loads about 15 MB the first time and delays the voice by about 30 ms. With it on, turn the browser's noise suppression off.",
  aiStrength:
    'How far AI noise removal may turn noise down. Full takes out all it can, for a loud place; a lower setting leaves a little of the room in and sounds more natural.',
  autoGainControl: "The browser's own: it evens out loud and quiet microphones, slowly.",
  boost:
    'Raises the whole voice before the gate and the compressor. Loud peaks are rounded off rather than clipped.',
  gate: 'Turns the microphone down between words, so room noise is not sent. It stays open a moment after a word, so its quiet end is kept.',
  compressor:
    'Brings quiet and loud speech closer together and raises the result, so quiet syllables reach the camera.',
  level:
    'Speak as you would to the camera. Microphone is what the browser gives; Sent is what goes to the camera.',
} as const;
