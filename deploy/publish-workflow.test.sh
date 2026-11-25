#!/usr/bin/env bash
# Static tests of .github/workflows/publish.yml, with no Docker and no network: the tags each ref publishes, both
# architectures, the keyless signature of every pushed digest, the draft release a version tag makes, and the actions pinned
# by commit. The real run is CI's after a merge, and the release rehearsal's. Run: bash deploy/publish-workflow.test.sh
set -uo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
# PUBLISH_WORKFLOW: another copy of the file to test, such as an earlier commit's.
workflow="${PUBLISH_WORKFLOW:-$root/.github/workflows/publish.yml}"
failed=0
pass() { echo "PASS $1"; }
fail() { echo "FAIL $1${2:+: $2}"; failed=1; }
check() { local name="$1"; shift; if "$@" >/dev/null 2>&1; then pass "$name"; else fail "$name"; fi; }

[ -s "$workflow" ] || { echo "FAIL no $workflow"; exit 1; }
# The file without its comment lines, so a commented step never passes for a real one.
code="$(grep -v '^[[:space:]]*#' "$workflow")"
has() { grep -qF -- "$1" <<<"$code"; }
line_of() { grep -nF -- "$1" <<<"$code" | head -n 1 | cut -d: -f1; }

# One image path per file, lowercase as GHCR needs, used by the tags and the signature alike.
check "the image path is one variable" grep -qx '  IMAGE: ghcr.io/homosanians/bullseye' <<<"$code"
check "the metadata action takes the variable" has 'images: ${{ env.IMAGE }}'
if [ "$(grep -c 'ghcr\.io/' <<<"$code")" -eq 1 ]; then pass "no other literal image path"; else fail "no other literal image path"; fi

# Every action pinned to a full commit, not a tag that can move.
unpinned="$(grep -E '^[[:space:]-]*uses:' <<<"$code" | grep -vE '@[0-9a-f]{40}([[:space:]]|$)' || true)"
if [ -z "$unpinned" ]; then pass "every action is pinned by commit"; else fail "every action is pinned by commit" "$unpinned"; fi

# The tag rules (spec D3), in the metadata action's "tags: |" block. The semver {{version}} entry stays first: latest=auto
# takes its verdict from the first entry that makes a tag.
tags="$(awk '/^[[:space:]]+tags: \|$/ { on = 1; next } on && /^[[:space:]]+[a-z-]+:/ { exit } on && NF { sub(/^[[:space:]]+/, ""); print }' <<<"$code")"
first="$(head -n 1 <<<"$tags")"
if [ "$first" = 'type=semver,pattern={{version}}' ]; then pass "the {{version}} entry is first"; else fail "the {{version}} entry is first" "first is '$first'"; fi
tag_rule() { if grep -qxF -- "$2" <<<"$tags"; then pass "$1"; else fail "$1" "no '$2'"; fi; }
tag_rule "a release tags X.Y" 'type=semver,pattern={{major}}.{{minor}}'
tag_rule "a release from 1.0 tags X" "type=semver,pattern={{major}},enable=\${{ !startsWith(github.ref, 'refs/tags/v0.') }}"
tag_rule "a prerelease tags beta" "type=raw,value=beta,enable=\${{ contains(github.ref_name, '-') && startsWith(github.ref, 'refs/tags/v') }}"
tag_rule "main tags edge" 'type=raw,value=edge,enable={{is_default_branch}}'
tag_rule "main keeps the main alias until 0.2" 'type=raw,value=main,enable={{is_default_branch}}'
tag_rule "main tags sha-<short>, a release does not" 'type=sha,prefix=sha-,format=short,enable={{is_default_branch}}'
if grep -q 'latest' <<<"$tags"; then fail "latest comes from latest=auto alone"; else pass "latest comes from latest=auto alone"; fi
check "latest only for a release" has 'flavor: latest=auto'

