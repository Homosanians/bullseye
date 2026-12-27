---
title: Smart search
---

With the Smart search module on, Bullseye describes the people, vehicles and whole pictures its
cameras see, so you can find them later by their colours, by the way they went, or by a sentence
such as "a man in a red jacket at the gate yesterday". Results come best first, each with the reason
it is there.

Smart search runs on a server whose analysis worker can run it, and the module is off until you switch
it on. It describes the objects that Bullseye's own object detection tracks (people and vehicles), so
detection must be on for the camera too. Smart search belongs to the Analysis tier and runs on the
analysis worker's CPU, faster with an Intel or NVIDIA GPU; a server of the Recorder tier, with 4 GB of
memory, only records and leaves it off. See [Hardware](./hardware.md).

## What it finds

- **Attributes.** What a person or vehicle looked like, read a few seconds after it is seen:
  - **Top colour** and **Bottom colour** of a person;
  - **Vehicle colour**;
  - **Direction** of any object: towards the camera, away from the camera, to the left, to the right
    or standing still. It is taken from the object's path across the picture.

  The colours are black, white, grey, red, orange, yellow, green, blue, purple, pink, brown and beige.
- **Sentences.** Any description in your own words, matched against what the cameras saw: "a
  delivery van", "someone carrying a ladder", "a white car with its doors open".
- **Scenes.** The whole picture of a camera over a span of time, so things that are not tracked
  objects can be found too: a car parked for the night, a gate left open, snow on the drive.

### Languages

Sentences are read in **English** and **Russian**, the two languages measured. The language is told
from the letters of the sentence: any Cyrillic letter makes it Russian, otherwise Latin letters make
it English. A sentence in another language, or one that mixes scripts, is still read, but its words
are less reliable.

## Setting it up

1. **Switch object detection on for the camera.** Attributes are read only for the objects that
   detection tracks.
