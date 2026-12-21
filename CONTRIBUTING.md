# Contributing to Bullseye

Thank you for helping. This page says where to ask a question, how to report a bug, how to propose a feature, how to
build and test Bullseye, and what a pull request must follow.

Questions and ideas go to [Discussions](https://github.com/Homosanians/bullseye/discussions). Issues are for bugs,
camera reports and the work a maintainer has agreed to.

The documentation is at https://homosanians.github.io/bullseye/. Read it before you open an issue: many questions are
answered under Troubleshooting.

A security problem is not a bug report. Do not open an issue for it. Follow [SECURITY.md](SECURITY.md) instead.

Everyone who takes part follows the [code of conduct](CODE_OF_CONDUCT.md).

## Report a bug

Search the open and closed issues first. If your problem is there, add what is new to that issue.

Then open an issue with:

- **The version.** Run this in the directory of the compose file:

  ```bash
  docker compose exec bullseye dotnet /app/control/Bullseye.Control.Host.dll --version
  ```

  It prints `X.Y.Z+<commit>`. Images built from `main` say `0.0.0-edge`.
- **How you installed it:** the install script, or the compose file by hand. Say if you run it behind a reverse proxy.
- **The hardware:** the CPU, the memory, the disk the recordings go to, and the operating system.
- **The cameras involved:** the vendor and the model. Say if they connect over ONVIF or plain RTSP.
- **What you did, what you expected, and what happened.** Steps that make it happen again help most.
- **The log.** Get it with `docker compose logs bullseye`. Copy the lines around the problem, not the whole log.

Clean the log before you post it:

- Remove every IP address, host name and camera address.
- Remove every user name, password, token and stream URL.
- Remove anything else that names your home, your network or your cameras' serial numbers.

Bullseye masks secrets in its log, but the masking is not a guarantee. It also keeps your cameras' addresses. Read every
line you paste. [Logging](docs/src/content/docs/troubleshooting/logging.md) says what the log holds.

## Ask a question

Ask in the [Q&A category](https://github.com/Homosanians/bullseye/discussions/categories/q-a) of Discussions: how to set
something up, or whether Bullseye can do something. Something that worked and broke is a bug: open an issue for it.

## Propose a feature

Start a discussion in the [Ideas category](https://github.com/Homosanians/bullseye/discussions/categories/ideas) that
says:

- what you want to do, in your own words;
- why the current behaviour does not do it;
- how you do it today, if you have a workaround.

Describe the problem before the solution. A feature that is planned may already be on the
[roadmap](docs/src/content/docs/roadmap.md). When a maintainer agrees on what to build, the idea gets an issue, and the
work starts from there.

## Set up a development environment

You need:

- the .NET SDK named in `global.json`;
- Docker with Compose, for the simulated cameras, the image and the end-to-end test;
- Node 24, for the web app and the documentation site;
- `ffprobe`, for some component tests only;
- to build the image: the GitHub CLI (`gh`) signed in, or a GitHub token in `GH_TOKEN`. The detector model files are
  assets of a release that is private for now, and `deploy/fetch-models.sh` downloads them with that sign-in.

[Building and testing](docs/src/content/docs/development/index.md) has the full guide. The short form follows.

### The server

Run these in the repository root:

```bash
dotnet build Bullseye.slnx
dotnet test Bullseye.slnx --filter "Category!=Measurement"
dotnet format Bullseye.slnx --verify-no-changes
```

The build treats warnings as errors. The filter leaves out the tests that time the machine, as CI does. The last command
checks the formatting, as CI does.

The component tests need the simulated cameras. Without them they skip themselves and say why. To start them:

```bash
docker compose -f tools/CameraSim/compose.yaml up --detach --wait
```

Stop them with `docker compose -f tools/CameraSim/compose.yaml down --volumes`.

### The web app

Run these in `web/`:

```bash
npm ci
npm run dev
npm run lint
npm test
npm run build
```

`npm run dev` starts the app with a mocked API and the component gallery. No server is needed for it.
[Web app](docs/src/content/docs/development/web-app.md) lists the other commands, among them the browser tests.

### The whole app

To build this checkout and run it on your machine, fetch the detector model files first, then build and start it:

```bash
bash deploy/fetch-models.sh
BULLSEYE_VERSION=0.0.0-dev docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.dev.yml up --build --detach
```

Then open `https://localhost:8443` and accept Bullseye's own certificate once. It runs as its own Compose project,
`bullseye-dev`, and never touches an installed Bullseye. Stop it with `down` and the same two `-f` options.

### The end-to-end test

```bash
bash deploy/fetch-models.sh
docker buildx build --load --tag bullseye:dev .
bash deploy/e2e.sh bullseye:dev
```

It starts the simulated cameras and the image, and tests them through the public API.

### The documentation site

Run these in `docs/`:

```bash
npm ci
npm start
npm run build
```

The site is Starlight on Astro, and its pages are the Markdown files in `docs/src/content/docs/`. A broken link or
anchor fails the build. Search works in `npm run preview` after a build, not in `npm start`.

### Translating the documentation

English is the source. Every other language is a folder of its own under `docs/src/content/docs/`, named by its code
and listed under `locales` in `docs/astro.config.mjs`. Russian (`ru`) is set up and has no pages yet.

- To translate a page, copy it to the same path in the language folder, for example `faces.md` to `ru/faces.md`, and
  translate its title and text. Keep the file name: the address of the page comes from it.
- Keep links to other pages as links to their files, such as `./models.md`. They lead to the page in the reader's
  language, whether it is translated or not.
- A page with no translation shows the English text, with a notice that it is not translated yet.
- To add a language, add it under `locales` in `docs/astro.config.mjs` with its label and code.

Translating through Weblate, for the app's text and the documentation, is planned (see
[Text and translations](#text-and-translations)). Until it is set up, a translation comes as a pull request.

## Pull requests

### Before you start

**An issue or a discussion comes first.** Link it in the pull request, and wait until a maintainer has agreed there on
the change and how to make it. A pull request without one may be closed without a review. That saves you work on a
change that does not fit. Only a small fix needs none: a typo, a broken link, an obvious one-line bug.

Bullseye is under the GNU AGPL, version 3 or later ([LICENSE](LICENSE)); your contribution is under the same licence.

**Forks that run a modified server.** AGPL section 13 obliges you to offer your users the source of what you run. The
**Source code** link, on the sign-in page and under **System**, points at
`https://github.com/Homosanians/bullseye` (under **System**, at `/tree/<commit>`), which is not your source. Point it at yours: set
`VITE_SOURCE_URL` to your repository's address when you build the web app (`web/src/sourceCode.ts`), or pass
`--build-arg BULLSEYE_SOURCE_URL=<address>` when you build the image. Your commit must be published there.

**Mobile app stores (to be decided).** The AGPL does not sit easily with the terms of the mobile app stores. If Bullseye
is ever distributed through them, contributors may be asked to agree to a contributor licence agreement (CLA), or the
licence may gain an exception for app-store distribution. Nothing of this is decided yet, and no CLA is asked for today.

### The rules

- **Tests first.** Write a test that fails without your change. Commit it, then commit the change that makes it pass.
  A bug fix comes with the test that would have caught it.
- **Small pull requests.** One change per pull request. Do not mix a fix with a refactor or a formatting pass.
- **Run the checks yourself.** A pull request from a fork never runs on the project's own CI runner. It gets light
  checks on GitHub's hosted runners instead: the server's format check, build and unit tests, the web app's lint, tests
  and build, and the documentation build. They run once the pull request is ready for review, after a maintainer
  approves the run. The simulated cameras, the image and the end-to-end test do not run for a fork, so run what your
  change needs on your own machine, and list in the pull request which checks you ran.
- **Update the documentation.** A change in behaviour updates its page in `docs/src/content/docs/` in the same pull request.
- **No secrets and no real addresses.** Never commit a password, token, key, real IP address, host name or camera serial
  number. This holds for code, tests, fixtures, logs, screenshots and commit messages. Use the simulated cameras, and
  the address ranges reserved for documentation (RFC 5737) where an example needs one.

### Commits and pull requests

- **Red, then green.** The commit with the failing test starts with `Red: `, the commit that makes it pass with
  `Green: `. A change with no test of its own (documentation, a dependency) has a plain subject.
- **Say what changed, in a sentence.** The subject describes the behaviour, such as
  `Green: a core face counts other tracks, not crops`. No type prefixes such as `feat:` or `fix(ui):`.
- **One branch per pull request**, cut from the latest `main`. Merge `main` into it when it falls behind; do not rebase
  a branch that is under review.
- **Open it as a draft** while you are still pushing. Mark it ready for review when it is done: the checks run then.
- **Describe it**, as the pull request's template asks: the issue or discussion it comes from, what changed and why,
  how you tested it, which checks you ran, and, for a change in the UI,
  screenshots of both themes. Use the simulated cameras for screenshots, never your own cameras.
- **Labels** group the release notes, as [.github/release.yml](.github/release.yml) lists them. A maintainer sets them.

### Changes to the UI

The design system is the one source for how the app looks. Read
[design-system/README.md](design-system/README.md) first, then only the file your change needs.

- Use a component from `web/src/components` before you write markup. Never restyle one from outside; extend it with a
  prop.
- Use a component only for what its row in [design-system/components.md](design-system/components.md) says under
  "Use for". If none fits, propose a new one in the pull request.
- Use tokens from `design-system/tokens.css` for every colour, size, space, radius and duration. A value with no token
  gets a token first. Then run `npm run tokens:sync` in `web/`.
- A UI fix updates its rule in the design system and adds the wrong version as a "Don't" beside the right one.
- Check both themes, and at least a phone, a laptop and a wide screen.
- Run `npx vitest run src/styles` in `web/`, and the tests of the components you touched. After a change to a token or a
  component, run `npm run ds:build` and look at `design-system/index.html`.

### Text and translations

Every word on screen comes from a catalog in `locales/`. English, in `locales/en/`, is the source. The other languages
are planned to be translated through Weblate; until it is set up, a translated catalog comes as a pull request to
`locales/<lang>/`, with the same files and keys as English.

- Add new text to `locales/en/core.json`, or to the namespace of the screen or module, under a key named
  `<screen>.<thing>`.
- Write whole sentences. Put values in as ICU arguments and plurals as ICU plurals. Never join pieces of text in code.
- Run `npm run i18n:sync` in `web/` after a change to `locales/en/`.
- Never write English text straight into a component.
- Follow [design-system/writing.md](design-system/writing.md) for the words themselves.

[Web app](docs/src/content/docs/development/web-app.md#ui-text-and-translations) has the details.

### Review

A maintainer reviews every pull request. Expect questions and requests for changes. Answer them in new commits on the same
branch; do not force-push over a review.