# Both architectures; arm64 is built, not tested on hardware.
check "amd64 and arm64 are built" grep -qE '^[[:space:]]+platforms: linux/amd64,linux/arm64$' <<<"$code"

# A job's block, from its key to the next job's, out of the file without comments (job) or with them (raw_job).
job() { awk -v k="^  $1:" '$0 ~ k { on = 1; print; next } on && /^  [a-z]/ { exit } on' <<<"$code"; }
raw_job() { awk -v k="^  $1:" '$0 ~ k { on = 1; print; next } on && /^  [a-z]/ { exit } on' "$workflow"; }
image_job="$(job image)"; sign_job="$(job sign)"; smoke_job="$(job arm64-smoke)"

# Keyless signing in a job of its own, the only one that may ask for an OIDC token (a job's permissions replace the workflow's),
# after the image job, on the digest it hands on, never a tag.
check "the build step has an id" grep -q 'id: build' <<<"$image_job"
check "the image job hands its digest on" grep -qxF '      digest: ${{ steps.build.outputs.digest }}' <<<"$image_job"
if [ "$(grep -c 'id-token: write' <<<"$code")" -eq 1 ] && grep -qx '      id-token: write' <<<"$sign_job"; then
  pass "only the sign job may ask for an OIDC token"; else fail "only the sign job may ask for an OIDC token"; fi
check "the sign job follows the image job" grep -qx '    needs: image' <<<"$sign_job"
check "the digest reaches cosign through env" grep -qxF '      DIGEST: ${{ needs.image.outputs.digest }}' <<<"$sign_job"
check "cosign is installed by a pinned action" grep -qE 'uses: sigstore/cosign-installer@[0-9a-f]{40}' <<<"$sign_job"
check "the cosign release is pinned" grep -qE 'cosign-release: v[0-9]+\.[0-9]+\.[0-9]+$' <<<"$sign_job"
check "cosign signs the pushed digest" grep -qF 'cosign sign --yes "$IMAGE@$DIGEST"' <<<"$sign_job"
if [ "$(grep -c 'cosign sign' <<<"$code")" -eq 1 ]; then pass "cosign signs in that one step"; else fail "cosign signs in that one step"; fi
# Nothing goes to Sigstore's public log while the repository is private: the whole sign job waits for public.
check "the signature is made only when public" grep -qx '    if: github.event.repository.private == false' <<<"$sign_job"
check "the attestation is commented in the sign job" grep -qE '^[[:space:]]*#.*actions/attest-build-provenance@[0-9a-f]{40}' <<<"$(raw_job sign)"

# The arm64 smoke under QEMU: a job of its own after the push, on by default (the owner allowed the privileged binfmt),
# switched off by the repository variable BULLSEYE_ARM64_SMOKE=off with no commit.
check "the arm64 smoke follows the image job" grep -qx '    needs: image' <<<"$smoke_job"
check "the arm64 smoke can be switched off" grep -qxF "    if: vars.BULLSEYE_ARM64_SMOKE != 'off'" <<<"$smoke_job"
check "QEMU is set up by a pinned action" grep -qE 'uses: docker/setup-qemu-action@[0-9a-f]{40}' <<<"$smoke_job"
check "the privileged binfmt image is pinned by digest" grep -qE '^ +image: docker\.io/tonistiigi/binfmt:[^@ ]+@sha256:[0-9a-f]{64}$' <<<"$smoke_job"
if grep -q 'setup-qemu-action@' <<<"$image_job$sign_job"; then fail "QEMU is set up only in the smoke job"; else pass "QEMU is set up only in the smoke job"; fi
check "the smoke runs the arm64 image" grep -qF -- '--platform linux/arm64' <<<"$smoke_job"
check "the smoke asks --version" grep -qF 'Bullseye.Control.Host.dll --version' <<<"$smoke_job"
check "the smoke asks --health" grep -qF 'Bullseye.Control.Host.dll --health' <<<"$smoke_job"
# The health wait is a deadline in seconds that fits in the job's timeout, with room for the pull and --version.
budget="$(sed -n 's/^      HEALTH_BUDGET: \([0-9]\+\)$/\1/p' <<<"$smoke_job")"
minutes="$(sed -n 's/^    timeout-minutes: \([0-9]\+\)$/\1/p' <<<"$smoke_job")"
if [ -n "$budget" ] && [ -n "$minutes" ] && [ $((budget + 300)) -le $((minutes * 60)) ]; then pass "the health wait fits the job's timeout"
else fail "the health wait fits the job's timeout" "budget '${budget}' s, timeout '${minutes}' min"; fi
check "the health wait is a deadline" grep -qF 'deadline=$((SECONDS + HEALTH_BUDGET))' <<<"$smoke_job"
check "the smoke cleans up after itself" has 'if: always()'
if grep -qE 'prune' <<<"$code"; then fail "nothing is pruned"; else pass "nothing is pruned"; fi

