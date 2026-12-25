---
title: Model library
---

The **Models** tab of **Settings › Intelligence** lists the models this server can run: the detector
models, and the models the modules use. Only the model that comes with Bullseye is ready at first;
you install any other there, and a module's models also come when you switch it on. This page
explains which models there are, how a module's choice of model works, what happens to search when
you switch, and why some models cannot be removed.

## The models

| Model | Task | Used by |
| --- | --- | --- |
| `yolo26n` | Finds people, vehicles and animals | Detection; built in, and the default |
| `yolo26s`, `yolo11n`, `dfine-n` | Finds people, vehicles and animals | Detection, when chosen |
| `oim-v9t-384` | Finds licence plates | Licence plates |
| `fpo-cct-xs-v2` | Reads licence plates | Licence plates |
| `easyocr-cyrillic-g2` | Reads full-Cyrillic plates | Licence plates, when needed |
| `scrfd-500m` | Finds faces | Face recognition |
| MobileFaceNet (`arcface-mbf-w600k`) | Turns a face into a vector | Face recognition; the default |
| ResNet-50 (`arcface-r50-w600k`) | Turns a face into a vector | Face recognition, when installed alone |
| OSNet x0.25 (`osnet-x0-25`) | Tells whether two pictures show the same body | Face recognition's middle tier, optional |
| SigLIP 2 B/16 (image and text) | Describes pictures; reads sentences | Smart search |
| MobileCLIP2-S0 (image and text) | Describes pictures; reads sentences | Smart search, when chosen |