2. **Switch Smart search on.** On **Settings › Intelligence**, open the **Smart search** tab, switch it on and pick
   the cameras it runs on. A camera Smart search runs on has the same switch in its own panel, in
   its **Detection** group. See
   [Modules and analysis](./modules.md#switching-a-module-on).
3. **Let its models download.** The module needs two: one describes people, vehicles and whole
   pictures, the other reads the sentences you search with. Before you save the switch, the line
   under it says how much they are, about 900 MB; saving starts the download. A smaller pair, about
   300 MB, is on the **Models** tab of **Settings › Intelligence** once the module is on: to use it
   instead, press **Stop** and install it there.
4. **Check its settings** on the same tab, in its **Settings** card. See
   [Its settings](#its-settings).

Describing the footage is analysis of recorded footage: it runs as
[background analysis](./modules.md#background-analysis) with the other modules, after live work.

## First run: install the text model

A fresh install has no Smart search models. Switching Smart search on downloads them, and the switch
says how much that is before you save; Bullseye never downloads them without that. When Smart search
was switched on another way, or the download was stopped or failed, Bullseye says what is missing:

- **The switch** on the **Smart search** tab shows **Needs models**, with a sentence naming what is
  missing ("Smart search needs its text model.", or how many models when more than one is missing)
  and a **Download** button with the size. The link beside it, **See it in the model library**,
  opens the **Models** tab at the Smart search group, where a set's row has **Install both**, or
  **Install the missing part** when its image model is already there. Plates work the same way:
  every module names the models it lacks and links to them.
- **Search** with a sentence shows "Smart search needs its text model." with a link there. The
  results are what your other filters match, newest first and not ranked.

The text model is the one that reads the sentences you search with. Without it nothing can be
compared with what the cameras saw, even when the image model has already described hours of
footage. Once it is installed, the next search reads your sentence; nothing has to be re-analysed.

This is not the same as **"the AI worker that reads it is away"**. That message means the AI host
could not be reached at all (it is restarting, or it stopped), and it goes away by itself once the
host is back. A missing model never goes away by itself, so Bullseye names it instead.

Saving a filter with a **Described as** condition reads its sentence too. Without the text model
the field says "This sentence has not been read: its text model is not installed. Install it in
the model library, then save again." Only an AI host that cannot be reached says the worker is
away.

## Searching with a sentence

On **Search**, the **Description** group has the field **Describe what you are looking for**. Type a
sentence of up to 200 characters and press Enter (or leave the field).
An address made elsewhere (a bookmark, a link) can still hold a longer one: the results then say
these words cannot be searched and offer **Clear the words**, which runs the search without them.

- **Camera, zone and day words become filters.** A camera or zone named in the sentence, and the words
  today, yesterday and the days of the week (in English or Russian), are lifted out of it and shown
  as chips above the results, under **Taken from your description**. "At the gate yesterday" searches
  the camera or zone called Gate, on yesterday's date. A weekday is the latest such day, today
  included.
- **Removing a chip** puts its words back into the sentence, where they are matched like the rest.
- **The rest of the sentence** is matched against what the cameras saw.
- **The results come best first**, and the list says so: **Best matches first**. Your other filters
  (cameras, types, time) still apply: only what passes them is ranked.
- **One result per object.** A person seen for a minute is one result, not one per frame.

Clearing the field searches without a sentence again, and Search lists newest first as before.

## Reading a result

Each result has a reason line under it: why it is there, in a word and a score.

- **"Top colour: red, strong 0.91"** for an attribute; **"Matches your words, good 0.27"** for a
  sentence.
- **Good** means the match passes; **strong** means it is surer, and such matches are fewer. A
  score is shown with two decimals; it is never a percentage, and the scores of attributes and of
  sentences are on different scales, so compare the words rather than the numbers.
- A result matched for more than one reason shows the surest first. **Why this result** (the (i)
  beside it) lists the others.
- **"Not ranked: matches your other filters"** is a result that passed your other filters but was not
  ranked, such as when the sentence could not be read (see below).
- **A scene** reads **Scene, 4:24 AM to 6:53 AM**: the camera's whole picture over that span. Pressing
  it plays the camera from the start of the span.

## Finding something similar

The details of a person's or a vehicle's event have **Find similar** once the model in use has described that
object. It compares that object's pictures with
the pictures of others and lists the most alike, best first, at most 50.

- **Only the same kind is compared**, people with people and vehicles with vehicles, until you press
  **All kinds**.
- **Each result says how alike it looks**: strong, good or possible. **Possible** is the weakest, and most
  results at the end of a long list read so.
- **Results too far from the best one are left out.** How far is measured for each model. With MobileCLIP2-S0
  vehicles may lie further from the best than people, so a search by a vehicle gives a longer list: more passes of the
  same vehicle, and more other vehicles towards its end.
- **It compares looks, not identity.** Two cars of one make and colour look alike, and a person in other
  clothes does not look like themselves. To find one vehicle for certain, search by its
  [plate](./plates.md); to find one person, use [faces](./faces.md).

## Smart search in a filter

A filter can hold Smart search's conditions, so a saved search, the feed and Search all use them.
In a filter's conditions, **Add condition** offers two:

- **Appearance:** **What** (Top colour, Bottom colour, Vehicle colour or Direction) and its
  **Values**: any of the values picked. **At least** is **Good** (the camera's
  **Minimum confidence**) or **Strong** (fewer, surer matches).
- **Described as:** **Words**, a sentence of up to 200 characters, and **At least**, Good or Strong.

What Smart search reads is kept on the object's own detection, so one person or vehicle is one
result. Its **details** list what was read, such as "Top colour: Red, strong".

A saved filter with either condition lists its results with their reasons on Search. Results of a
filter's **Appearance** alone are listed newest first.

Scenes have no attributes, so a scene is offered only for a sentence asked with no other condition.

### Notifications

A filter with an **Appearance** or **Described as** condition can notify you, like any other filter
(its **Notify me**).

- **The notice comes when the object's description arrives,** a few seconds after the object is
  seen, since the description is read from the recording.
- **Once per object.** A person or vehicle that matches is told once to each subscription, however
  long it stays in view.
- **Never twice for one object.** If the object's detection already notified that subscription, its
  description does not notify again.

## What it cannot find

Smart search finds only what it has described. Under the results, **Not searched** names each
camera and span that was left out, and why:

- **Smart search is off for this camera:** nothing is described while the module is off for it.
  Turning it on describes what is seen from then on; older footage needs
  [Re-analyse footage](#re-analyse-footage).
- **Not described yet, or being described again:** the footage waits in the queue, or holds
  descriptions of an older model version, which a sentence cannot be compared with. A re-analysis
  brings those hours to the current model.
- **The AI worker that reads it is away:** the worker that reads sentences cannot be reached.
- **Smart search needs its text model:** no text model is installed; see
  [First run: install the text model](#first-run-install-the-text-model).
- **Too many matches, so only the newer ones were ranked:** your other filters passed more objects
  than one search ranks. Narrow the time or the cameras to rank the older ones.

When the sentence itself could not be read, Search says so above the results ("Your description
could not be read"), and lists what your other filters match, newest first and not ranked.

It also never finds:

- **footage that is gone:** descriptions go with their footage and objects, or sooner with
  **Keep descriptions for** (see [How long descriptions are kept](#how-long-descriptions-are-kept));
- **what is under a privacy mask:** see the next section;
- **a match below Minimum confidence:** an attribute that weak is kept, but passes no filter.

## Privacy masks drawn later

What is under a [privacy mask](./zones.md#privacy-masks) is never described. When you draw, move or
remove a mask on a camera where Smart search has already described footage:

- **Scenes** made under the old masks are removed: a scene is one description of the whole picture.
- **Objects** whose box touches the changed area, or lies at least half under a mask now, lose their
  descriptions and attributes. The others keep theirs.
- **A re-analysis is queued by itself** for the camera, over the footage still kept, with the masks as
  they are now. What a removed or smaller mask hid is described for the first time; what a new mask
  covers stays empty. It is listed with the other runs, and a newer change of the same camera's masks
  replaces it.

Nothing that was removed comes back except through that run.

## Re-analyse footage

**Re-analyse footage** on the **Background analysis** tab of **Settings › Intelligence** runs Smart search's current model over recorded
footage again, such as after a model update, or to describe footage from before the module was on.
Pick **Smart search** as the module; see [Re-analyse footage](./modules.md#re-analyse-footage) for the
steps.

- **Objects** read again get new descriptions and attributes in place of the old.
- **Scenes on the timer** (see **Describe the whole picture every**) are made again for the span, and
  replace the older ones of the same moments. Scenes made by a detection, motion or a change of the
  picture are never replaced.
- A footage span that is gone, or a moment where nothing is found, keeps its older descriptions.
- The line above the runs says how many hours still hold descriptions of an older model.

Switching to another model set, and what search finds while its re-index runs, is on
[Model library](./models.md#switching-a-set-and-what-search-finds).

## How scenes are made

A scene is made when the camera's whole picture is described:

- **On a timer:** when no picture has been described for **Describe the whole picture every** (5
  minutes by default);
- **On a detection or motion;**
- **On a change of the picture** with no detection: checked every 10 seconds against the last picture
  described, after both are brought to one brightness, so a change of light alone does not count
  (`smart_search.scene_change`, 8 by default).

Scenes made by a detection, motion or a change are at least `smart_search.scene_event_gap` apart
(30 seconds by default).

When a new picture looks the same as the camera's last scene, that scene is made longer instead of
a new one being added. A car parked all night is one scene from when it stopped to when it left.

## How long descriptions are kept

- **As long as their footage, by default.** A scene goes when its camera's footage of that span is
  removed by [retention](./recording/index.md#how-old-footage-is-removed). Attributes go with their
  objects and events.
- **Keep descriptions for** sets a shorter limit in days: scenes that ended longer ago, and the
  descriptions of objects seen longer ago, are deleted. Attributes stay with their objects. 0 keeps
  descriptions as long as their footage.

Switching the module off keeps everything it made, but Search leaves out the cameras it is off
for and names them under **Not searched**. Switching it on again brings them back. To delete what it made,
use **Data** on the **Smart search** tab of **Settings › Intelligence**.

## Its settings

| Setting | Key | Default | Range | Where |
| --- | --- | --- | --- | --- |
| Smart search | `analysis.smart_search` | Off | on or off, globally and per camera | the **Smart search** tab, a camera's **Detection** group |
| Minimum confidence | `smart_search.min_confidence` | 50 % | 20 to 99 % | the **Smart search** tab |
| Describe the whole picture every | `smart_search.scene_interval` | 5 minutes | 0, or 1 minute to 1 hour | the **Smart search** tab, a camera's **Detection** group |
| Keep descriptions for | `smart_search.vector_days` | 0 days | 0 to 3650 days | the **Smart search** tab |
| | `smart_search.scene_event_gap` | 30 seconds | 0 to 600 seconds | not on a screen |
| | `smart_search.scene_change` | 8 | 0 (off) to 255 | not on a screen |

- **Minimum confidence** is how sure an attribute must be to pass a filter. A weaker one is kept but
  finds nothing. It is what **Good** means in a filter's **At least**.
- **Describe the whole picture every** set to 0 turns the timer off; detections, motion and picture
  changes still make scenes.

Searching needs the **Smart search** feature at View in the [user permissions](./users.md#features),
offered while the module is on. Each user searches only the cameras whose recordings they may see.