# GitHub's attestations wait for the public repository: present, commented.
check "the provenance attestation is there, commented" grep -qE '^[[:space:]]*#.*actions/attest-build-provenance@[0-9a-f]{40}' "$workflow"
check "the pruning note stays" grep -q 'provenance and SBOM attestation' "$workflow"

# The release job (Task 3): on a version tag only, after the image and its arm64 smoke, a draft release with release.json, the
# compose file, the environment template and SHA256SUMS over them. The owner publishes the draft.
release_job="$(job release)"
if [ -n "$release_job" ]; then pass "there is a release job"; else fail "there is a release job"; fi
check "the release job follows the image job and the arm64 smoke" grep -qx '    needs: \[image, arm64-smoke\]' <<<"$release_job"
release_if="$(grep -m1 '^    if:' <<<"$release_job")"
check "the release job runs on a version tag only" grep -qF "startsWith(github.ref, 'refs/tags/v')" <<<"$release_if"
check "the release job never runs in a fork" grep -qF 'github.event.repository.fork == false' <<<"$release_if"
check "the release job needs the image built" grep -qF "needs.image.result == 'success'" <<<"$release_if"
check "the release job waits for the arm64 smoke, or its switch" grep -qF "needs.arm64-smoke.result" <<<"$release_if"
check "the release job is not run when cancelled" grep -qF '!cancelled()' <<<"$release_if"
# Its permissions: write the release, read the package, nothing else; and no other job may write the repository.
release_perms="$(awk '/^    permissions:$/ { on = 1; next } on && /^      [a-z-]+: / { sub(/^ +/, ""); print; next } on { exit }' <<<"$release_job")"
if [ "$(sort <<<"$release_perms" | tr '\n' ' ')" = "contents: write packages: read " ]; then pass "the release job may write releases and read packages, nothing else"
else fail "the release job may write releases and read packages, nothing else" "$(tr '\n' ' ' <<<"$release_perms")"; fi
if [ "$(grep -c 'contents: write' <<<"$code")" -eq 1 ]; then pass "only the release job may write the repository"; else fail "only the release job may write the repository"; fi
check "the release job checks out without keeping the token" grep -qx '          persist-credentials: false' <<<"$release_job"
# Untrusted text (the tag's name) reaches the shell through env alone: in this job, ${{ }} appears only in env values, the
# job's if and the registry login.
inline="$(grep -F '${{' <<<"$release_job" | grep -vE '^ +[A-Z_]+: \$\{\{ [^}]+ \}\}$' | grep -vE '^    if: ' \
  | grep -vE '^ +(username|password): \$\{\{ (github\.actor|secrets\.GITHUB_TOKEN) \}\}$' || true)"
