# Licences of what Bullseye ships or builds with

Recorded. A licence is not a reason to drop a dependency.

- **`models/`:** the detector, face, plate and audio models in the image, one folder each, with the model's `MODEL.md`
  and its licence text.

## Release tooling

Not in the image: used by CI to publish it, and later by the updater to check it.

- **cosign** (Sigstore), `v3.1.5`, installed in `.github/workflows/publish.yml` by `sigstore/cosign-installer` `v4.1.4`.
  It signs every pushed image digest keyless, with the workflow's OIDC token. **Licence:** Apache-2.0, both the tool
  ([sigstore/cosign](https://github.com/sigstore/cosign)) and the installer action
  ([sigstore/cosign-installer](https://github.com/sigstore/cosign-installer)).
