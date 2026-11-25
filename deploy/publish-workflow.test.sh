#!/usr/bin/env bash
# Static tests of .github/workflows/publish.yml, with no Docker and no network: the tags each ref publishes, both
# architectures, the keyless signature of every pushed digest, and the actions pinned by commit. The real run is CI's after a
# merge, and the release rehearsal's. Run: bash deploy/publish-workflow.test.sh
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
tag_rule "every build tags sha-<short>" 'type=sha,prefix=sha-,format=short'
if grep -q 'latest' <<<"$tags"; then fail "latest comes from latest=auto alone"; else pass "latest comes from latest=auto alone"; fi
check "latest only for a release" has 'flavor: latest=auto'

# Both architectures; arm64 is built, not tested on hardware.
check "amd64 and arm64 are built" grep -qE '^[[:space:]]+platforms: linux/amd64,linux/arm64$' <<<"$code"

# Keyless signing: the job's own permissions name id-token (a job's block replaces the workflow's), the build step has the id
# the signature reads, and cosign signs the digest, never a tag.
image_permissions="$(awk '/^  image:/ { on = 1 } on && /^    steps:/ { exit } on' <<<"$code")"
check "the image job may ask for an OIDC token" grep -qx '      id-token: write' <<<"$image_permissions"
check "the build step has an id" has 'id: build'
check "cosign is installed by a pinned action" grep -qE 'uses: sigstore/cosign-installer@[0-9a-f]{40}' <<<"$code"
check "the cosign release is pinned" grep -qE 'cosign-release: v[0-9]+\.[0-9]+\.[0-9]+$' <<<"$code"
check "the digest reaches cosign through env" has 'DIGEST: ${{ steps.build.outputs.digest }}'
check "cosign signs the pushed digest" has 'cosign sign --yes "$IMAGE@$DIGEST"'
# Nothing goes to Sigstore's public log while the repository is private: the installer and the signature both wait for public.
public='if: github.event.repository.private == false'
installer_if="$(grep -B 1 'uses: sigstore/cosign-installer@' <<<"$code" | head -n 1)"
if [ "$installer_if" = "      - $public" ]; then pass "cosign is installed only when public"; else fail "cosign is installed only when public" "'$installer_if'"; fi
sign_step="$(awk '/- name: Sign the pushed digest/ { on = 1; print; next } on && /^      - / { exit } on' <<<"$code")"
check "the signature is made only when public" grep -qx "        $public" <<<"$sign_step"
if [ "$(grep -c 'cosign sign' <<<"$code")" -eq 1 ]; then pass "cosign signs in that one step"; else fail "cosign signs in that one step"; fi
check "the attestation waits for public too" grep -qE "^[[:space:]]*# - $public\$" "$workflow"
if grep -nE 'cosign sign' <<<"$code" | grep -qvF '"$IMAGE@$DIGEST"'; then fail "cosign signs nothing but the digest"; else pass "cosign signs nothing but the digest"; fi

# The arm64 smoke under QEMU, after the signature: a slow emulated run cannot leave a pushed digest unsigned. A job of its own,
# switched off by the repository variable BULLSEYE_ARM64_SMOKE=off with no commit.
smoke_job="$(awk '/^  arm64-smoke:/ { on = 1; print; next } on && /^  [a-z]/ { exit } on' <<<"$code")"
check "the arm64 smoke is a job of its own" grep -q 'needs: image' <<<"$smoke_job"
check "the arm64 smoke can be switched off" grep -qxF "    if: vars.BULLSEYE_ARM64_SMOKE != 'off'" <<<"$smoke_job"
check "QEMU is set up only in that job" grep -q 'docker/setup-qemu-action@' <<<"$smoke_job"
check "the image job hands its digest on" has 'digest: ${{ steps.build.outputs.digest }}'
check "QEMU is set up by a pinned action" grep -qE 'uses: docker/setup-qemu-action@[0-9a-f]{40}' <<<"$code"
check "the smoke runs the arm64 image" has '--platform linux/arm64'
check "the smoke asks --version" has 'Bullseye.Control.Host.dll --version'
check "the smoke asks --health" has 'Bullseye.Control.Host.dll --health'
sign_line="$(line_of 'cosign sign --yes')"; build_line="$(line_of 'id: build')"; qemu_line="$(line_of 'docker/setup-qemu-action@')"
if [ -n "$sign_line" ] && [ -n "$build_line" ] && [ -n "$qemu_line" ] && [ "$build_line" -lt "$sign_line" ] && [ "$sign_line" -lt "$qemu_line" ]; then
  pass "build, then sign, then the arm64 smoke"; else fail "build, then sign, then the arm64 smoke"; fi
check "the smoke cleans up after itself" has 'if: always()'
if grep -qE 'prune' <<<"$code"; then fail "nothing is pruned"; else pass "nothing is pruned"; fi

# GitHub's attestations wait for the public repository: present, commented.
check "the provenance attestation is there, commented" grep -qE '^[[:space:]]*#.*actions/attest-build-provenance@[0-9a-f]{40}' "$workflow"
check "the pruning note stays" grep -q 'provenance and SBOM attestation' "$workflow"

# No secret but the job token; keyless signing needs none.
others="$(grep -oE 'secrets\.[A-Za-z_]+' <<<"$code" | grep -vx 'secrets.GITHUB_TOKEN' || true)"
if [ -z "$others" ]; then pass "no secret but the job token"; else fail "no secret but the job token" "$others"; fi

exit "$failed"
