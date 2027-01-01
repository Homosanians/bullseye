---
title: Users and access
---

Admins manage the users under **Settings › Users & Access**. Each user has a level, a set of
permissions, two camera scopes, and a level of each feature.

## Levels

| Level | What the user may do |
| --- | --- |
| **Full** | Everything, including users and settings. This is an administrator. |
| **View only** | Watch live and recorded video, and download it. Changes nothing. |
| **Live only** | Watch live video only. No recordings. |
| **Custom** | Any other set of the permissions below. |

A user whose permissions match View only or Live only exactly is shown with that level. Any other
set is Custom. A non-admin who holds every permission is still Custom, because Full means admin.

## Permissions

There are nine permissions, and they nest: a permission needs every one above it in the tree, and
the server refuses a set that misses one.

```text
Live
├── Talk
├── Move the camera (PTZ)
├── Playback
│   ├── Playback download
│   └── Delete footage
└── Edit device settings
    └── Remove device
Switch the mode
```

- **Live:** watch live video.
- **Talk:** talk through a camera that has a speaker. See [Sound](./sound.md#talking-through-a-camera). Admins and editors have it by default.
- **Move the camera (PTZ):** pan, tilt and zoom a PTZ camera, and go to its presets and home, on the
  cameras the user may watch. Full has it; View only and Live only do not, and an admin may tick it
  for anyone. Saving, renaming and deleting presets and setting home need **Edit device settings**.
  Admins and users who could edit device settings before the update were given it.
- **Playback:** watch recordings and use Search. Reaching [cases](./cases.md) needs it too; what a
  user may do with cases is their [Cases feature](#features).
- **Playback download:** download clips and cases, and create share links.
- **Delete footage:** reserved. Nothing in this version deletes footage by hand; the permission is
  used when that arrives.
- **Edit device settings:** change a camera's settings.
- **Remove device:** remove a camera.
- **Switch the mode:** switch between Home and Away, or go back to the schedule. It is not tied to
  cameras and needs no other permission. Admins have it; View only and Live only do not. See
  [Home and Away](./modes.md#who-may-switch).

A Custom set that holds **Edit device settings** makes the user an editor. Without it, they are a
viewer. A Custom set must hold at least one permission.

## Features

A feature is a part of the app that is not one camera's. **Each user has a level of each feature:
No access, View or Manage.** The camera permissions and scopes still decide whose footage a feature
shows.

| Feature | View | Manage |
| --- | --- | --- |
| **Cases** | Their own cases: make them, change them, add and remove clips and notes, share them and delete them. | Every case: see, change and delete anyone's. |
| **Licence plates** | See the plates read on their cameras, the lists and the known vehicles. | Also add, change and remove lists and known vehicles, and add a read to a list. |
| **Face recognition** | See the people named on their cameras, their pictures and the face lists, and get pushes and e-mails that name a person. | Also enrol, rename and delete people, change the face lists, review matches and accept a calibrated threshold. |

- **A case is its owner's.** Other users' cases do not exist for a user at View: they are not
  listed, and opening one answers as a case that does not exist. A user at Manage (and every admin)
  sees, changes and deletes every case. A case whose maker was deleted is reached at Manage only.
- **Clips stay camera-scoped.** A clip of a camera the user may not play back is not listed, changed
  or removed; downloading still needs Playback download on the case's cameras.
- **Licence plates and Face recognition are offered only while their module is on.** A module brings
  its feature in its manifest (`userAccess`); the core names none. Face recognition's
  row shows once it is switched on.
- **Only users with Face recognition see named people.** At View a user sees the people and the
  face lists, and a face, its picture and the person it names only on a camera whose recordings they
  may watch. A person is shown only through a picture of theirs from such a camera, or a face on
  such a camera that named them. Seeing every
  camera without the feature shows no one. See
  [Who sees named people](./faces.md#who-sees-named-people).
- **The lists and the known vehicles hold every plate on them.** At View, a user reads them only if
  they may watch the recordings of every camera; at Manage, always.
- **Admins manage every feature.** Their panel says so and offers no choice.

**Defaults.** A feature nobody chose a level of follows the user's level:

| Level | Cases | Licence plates | Face recognition |
| --- | --- | --- | --- |
| Full | Manage | Manage | Manage |
| View only | View | View | No access |
| Live only | No access | No access | No access |
| Custom | View with Playback, else No access | View with Playback, else No access | No access |

Face recognition is No access for everyone but admins until an admin gives it.

Picking a level in a user's panel shows every feature at that level's default; that is what is
saved. A feature you pick after the level keeps your pick.

**After the update, nobody's rights jump.** Existing users get the defaults above: a user with
Playback keeps making and changing their own cases, as before, and admins keep seeing every case.
Sharing a case with chosen users, as a viewer or an editor, comes later.

A share link stops opening when its maker no longer has the Cases feature at all.

## Camera scopes

A non-admin has two scopes: **Cameras they may watch** and **Cameras they may change**. The second
is offered only when the user may edit device settings. An admin has no scopes and reaches every
camera. A user may always watch the cameras they may change.

Each scope is one of:

- **All:** every camera.
- **All except:** every camera but the ones listed.
- **Only:** just the cameras listed. With none listed, the user sees nothing (or can change nothing).

**A camera added later joins every "All" and "All except" scope**, so a user with those scopes sees
it at once. An "Only" scope never grows by itself.

## Adding a user: invites

**Add user** asks for a name, an optional e-mail address, the level, the scopes, and how the user
signs in the first time:

- **Set a first password.** The user must change it the first time they sign in.
- **Send an invite.** The server makes a one-time link that is valid for 72 hours. The dialog
  shows it once, with a **Copy** button. Pass it on yourself; the person opens it and chooses a
  password. Closing the dialog drops the link. A new invite makes a new link, and the old one
  stops working.

**With a mail server**, the invite is also e-mailed. All three of these must be set:

- the [mail server](./notifications.md#e-mail);
- the user's e-mail address;
- the [public address](./network.md#public-address), because a mailed link is built only from
  that address, never from the address you happen to be using.

Without the public address, the dialog says "Set the server's address in Network to send invites by
e-mail" and shows the link only. Without a mail server, or without an e-mail address, you get the
link only.

An unknown, used and expired invite all get the same answer. Guessing invite links is slowed down
like guessing passwords.

## Changing a user

**A change to a user's level, permissions, features, scopes or status signs them out everywhere.** Each
of their browsers asks them to sign in again, and the new rights apply from then on. A change of
name or e-mail address does not sign them out.

The actions in a user's panel:

- **Send a new invite:** for a user who has not accepted yet. The old link stops working.
- **Send an invite to reset the password:** for an active user. It works as a password reset: they
  are signed out everywhere and cannot sign in until they choose a new password with the new link.
- **Set a password:** sets one for them.
- **Disable / Enable:** a disabled user cannot sign in until enabled again. The
  [access tokens](./api.md#revoke) a disabled admin made stop too, and work again once the admin
  is enabled. This happens at once; what you changed in the panel and have not saved yet stays there.
- **Delete:** removes the user, and revokes the access tokens they made. This cannot be undone.

**While it saves:** what you change in the panel after you pressed Save is not part of that save. It stays
in the panel and is still to be saved.

**Two admins at once:** Save sends only what you changed in the panel. A new name or e-mail address
never touches what another admin changed meanwhile. Before it saves rights (the level, permissions,
features or cameras), Bullseye reads the user again. If another admin changed their rights since you
opened the list, nothing is saved: the panel says so and shows the rights as they are now. Your new
name and address stay in the panel. Choose the rights again if you still want to, and press Save.

**An admin's access tokens go with them.** Making an admin something less than an admin revokes every token they made, as
deleting them does. The panel always asks before it takes an admin's level away, and names the tokens if there are any. A new password ends
no token: if someone else may have used the account, [revoke](./api.md#revoke) those tokens as well.

## How long a sign-in lasts

Under **Settings › System › Sign-in** (admins, for all of Bullseye):

| Setting | Default | Range |
| --- | --- | --- |
| **Sign out after inactivity** (`sessions.idle_limit`) | 30 days | 1 hour to 365 days |
| **Longest session** (`sessions.longest`) | 90 days | 1 hour to 365 days |

A device not used for the time of inactivity has to sign in again; every use starts that time
again. However much it is used, it has to sign in again the longest session after it signed in.
The time of inactivity is at most the longest session. A change applies to devices already signed
in, at their next request. A user has at most 16 sessions: a 17th sign-in ends the one used longest ago.

The app on a phone that has just woken, or is not on the network yet, keeps you signed in and asks
Bullseye again when it can; only Bullseye saying you are signed out shows the sign-in form. Each
request that came without a live session is counted in `bullseye.control.sessions.refused` by its
reason. A session that ended (unknown session, idle, past the longest session, user not active, dated
ahead of the clock) is also logged at Information with the reason; a request with no session cookie
at all is logged only at Debug.

## The last admin

**There must always be at least one active admin.** The server refuses to delete, disable or
demote the last one ("This is the last active admin": make another user an admin first). You
cannot delete your own account.

## What a user sees elsewhere

- **Notifications:** a user is told only about cameras they may watch. A notice that names a person
  also needs Face recognition at View. See [Notifications](./notifications.md).
- **Logs:** the audit log is for admins only. See [Logs](./logs.md).
- **Cases:** a case is its owner's; a user with Cases at Manage, and every admin, reaches every case.
  See [Features](#features) and [Cases](./cases.md).
