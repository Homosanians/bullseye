---
title: Settings and Preferences
---

Bullseye keeps two kinds of choices apart:

- **Settings** change Bullseye for everyone on the server: recording, storage, cameras, the live
  view's look, the mail server. Only admins have Settings. Every card in it is server-wide.
- **Preferences** are one person's own. Everyone has them, admins too. Open them from the avatar
  menu at the top right (your name and role, then **Preferences**, **Change password** and
  **Sign out**). On a phone, open **More**: the same items sit under your name.

**Change password** asks for your current password and the new one twice. Changing it signs you out
everywhere else: this browser stays signed in, every other browser and phone asks for the new
password. [Access tokens](./api.md#revoke) keep working. Once it is sent, closing the window does not stop
it. What became of it then stands on the page until you dismiss it:

- **Your password was changed.**
- **Your password was not changed**, and why.
- **Your password may have been changed.** The server gave no clear answer, for example because it
  restarted. Open **Change password** again: if the old password is refused, the new one is in place.

On a phone the same words stand in the **More** sheet while it is open.

A user who is not an admin has no Settings in the menu. An old link to a Settings page opens
Preferences for them.

## Account

Saved to your account on the server, so every browser and phone you sign in on shows the same.

- **Theme:** System, Light or Dark. The theme button in the top bar (beside your name in More on a
  phone) is a quick switch to the same choice.
- **Language:** English only, until translations ship. The row is there and cannot be changed yet.
- **Notifications:** the channels each level of notice reaches you by, your e-mail address, quiet
  hours and pause. See [Notifications](./notifications.md#how-notices-reach-you).
- **Your devices:** every device that gets your push notices.

The first time you open Bullseye after this changed, the theme the browser had is saved to your
account once, and only to the first account that signs in there. After that the account's theme
wins: another browser with another theme takes yours as soon as you sign in on it. A browser keeps
a copy of each person's theme, so on a shared computer the next person gets their own, not yours.
If the server cannot save a theme you chose, Bullseye tries again twice, then marks the Theme
control so you know it was not kept.

On a phone, the wide controls are one row each that opens a sheet: **Channels** says the channels in
use ("Push, e-mail"), **Talk** what shapes your voice now ("AI noise removal"), and **Your devices**
how many there are. What each level of notice does, and where you choose what notifies you, are
behind the (i) tips.

Only you can read or change your own preferences. There is no way, for an admin either, to read or
change another user's.

## This device

Saved in this browser only. Your phone, laptop and desktop each keep their own.

- **Push notifications:** whether this browser gets your push notices.
- **Talk:** the microphone and voice shaping for **Hold to talk**, the same panel as the one beside
  the button. Shown to those who may talk. See [Sound](./sound.md).
- **Volume:** how loud cameras' sound plays here.
- **Live view:** the grid's **Columns**, where **Other cameras** sit beside one camera shown
  large, which **Timeline events** the grid's timeline marks, **Events open their camera**, and
  **Keep streams open**. These are
  the same as the **This browser** rows of the live view's View options, under the same names: change either, and both
  show it. On a phone held upright, **Grid timeline** and **Camera strip** take the place of
  Columns and Other cameras.
- **Events open their camera** (on by default): on the grid of cameras, pressing an event (a mark's
  **Play from here** on the timeline, a row of the Detections list, or an Alert on a phone) opens
  that camera at the event. Turn it off to stay on the grid instead: every camera plays from the
  moment of the event, so you can see what the others showed at the same time.
- **Playback:** the **Step size** of the back and forward buttons.

Every row applies as soon as you change it: Preferences has no Save button.

What Bullseye remembers for you without asking (the last camera you opened, which panels were
open, the last playback speed) is not listed here.
