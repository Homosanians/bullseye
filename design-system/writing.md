# Writing on screen

- **UI text goes through catalog keys** (2026-11-09). Every word a screen draws, `aria-label`s and titles included, is a key in `locales/en/<ns>.json` read with `t('screen.thing')`; English is written there first and other languages come from translation. The core's namespace is `core`, a module's is its module id.
  - **Key names:** `<screen or area>.<thing>` in camelCase, by what the text is, not what it says: `signIn.passwordsDiffer`, `signIn.createSubmit`; never `signIn.text3` or `signIn.theTwoPasswordsDiffer`. One key per use: the same English on two screens is two keys, since another language may need two words.
  - **No concatenation:** one whole sentence per message, with its values as ICU arguments (`Try again in about {seconds, plural, …}.`), never pieces joined in code. Word order differs between languages.
  - **Plurals and choices in ICU:** `{count, plural, one {# camera} other {# cameras}}` and `{role, select, …}`; never `count === 1 ? 'camera' : 'cameras'` in code. Each language brings its own plural forms.
  - **Do:** `t('signIn.tooManyAttemptsSeconds', { seconds })` over `"Too many attempts. Try again in about {seconds, plural, one {# second} other {# seconds}}."`.
  - **Don't:** `` `Too many attempts. Try again in about ${seconds} ${seconds === 1 ? 'second' : 'seconds'}.` `` (an English literal, glued, with an English plural). `web/src/i18n/untranslated.test.ts` counts the literals still on screens and lets the count only go down.

- **Sentence case** everywhere: "Add camera", "Event types", never Title Case Or CAPS. Product names keep their own case.
- **Labels are nouns, buttons are verbs.** A button names its result: "Save", "Remove camera", "Send a test e-mail"; never "OK", "Submit", "Yes". A destructive confirm repeats the verb ("Remove").
- **Short.** A label is a few words; a state or warning one line. Anything longer goes behind an (i) tip.
- **Plain words** a camera owner uses: "camera", "recording", "footage", "alert". No internal names, codes or ids on screen (a fingerprint in mono is the one exception).
- **Past tense for done, present for state:** "Saved", "Synced"; "Recording", "Connecting…". An ellipsis (…, one character) only for something still happening.
- **Numbers:** a figure and a unit with a space ("14 days", "1.2 TB", "5 sec"), tabular figures where they change, times in the box's zone and the browser's clock style.
- **Empty and error lines** say what is missing or wrong and what to do (patterns/feedback.md).
- **Read-out names** (`aria-label`, titles) say the whole thing: "More about Pre-roll", "Playhead at 13:31:55, above. Go to playhead".
- One word for one thing across the app: an Alert is never a "notification" on one screen and an "alert" on the next; event sources are never merged into one word.
- **Events, detections, alerts**: an **event** is anything that happened (camera motion, tamper, a read, a camera offline); a **detection** is an event in which an analytics saw an object (person, vehicle, animal, face, plate); an **alert** is an event that matched an alert rule, its urgency the rule's priority ("Urgent"), never another word; a **view** is a personal saved filter. "Alarm" is not used: it is kept for a control-room module where an alert must be handled. A list named "Detections" never shows motion or system events; the three lists read "Alerts", "Detections", "All events".