if [ -z "$inline" ]; then pass "the release job's expressions reach the shell through env"; else fail "the release job's expressions reach the shell through env" "$inline"; fi
check "the tag reaches the shell through env" grep -qxF '      TAG: ${{ github.ref_name }}' <<<"$release_job"
check "the digest reaches the shell through env" grep -qxF '      DIGEST: ${{ needs.image.outputs.digest }}' <<<"$release_job"
check "the version reaches the shell through env" grep -qxF '      VERSION: ${{ needs.image.outputs.version }}' <<<"$release_job"
check "the control host says its release facts" grep -qF '"$IMAGE@$DIGEST" /app/control/Bullseye.Control.Host.dll --release-facts' <<<"$release_job"
check "the media core says its release facts" grep -qF '"$IMAGE@$DIGEST" /app/media/Bullseye.Media.Host.dll --release-facts' <<<"$release_job"
check "the facts come from the amd64 image" grep -qF 'docker run --rm --platform linux/amd64 --entrypoint dotnet' <<<"$release_job"
check "the manifest is made by the tested script" grep -qF 'bash deploy/release/make-release-json.sh' <<<"$release_job"
check "the manifest's compose contract is read from the compose file" grep -qF -- '--compose-file deploy/docker-compose.yml' <<<"$release_job"
check "breaking and the minimum come from the tracked release file" grep -qF 'deploy/release/release.conf' <<<"$release_job"
check "the checksums cover every asset" grep -qF 'sha256sum -- * >SHA256SUMS' <<<"$release_job"
check "the environment template is published without its leading dot" grep -qF 'deploy/.env.example "$assets/env.example"' <<<"$release_job"
check "the compose file is published" grep -qF 'deploy/docker-compose.yml "$assets/docker-compose.yml"' <<<"$release_job"
draft_step="$(awk '/^      - name: Draft the release$/ { on = 1; print; next } on && /^      - / { exit } on' <<<"$release_job")"
if [ "$(grep -c 'GH_TOKEN' <<<"$release_job")" -eq 1 ] && grep -qxF '          GH_TOKEN: ${{ github.token }}' <<<"$draft_step"; then
  pass "only the drafting step holds the job token"; else fail "only the drafting step holds the job token"; fi
check "the release is a draft, with generated notes, of an existing tag" grep -qF 'gh release create "$TAG" --draft --generate-notes --verify-tag' <<<"$release_job"
check "a prerelease tag makes a prerelease" grep -qF -- '--prerelease' <<<"$release_job"
check "the release job removes the image it pulled" grep -qF 'docker image rm "$IMAGE@$DIGEST"' <<<"$release_job"
check "the release job cleans up when it fails" grep -q 'if: always()' <<<"$release_job"
if grep -qE 'gh release (edit|upload|delete)|--draft=false|--latest' <<<"$release_job"; then fail "the release job never publishes or changes a release"
else pass "the release job never publishes or changes a release"; fi

# A release never becomes latest before its checks: a version tag pushes only its own X.Y.Z (or X.Y.Z-rc.N) at build time, and
# the moving tags (latest, X.Y, X, beta) follow only after the release job has checked it and written release.json.
check "the build pushes the chosen tags, not every computed one" grep -qxF '          tags: ${{ steps.push-tags.outputs.tags }}' <<<"$image_job"
push_step="$(awk '/^      - id: push-tags$/ { on = 1; print; next } on && /^      - / { exit } on' <<<"$image_job")"
check "a version tag pushes only its own version at build time" grep -qF 'tags="$IMAGE:$VERSION"' <<<"$push_step"
check "main pushes every tag it computes" grep -qF 'tags="$ALL_TAGS"' <<<"$push_step"
check "the image job hands the computed tags on" grep -qxF '      tags: ${{ steps.meta.outputs.tags }}' <<<"$image_job"
promote_job="$(job promote)"
if [ -n "$promote_job" ]; then pass "there is a promote job"; else fail "there is a promote job"; fi
check "the moving tags wait for the release job and the signature" grep -qx '    needs: \[image, release, sign\]' <<<"$promote_job"
promote_if="$(grep -m1 '^    if:' <<<"$promote_job")"
# Once public, latest never names an unsigned digest: a skipped signature is fine only while the repository is private.
check "the moving tags need the signature, or a private repository" \
  grep -qF "(needs.sign.result == 'success' || (needs.sign.result == 'skipped' && github.event.repository.private == true))" <<<"$promote_if"