A module switched on without its models shows **Needs models** at its switch, names what it lacks,
and links to this page at the group that lists it (`#/settings/intelligence/models/<family>`, for
example `embed-text` for Smart search's text model).

**Bullseye downloads a module's models only when an administrator asks for it, with the size on
screen first.** That happens in one of three ways:

- **With the module's switch.** Switching a module on, on its tab, says what saving downloads, for
  example "Saving downloads its models, 904 MB." Saving starts the download. Leave without saving, or
  switch it back, and nothing is downloaded.
- **With the Download button** on the module's tab, when it is on and still needs models.
- **With Install** on this page, one model or one set at a time.

A module switched on anywhere else (a camera's own settings, or the API) downloads nothing: it shows
**Needs models** with the **Download** button. The module takes the models it needs and no more: the
optional ones stay on this page, and of Smart search's two sets it takes the one chosen in its
settings, else the one partly installed, else the first in the list. To use another set, press
**Stop** and install that one here: a module's models are listed here once it is on.

While the models come, the module's tab shows how far they are, with **Stop**. A model that arrived
before you stopped stays installed. Switching the module off does not stop the download. If the server's disk has no room for all of them, none is
started. A download that failed says why, and the same button tries again. When the models changed since the page showed their
size, Bullseye downloads nothing and shows the new size. The server needs internet access for this; without it, upload each file here instead.

An administrator can also add a detector model of their own with **Add a custom model**: an ONNX
file in a YOLO or DETR output format, of at most 512 MB, tried once on a picture from one of your
cameras before it is added to the library. The file comes from the device you are using, or **From a
link**: the server downloads it from an https address that anyone can open. The page of a file on
Hugging Face or GitHub works as its link. A link that carries a login, or that leads to an address
inside your own network, is refused, and so is a file of another format. A download is given up when
nothing comes for a minute, or after two hours. A model that has to be converted to ONNX first
cannot be added from its repository.

## The detector

The detector model (`detection.model`, `yolo26n` by default, global only) finds the objects on
every camera. Switching it ends the tracks being followed and loads the new model ("Live tracks end
and the new model loads; objects already stored keep their model."). Nothing is re-analysed: objects
already stored keep the model that found them. See [How detection works](detection.md).

## Model sets: image and text together

Smart search needs two models that belong together: an **image** model that describes people,
vehicles and whole pictures, and a **text** model that reads the sentence you search with. The two
turn pictures and words into the same kind of vector, so only a pair made together can be compared.
The library therefore shows them as one **set**, with one name and one **Use this model** button,
and they are installed, chosen and switched together.

- **A set can be used only when both its models are installed, at the same version.** Otherwise the
  card says what is missing ("Install both models to use it", "Update both to the same version").
- **SigLIP 2 B/16** reads English and Russian. **MobileCLIP2-S0** reads English only, in about a fifth
  of SigLIP 2's time per picture: a choice for a server too slow for SigLIP 2.
- **Which set is used** is `smart_search.model` (global only). Empty, the default, uses the first
  complete set in the library's order. A chosen set that is not complete is not used; the first
  complete one is.

## Switching a set, and what search finds

Descriptions are made with one set, and a search only compares against descriptions made with the
set in use, at the same version. So a switch changes what search can find:

- **Before the switch,** search finds what the old set described.
- **Right after it,** search finds only what the new set has described: new footage from the moment
  of the switch. Older hours are listed under **Not searched**, with the reason that they are not
  described yet, or being described again. The old descriptions are kept, but not searched.
- **As the re-index runs,** older footage comes back as the re-index (and the catch-up, below)
  reach it. The card shows "Older footage is found by this module only after reindexing" with a
  percentage.
- **After it,** search finds the older footage again, described by the new set.

When you choose another set, the dialog offers **Switch and reindex**. It saves the choice and
starts a re-index of every camera the module is on for, over the hours that hold descriptions of
another set. The re-index runs in the background at the
[background pace](background-analysis.md#priorities-and-the-background-pace), after the cameras' own work, so on a busy server it
takes a while. If it could not start, the card says how many hours of older footage are not read with
the set in use, with **Retry**. Smart search's automatic catch-up also describes older hours that
have no description of the set in use, when Bullseye has time to spare.

A re-index replaces the old descriptions of each object it reads again. It notifies no one.

## Why a model in use cannot be removed

**Remove** deletes a model's file from the server, and can be undone only by installing it again. A
model Bullseye needs right now is refused, so that nothing stops working:

- **the detector model** the cameras use: "The cameras use this model. Choose another model first.";
- **a module's model in use**, such as the smart search set in use or a plate model: "In use by
  *module*. Choose another model first.";
- **a model used when needed**, such as the Cyrillic plate reader.

To remove one, choose another model first. A set that is installed but not chosen shows **Not in
use** and can be removed. The model that comes with Bullseye can never be removed.

## The plate models

The [Licence plates](plates.md) module needs two models, and can use a third:

- **`oim-v9t-384` finds the plate.** It looks at a vehicle and marks where its plate is.
- **`fpo-cct-xs-v2` reads it.** The main reader: Latin letters and digits, which covers Russian car
  plates too. Once both are installed, the module starts reading.
- **`easyocr-cyrillic-g2` reads full-Cyrillic plates** that the main reader cannot. It is optional
  and **Used when needed**: it runs beside the main reader, never alone, and does not make the module
  ready by itself. Its confidence is not calibrated yet, so its reads are kept and found by search,
  but marked uncalibrated: they match no list and never notify.

## The face models

[Face recognition](faces.md) needs two models and can use
a third. The face finder and the two embedders download from the catalogue like the other models: an
administrator presses Download on the card, and Bullseye checks the file against the one it expects
before installing it. They are insightface's own files, mirrored unchanged at a pinned revision
because insightface publishes them only inside zips. The body re-ID file (`osnet-x0-25`) has no
download yet: an administrator uploads it on its card.

- **`scrfd-500m` finds the faces** and their landmarks inside a person's box, from the recorded main
  stream.
- **A face embedder turns each face into a vector**, the numbers Bullseye compares faces by.
  **MobileFaceNet** (`arcface-mbf-w600k`) is the default: small and fast on a processor alone.
  **ResNet-50** (`arcface-r50-w600k`) holds up better on small, soft faces but takes far longer per
  face; it is used only while MobileFaceNet is not installed. With either embedder and the face
  finder installed, the module can run.
- **`osnet-x0-25` checks a person's body** within one track, for the
  [middle tier](faces.md#what-it-does-and-does-not-do). It is optional: the module runs without it,
  comparing faces one by one, and the model never names anyone.

**Switching the embedder.** Vectors of two embedders, or of two versions of one, are never
compared. A person's samples keep the embedder that made them, so after a switch the people you
enrolled with the other one are named by no face until they have samples made with the embedder in
use: add new samples from faces seen since the switch. Unknown faces made with the other embedder
are no longer grouped with new ones either.

## Its settings

| Setting | Key | Default | Range |
| --- | --- | --- | --- |
| Detector model | `detection.model` | `yolo26n` | a detector model in the library, globally only |
| Smart search model | `smart_search.model` | empty (the first complete set) | a set in the library, globally only |
