# Working on Bullseye with a coding agent

Bullseye is a self-hosted network video recorder for any ONVIF or RTSP camera. This file is for coding agents and the
people who run them. [CONTRIBUTING.md](CONTRIBUTING.md) holds the full rules, and this page does not repeat them all.

If `AGENTS.local.md` stands next to this file, read it too. It holds one person's own notes and is never committed.

## Where things are

| Path | Content |
| --- | --- |
| `src/Bullseye.Media.*` | The recorder: RTSP, segments, storage, retention |
| `src/Bullseye.Control.*` | The API, sessions, settings, SQLite and the video relay |
| `src/Bullseye.Ai.*` | Detection and the other models |
| `src/Bullseye.Contracts`, `src/Bullseye.Security` | What the processes say to each other, and how they trust each other |
| `web/` | The web app: Vite, React, TypeScript, Playwright |
| `locales/` | Every word on screen. English is the source. |
| `design-system/` | Tokens, components and patterns |
| `tests/` | Unit, component and end-to-end tests |
| `tools/` | The camera simulator, the ONVIF probe, the gap checker |
| `deploy/`, `Dockerfile` | The image, the compose files, the install script |
| `docs/` | The documentation site |

[Building and testing](docs/src/content/docs/development/index.md) explains each part and its commands.

## Before you change anything

- Read the code and the tests the change touches. Find the callers before you change a contract.
- Do not guess. If the request can be read in two ways, ask, and say which one you would pick.
- Keep to what was asked. Report other problems you find; do not fix them in the same change.
- Look for what already does the job. Extend a shared component or extension point before you write a second one.
- Put a feature where its owner is. A platform concept (modules, filters, notifications, users) has one home. What it
  adds elsewhere goes through an extension point, not a special case.
- What a module makes stays the module's. It comes in through the module's manifest, says which module it is from, stands
  in that module's own group under its own name, and is renamed and deleted where the module keeps it. It never passes
  for something a person made or for a part of the core. The core never names a module to make room for it.
- What one module can do is checked for every module of its kind. A gap is built, or reported.
- A screen that says something is broken offers the way to repair it.

## Never

- Never write a real camera address, host name, user name, password, token or serial number: not in code, tests, logs,
  commits or chat. A camera address can carry its login. Examples use `192.0.2.x`.
- Never put footage, snapshots, number plates or faces from real cameras in the repository. Use the simulator.
- Never start, stop or update Docker itself, and never prune it. Touch only this project's own Compose projects:
  `bullseye-dev`, `bullseye-sim`, `bullseye-e2e` and `bullseye-smoke`.
- Never stop a process you did not start. Stop your own by its id, not by its name.
- Never weaken or skip a test to make it pass.

## Code

- .NET 10. Warnings are errors, and `dotnet format Bullseye.slnx --verify-no-changes` must pass.
- Package versions live in `Directory.Packages.props`.
- Log with `[LoggerMessage]` only. Never log a secret.
- The `*.Domain` projects stay pure: no I/O.
- Take the time from `TimeProvider`, never from the system clock.
- Look in the setting catalog before you add a constant. A setting has one global value, and a camera can override it.
- Never merge different event sources into one category.
- Line endings are LF. GitHub Actions are pinned by commit SHA.
- A comment says why, in plain words. It does not cite a plan, a ticket or a conversation.

## Tests

- Write the failing test first, and see it fail for the right reason.
- Name a test as a sentence that says what holds.
- Code that deletes data needs tests for what must never be deleted.
- While you work, run only the tests of the area you changed. CI runs the full suites.

```bash
dotnet test tests/Bullseye.Tests.Unit --filter "FullyQualifiedName~RetentionExecutorTests"
cd web && npx vitest run src/components
```

## The user interface

- Read [design-system/README.md](design-system/README.md) first, then only the file it sends you to.
- Use a component for the purpose [design-system/components.md](design-system/components.md) gives it. If none fits,
  propose one before you build it.
- Use tokens, never literal colours, sizes or spaces.
- A screen must work from a 375 px phone to a wide monitor, in both themes, with no overflow and no layout shift. Look
  at it in a browser before you say it is done.
- A frequent task takes as few steps as possible. On a phone its controls are within reach of the thumb.
- Text on screen comes from `locales/`, never from a component.

## Finishing

- Read your own diff. Check that it does what was asked and nothing else.
- Update the page in `docs/src/content/docs/` when behaviour changes.
- Follow [Commits and pull requests](CONTRIBUTING.md#commits-and-pull-requests) for messages and branches.
- Say which checks you ran and their results, and which you did not run.