# Two version tags never race: one promote at a time, none cancelled, and no moving tag goes back to an older version.
check "one promote at a time" grep -qx '      group: publish-promote' <<<"$promote_job"
check "a waiting promote is never cancelled" grep -qx '      cancel-in-progress: false' <<<"$promote_job"
check "each moving tag's current version is read" grep -qF 'org\.opencontainers\.image\.version' <<<"$promote_job"
check "a moving tag never goes back to an older version" grep -qF 'bash deploy/release/semver-newer.sh "$VERSION" "$current"' <<<"$promote_job"
check "the version's own tag is not compared" grep -qF '[ "$ref" = "$IMAGE:$VERSION" ]' <<<"$promote_job"
check "the promote job checks out the comparison script" grep -qE 'uses: actions/checkout@[0-9a-f]{40}' <<<"$promote_job"
check "the moving tags need the release checks passed" grep -qF "needs.release.result == 'success'" <<<"$promote_if"
check "the moving tags move on a version tag only" grep -qF "startsWith(github.ref, 'refs/tags/v')" <<<"$promote_if"
check "the moving tags never move in a fork" grep -qF 'github.event.repository.fork == false' <<<"$promote_if"
promote_perms="$(awk '/^    permissions:$/ { on = 1; next } on && /^      [a-z-]+: / { sub(/^ +/, ""); print; next } on { exit }' <<<"$promote_job")"
if [ "$(sort <<<"$promote_perms" | tr '\n' ' ')" = "contents: read packages: write " ]; then pass "the promote job may write packages, nothing else"
else fail "the promote job may write packages, nothing else" "$(tr '\n' ' ' <<<"$promote_perms")"; fi
check "the tags reach the shell through env" grep -qxF '      TAGS: ${{ needs.image.outputs.tags }}' <<<"$promote_job"
check "the version reaches the promote shell through env" grep -qxF '      VERSION: ${{ needs.image.outputs.version }}' <<<"$promote_job"
check "each moving tag is pointed at the checked digest" grep -qF 'docker buildx imagetools create --tag "$ref" "$IMAGE@$DIGEST"' <<<"$promote_job"
check "each moved tag is checked to be that digest" grep -qF '[ "$got" = "$DIGEST" ]' <<<"$promote_job"
check "only this image's tags are moved" grep -qF '"$IMAGE":*)' <<<"$promote_job"
inline="$(grep -F '${{' <<<"$promote_job" | grep -vE '^ +[A-Z_]+: \$\{\{ [^}]+ \}\}$' | grep -vE '^    if: ' \
  | grep -vE '^ +(username|password): \$\{\{ (github\.actor|secrets\.GITHUB_TOKEN) \}\}$' || true)"
if [ -z "$inline" ]; then pass "the promote job's expressions reach the shell through env"; else fail "the promote job's expressions reach the shell through env" "$inline"; fi

# Release notes grouped by label (spec D5), chores left out.
notes_config="$root/.github/release.yml"
if [ -s "$notes_config" ]; then
  pass "the release notes have a configuration"
  for label in breaking security feature fix docs; do
    check "the release notes have a $label category" grep -qE "^ +- $label\$" "$notes_config"
  done
  check "chores are left out of the release notes" grep -qzE 'exclude:[[:space:]]+labels:[[:space:]]+- chore' "$notes_config"
else
  fail "the release notes have a configuration" "no $notes_config"
fi

# No secret but the job token; keyless signing needs none.
others="$(grep -oE 'secrets\.[A-Za-z_]+' <<<"$code" | grep -vx 'secrets.GITHUB_TOKEN' || true)"
if [ -z "$others" ]; then pass "no secret but the job token"; else fail "no secret but the job token" "$others"; fi

exit "$failed"
