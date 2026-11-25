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

# No secret but the job token; keyless signing needs none.
others="$(grep -oE 'secrets\.[A-Za-z_]+' <<<"$code" | grep -vx 'secrets.GITHUB_TOKEN' || true)"
if [ -z "$others" ]; then pass "no secret but the job token"; else fail "no secret but the job token" "$others"; fi

exit "$failed"
