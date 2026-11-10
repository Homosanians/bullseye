---
title: Licence plates
---

# Licence plates

With the Licence plates module on, Bullseye reads the plates of vehicles from a camera's recorded main stream. Each read is shown on the Plates screen with its crop, its text, the camera and the time.

## Plate formats

The plate reader sees one character per place and is often torn between look-alikes: 0 and O, 8 and B. A plate format says which characters a country's plate allows at each place, so the reader's doubt is settled the way the plate itself allows.

- **A format is data.** Each one lists its places (a Russian car plate: a letter, three digits, two letters, then a region of two or three digits), its layout, and the letters of other alphabets that stand for its own (the twelve Cyrillic letters that look Latin). A new country is a new entry in the module's formats file, never new code.
- **Only the Russian car format ships now**, and it is on by default.
- **Settings › Intelligence › Licence plates › Plate formats** lists the formats tried, first preferred. A camera can have its own list in its panel's Detection group.
- **The best fit wins, not the first.** Each read is fitted to every listed format, and the format the reader had to be pushed least to fit is kept. The order only settles near-ties, so a foreign car is never forced into the first format.
- **Not a replacement of characters afterwards.** The read is decoded from the reader's own confidence in every character, place by place: a sure character costs much to change, a doubtful one little.
- **The frames of one vehicle vote within one format.** The format most of the frames fit, most surely, is the vehicle's; its characters are then voted.

## Unknown format

A read that no listed format fits, even after the least push, is kept as **Unknown format**:

- its text is the reader's own, unchanged;
- it is always marked **Unsure**, so it never alerts, whatever the confidence setting;
- it is shown and found by a search like any other read.

A foreign or custom plate is real information, so it is kept rather than dropped. Only an unknown-format read that looks like noise is dropped: fewer than 4 characters, or one character making up more than 70 % of it (gravel and car paint read as one digit over and over). A read that fits a format is never put to this test: the format is the far better test of a plate.

With no format listed, every read is of unknown format.
