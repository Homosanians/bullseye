---
title: Users and access
---

# Users and access

Admins manage the users under **Settings › Users & Access**. Each user has a level, a set of
permissions and two camera scopes.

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

There are seven permissions, and they nest: a permission needs every one above it in the tree, and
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
```

- **Live:** watch live video.
- **Talk:** talk through a camera that has a speaker. See [Sound](./sound.md#talking-through-a-camera). Admins and editors have it by default.
- **Move the camera (PTZ):** pan, tilt and zoom a PTZ camera, and go to its presets and home, on the
  cameras the user may watch. Full has it; View only and Live only do not, and an admin may tick it
  for anyone. Saving, renaming and deleting presets and setting home need **Edit device settings**.
  Admins and users who could edit device settings before the update were given it.
- **Playback:** watch recordings, use Search, and make [cases](./cases.md).
- **Playback download:** download clips and cases, and create share links.
- **Delete footage:** reserved. Nothing in this version deletes footage by hand; the permission is
  used when that arrives.
- **Edit device settings:** change a camera's settings.
- **Remove device:** remove a camera.

A Custom set that holds **Edit device settings** makes the user an editor. Without it, they are a
viewer. A Custom set must hold at least one permission.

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

**A change to a user's level, permissions, scopes or status signs them out everywhere.** Each
of their browsers asks them to sign in again, and the new rights apply from then on. A change of
name or e-mail address does not sign them out.

The actions in a user's panel:

- **Send a new invite:** for a user who has not accepted yet. The old link stops working.
- **Send an invite to reset the password:** for an active user. It works as a password reset: they
  are signed out everywhere and cannot sign in until they choose a new password with the new link.
- **Set a password:** sets one for them.
- **Disable / Enable:** a disabled user cannot sign in until enabled again.
- **Delete:** removes the user. This cannot be undone.

## The last admin

**There must always be at least one active admin.** The server refuses to delete, disable or
demote the last one ("This is the last active admin": make another user an admin first). You
cannot delete your own account.

## What a user sees elsewhere

- **Notifications:** a user is told only about cameras they may watch. See
  [Notifications](./notifications.md).
- **Logs:** the audit log is for admins only. See [Logs](./logs.md).
- **Cases:** a case is its owner's. Admins can open every case. See [Cases](./cases.md).
