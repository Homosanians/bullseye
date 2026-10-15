# Bullseye

Bullseye is a self-hosted network video recorder for ONVIF and RTSP cameras of any vendor. It is planned to record on a small Intel mini PC with 4 GB of memory and to add analysis and search on stronger hardware. It is pre-release: today the repository holds a recorder process that writes RTSP streams to fragmented MP4 segment files from a JSON configuration, tools to check recordings and to simulate and probe cameras, and the web UI. A container image with the recorder, the control plane and the web app is built from every change; [docs/docs/installation.md](docs/docs/installation.md) says how to run it.

Licence: not decided yet. The source will be opened under a licence that is not decided yet.

## Repository layout

- `src/`: the server, C# on .NET 10
- `tests/`: unit tests and component tests
- `tools/`: `CameraSim` (simulated cameras), `GapCheck` (checks a recordings folder for gaps), `CameraProbe` (reads what ONVIF cameras offer)
- `web/`: the web UI, Vite and React in TypeScript
- `design-system/`: design tokens, component styles and a specimen page; the source `web/` builds from
- `docs/`: the public documentation site (Docusaurus)
- `internal/`: internal documents, not published

## Build and test

The server needs the .NET SDK named in `global.json`.

```
dotnet build Bullseye.slnx
dotnet test Bullseye.slnx
```

The component tests record from `tools/CameraSim`, which needs Docker; without the simulator running they skip themselves.

The web UI needs Node 24. Run these in `web/`:

```
npm ci
npm run lint
npm test
npm run build
```

`web/README.md` lists the other commands, among them the dev server and the browser tests.

## Documentation

The documentation is in `docs/`. `docs/README.md` says how to run and build the site locally.
