#!/usr/bin/env bash
# Static tests of .github/workflows/publish.yml, with no Docker and no network: the tags each ref publishes, both
# architectures, the GPU images (amd64), the keyless signature of every pushed digest, the draft release a version tag makes, the actions pinned
# by commit, where each job runs (a release on GitHub-hosted runners), and that no pull request job runs a fork's code. The real run is CI's after a merge, and the release rehearsal's. Run: bash deploy/publish-workflow.test.sh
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
# What starts it: a version tag, a person by hand, or staging.yml, which tags each merge to main and starts this on that tag. This file
# itself never runs for a merge, so what is signed is always signed for a version tag, the one identity the updater trusts.
triggers="$(awk '/^on:/ { on = 1; next } on && /^[a-z]/ { exit } on && NF' <<<"$code")"
check "a person can start a build by hand" grep -qx '  workflow_dispatch:' <<<"$triggers"
check "a version tag starts a build" grep -qF -- '- "v[0-9]+.[0-9]+.[0-9]+"' <<<"$triggers"
if grep -qE 'branches|pull_request|schedule' <<<"$triggers"; then fail "a merge does not start it by itself"; else pass "a merge does not start it by itself"; fi
check "by hand, only main is built" grep -qxF "    if: github.ref_type == 'tag' || github.ref == 'refs/heads/main'" <<<"$(awk '/^  image:/ { on = 1; next } on && /^  [a-z]/ { exit } on' <<<"$code")"
# A build by hand is not thrown away by the next one: the build in progress always finishes.
check "a build in progress is never cancelled" grep -qx '  cancel-in-progress: false' <<<"$code"
# Merges close together: one staging build runs and only the newest waits. A release has a group of its own and waits for none.
check "staging builds share one queue, every other ref has its own" grep -qxF \
  "  group: \${{ github.workflow }}-\${{ contains(github.ref, '-staging.') && 'staging' || github.ref }}" <<<"$code"
if [ "$(grep -c 'ghcr\.io/' <<<"$code")" -eq 1 ]; then pass "no other literal image path"; else fail "no other literal image path"; fi

# Every action pinned to a full commit, not a tag that can move.
# A workflow of this repository (./.github/workflows/...) is read from the same commit, so it has nothing to pin.
unpinned="$(grep -E '^[[:space:]-]*uses:' <<<"$code" | grep -vE '@[0-9a-f]{40}([[:space:]]|$)|uses: \./\.github/workflows/' || true)"
if [ -z "$unpinned" ]; then pass "every action is pinned by commit"; else fail "every action is pinned by commit" "$unpinned"; fi

# The tag rules, in the metadata action's "tags: |" block. The semver {{version}} entry stays first: latest=auto
# takes its verdict from the first entry that makes a tag.
tags="$(awk '/^[[:space:]]+tags: \|$/ { on = 1; next } on && /^[[:space:]]+[a-z-]+:/ { exit } on && NF { sub(/^[[:space:]]+/, ""); print }' <<<"$code")"
first="$(head -n 1 <<<"$tags")"
if [ "$first" = 'type=semver,pattern={{version}}' ]; then pass "the {{version}} entry is first"; else fail "the {{version}} entry is first" "first is '$first'"; fi
tag_rule() { if grep -qxF -- "$2" <<<"$tags"; then pass "$1"; else fail "$1" "no '$2'"; fi; }
tag_rule "a release tags X.Y" 'type=semver,pattern={{major}}.{{minor}}'
tag_rule "a release from 1.0 tags X" "type=semver,pattern={{major}},enable=\${{ !startsWith(github.ref, 'refs/tags/v0.') }}"
tag_rule "a prerelease tags staging" "type=raw,value=staging,enable=\${{ contains(github.ref_name, '-') && startsWith(github.ref, 'refs/tags/v') }}"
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
check "the sign job asks for an OIDC token" grep -qx '      id-token: write' <<<"$sign_job"
check "the sign job follows the image job and the GPU digests" grep -qx '    needs: \[image, gpu-digests\]' <<<"$sign_job"
check "the digest reaches cosign through env" grep -qxF '      DIGEST: ${{ needs.image.outputs.digest }}' <<<"$sign_job"
check "cosign is installed by a pinned action" grep -qE 'uses: sigstore/cosign-installer@[0-9a-f]{40}' <<<"$sign_job"
check "the cosign release is pinned" grep -qE 'cosign-release: v[0-9]+\.[0-9]+\.[0-9]+$' <<<"$sign_job"
check "cosign signs the pushed digest" grep -qF 'refs=("$IMAGE@$DIGEST"' <<<"$sign_job"
if [ "$(grep -c 'cosign sign ' <<<"$code")" -eq 1 ]; then pass "cosign signs images in that one step"; else fail "cosign signs images in that one step"; fi
if [ "$(grep -c 'cosign sign-blob' <<<"$code")" -eq 1 ]; then pass "cosign signs one file, SHA256SUMS"; else fail "cosign signs one file, SHA256SUMS"; fi
# Nothing goes to Sigstore's public log while the repository is private: the whole sign job waits for public.
check "the signature is made only when public" grep -qF "needs.image.result == 'success' && needs.gpu-digests.result == 'success' && github.event.repository.private == false" <<<"$(grep -m1 '^    if:' <<<"$sign_job")"
check "the attestation is commented in the sign job" grep -qE '^[[:space:]]*#.*actions/attest-build-provenance@[0-9a-f]{40}' <<<"$(raw_job sign)"

# The updater image, built and pushed in the image job beside Bullseye's, from deploy/, for both architectures, under
# Bullseye's tags with its own name; signed in the same step; its digest goes into release.json.
check "the image job builds the updater image" grep -qxF '          file: deploy/updater/Dockerfile' <<<"$image_job"
check "the updater image is built from deploy/" grep -qxF '          context: deploy' <<<"$image_job"
if [ "$(grep -cE '^[[:space:]]+platforms: linux/amd64,linux/arm64$' <<<"$image_job")" -eq 2 ]; then pass "both images are built for both architectures"
else fail "both images are built for both architectures"; fi
check "the updater's tags are Bullseye's, renamed" grep -qF 'sed "s|^$IMAGE:|$IMAGE-updater:|"' <<<"$image_job"
check "the updater build pushes those tags" grep -qxF '          tags: ${{ steps.push-tags.outputs.updater_tags }}' <<<"$image_job"
check "the image job hands the updater's digest on" grep -qxF '      updater_digest: ${{ steps.updater-build.outputs.digest }}' <<<"$image_job"
check "the updater digest reaches cosign through env" grep -qxF '      UPDATER_DIGEST: ${{ needs.image.outputs.updater_digest }}' <<<"$sign_job"
check "cosign signs both digests in its one step" grep -qF 'refs=("$IMAGE@$DIGEST" "$IMAGE-updater@$UPDATER_DIGEST")' <<<"$sign_job"
check "cosign signs every listed digest" grep -qF 'cosign sign --yes "${refs[@]}"' <<<"$sign_job"

# The arm64 smoke on a native arm64 runner: a job of its own after the push, on by default, switched off by the repository variable BULLSEYE_ARM64_SMOKE=off with no commit.
check "the arm64 smoke follows the image job" grep -qx '    needs: image' <<<"$smoke_job"
check "the arm64 smoke can be switched off" grep -qxF "    if: vars.BULLSEYE_ARM64_SMOKE != 'off'" <<<"$smoke_job"
if grep -q 'setup-qemu-action@' <<<"$smoke_job"; then fail "the smoke needs no emulator"; else pass "the smoke needs no emulator"; fi
if grep -q 'setup-qemu-action@' <<<"$sign_job"; then fail "the sign job sets up no QEMU"; else pass "the sign job sets up no QEMU"; fi
check "the smoke runs the arm64 image" grep -qF -- '--platform linux/arm64' <<<"$smoke_job"
# A hosted runner's Docker may not know that flag, and the job then failed before it had started the image.
if grep -v '^ *#' <<<"$smoke_job" | grep -qE 'image inspect .*--platform'; then fail "the smoke asks docker image inspect for a platform, a flag an older Docker lacks"
else pass "the smoke needs no docker image inspect --platform"; fi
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

# Where each job runs. A release (a version tag) runs on GitHub-hosted runners only; a push to main stays on the self-hosted
# runner. The jobs a tag and main share pick their runner by the ref; the jobs only a tag runs name the hosted runner outright.
on_tag_hosted='    runs-on: ${{ github.ref_type == '"'tag'"' && '"'ubuntu-24.04'"' || '"'self-hosted'"' }}'
on_arm='    runs-on: ubuntu-24.04-arm'
check "the image job runs a tag on a hosted runner, main on the self-hosted one" grep -qxF "$on_tag_hosted" <<<"$image_job"
check "the sign job runs a tag on a hosted runner, main on the self-hosted one" grep -qxF "$on_tag_hosted" <<<"$sign_job"
check "the arm64 smoke runs on a native arm64 hosted runner" grep -qxF "$on_arm" <<<"$smoke_job"
for name in release-assets release-sign release promote; do
  check "the $name job runs on a hosted runner" grep -qx '    runs-on: ubuntu-24.04' <<<"$(job "$name")"
done
# Every runs-on line is one of those three: no job takes the self-hosted runner for a tag.
others="$(grep -E '^    runs-on:' <<<"$code" | grep -vxF -e "$on_tag_hosted" -e "$on_arm" -e '    runs-on: ubuntu-24.04' || true)"
if [ -z "$others" ]; then pass "no job runs a tag on the self-hosted runner"; else fail "no job runs a tag on the self-hosted runner" "$others"; fi
# qemu_step <job>: the step of that job that uses setup-qemu-action, whole.
qemu_step() { awk '/^      - / { if (s ~ /setup-qemu-action@/) { printf "%s", s; exit } s = "" } { s = s $0 "\n" } END { if (s ~ /setup-qemu-action@/) printf "%s", s }' <<<"$1"; }
# The updater image runs apk in its arm64 stage, so a hosted amd64 runner needs QEMU to build it; the self-hosted runner has it
# registered already.
check "the image job sets up QEMU on a hosted runner alone" grep -qF "if: runner.environment == 'github-hosted'" <<<"$(qemu_step "$image_job")"
check "the image job's QEMU is a pinned action" grep -qE 'uses: docker/setup-qemu-action@[0-9a-f]{40}' <<<"$image_job"
check "the image job's binfmt image is pinned by digest" grep -qE '^ +image: docker\.io/tonistiigi/binfmt:[^@ ]+@sha256:[0-9a-f]{64}$' <<<"$image_job"
# A release is built from nothing cached: the GitHub cache main reads and writes is filled by the self-hosted runner, so a tag
# neither reads nor writes it. Main keeps it.
no_cache_tag='          no-cache: ${{ github.ref_type == '"'tag'"' }}'
for build in build updater-build; do
  step="$(awk -v k="^      - id: $build\$" '$0 ~ k { on = 1; print; next } on && /^      - / { exit } on' <<<"$image_job")"
  check "$build: a tag builds with no cache" grep -qxF "$no_cache_tag" <<<"$step"
  check "$build: a tag reads no cache" grep -qE "^          cache-from: \\$\\{\\{ github\\.ref_type == 'tag' && '' \\|\\| 'type=gha[^']*' \\}\\}$" <<<"$step"
  check "$build: a tag writes no cache" grep -qE "^          cache-to: \\$\\{\\{ github\\.ref_type == 'tag' && '' \\|\\| 'type=gha,mode=m(in|ax)[^']*' \\}\\}$" <<<"$step"
done
# A hosted runner has none of the self-hosted runner's local folders: nothing in the file may lean on them.
if grep -qE '\.superpowers|tool_cache|RUNNER_TOOL_CACHE|DOTNET_INSTALL_DIR' <<<"$code"; then fail "no job leans on the self-hosted runner's folders"
else pass "no job leans on the self-hosted runner's folders"; fi

# A fork's pull request never runs on the self-hosted runner: every job of the pull request workflows says so in its if, and no
# workflow uses pull_request_target.
for wf in pull_request.yml docs.yml public-tree.yml; do
  wf_code="$(grep -v '^[[:space:]]*#' "$root/.github/workflows/$wf")"
  jobs_in="$(awk '/^jobs:$/ { on = 1; next } on && /^  [a-z][a-z0-9-]*:$/ { sub(/:$/, ""); sub(/^  /, ""); print }' <<<"$wf_code")"
  [ -n "$jobs_in" ] || fail "$wf has jobs"
  while IFS= read -r name; do
    [ -n "$name" ] || continue
    block="$(awk -v k="^  $name:\$" '$0 ~ k { on = 1; next } on && /^  [a-z]/ { exit } on' <<<"$wf_code")"
    check "$wf: $name never runs a fork's pull request" \
      grep -qF 'github.event.pull_request.head.repo.full_name == github.repository' <<<"$(grep -m1 '^    if:' <<<"$block")"
  done <<<"$jobs_in"
done
if grep -rqE '^[[:space:]]*pull_request_target:' "$root/.github/workflows"; then fail "no workflow uses pull_request_target"
else pass "no workflow uses pull_request_target"; fi

# A fork's pull request gets the light checks of pull_request_fork.yml instead, on GitHub-hosted runners only: every job runs for
# a fork's ready pull request alone, never on the self-hosted runner, with read-only rights and pinned actions.
fork_wf="$root/.github/workflows/pull_request_fork.yml"
if [ -s "$fork_wf" ]; then
  pass "there is a fork workflow"
  fork_code="$(grep -v '^[[:space:]]*#' "$fork_wf")"
  check "the fork workflow runs on pull requests" grep -qx '  pull_request:' <<<"$fork_code"
  check "the fork workflow is read-only" grep -qzE 'permissions:[[:space:]]+contents: read' <<<"$fork_code"
  if grep -qE 'write' <<<"$(awk '/^ *permissions:$/ { on = 1; next } on && /^ +[a-z-]+: / { print; next } { on = 0 }' <<<"$fork_code")"; then
    fail "the fork workflow writes nothing"; else pass "the fork workflow writes nothing"; fi
  fork_jobs="$(awk '/^jobs:$/ { on = 1; next } on && /^  [a-z][a-z0-9-]*:$/ { sub(/:$/, ""); sub(/^  /, ""); print }' <<<"$fork_code")"
  [ -n "$fork_jobs" ] || fail "the fork workflow has jobs"
  while IFS= read -r name; do
    [ -n "$name" ] || continue
    block="$(awk -v k="^  $name:\$" '$0 ~ k { on = 1; next } on && /^  [a-z]/ { exit } on' <<<"$fork_code")"
    check "fork: $name runs on a hosted runner" grep -qx '    runs-on: ubuntu-24.04' <<<"$block"
    fork_if="$(grep -m1 '^    if:' <<<"$block")"
    check "fork: $name runs for a fork's pull request alone" grep -qF 'github.event.pull_request.head.repo.full_name != github.repository' <<<"$fork_if"
    check "fork: $name skips a draft" grep -qF 'github.event.pull_request.draft == false' <<<"$fork_if"
  done <<<"$fork_jobs"
  if grep -q 'self-hosted' <<<"$fork_code"; then fail "the fork workflow never names the self-hosted runner"; else pass "the fork workflow never names the self-hosted runner"; fi
  unpinned="$(grep -E '^[[:space:]-]*uses:' <<<"$fork_code" | grep -vE '@[0-9a-f]{40}([[:space:]]|$)' || true)"
  if [ -z "$unpinned" ]; then pass "the fork workflow's actions are pinned by commit"; else fail "the fork workflow's actions are pinned by commit" "$unpinned"; fi
  check "the fork checkout keeps no token" grep -qx '          persist-credentials: false' <<<"$fork_code"
  if grep -qE 'secrets\.|GH_TOKEN|github\.token' <<<"$fork_code"; then fail "the fork workflow uses no token"; else pass "the fork workflow uses no token"; fi
else
  fail "there is a fork workflow" "no $fork_wf"
fi

# GitHub's attestations wait for the public repository: present, commented.
check "the provenance attestation is there, commented" grep -qE '^[[:space:]]*#.*actions/attest-build-provenance@[0-9a-f]{40}' "$workflow"
check "the pruning note stays" grep -q 'provenance and SBOM attestation' "$workflow"

# The release, in three jobs, each with only the rights its step needs. On a version tag only, after the image and its
# arm64 smoke: release-assets makes release.json, the compose file, the environment template, the install script and
# SHA256SUMS over them; release-sign (only once public) signs SHA256SUMS keyless, the one job besides the image's sign job that
# may ask for an OIDC token; release drafts the release with the assets and the signature. The owner publishes the draft.
perms() { awk '/^    permissions:$/ { on = 1; next } on && /^      [a-z-]+: / { sub(/^ +/, ""); print; next } on { exit }' <<<"$1" | sort | tr '\n' ' '; }
pinned_upload='uses: actions/upload-artifact@[0-9a-f]{40}'
pinned_download='uses: actions/download-artifact@[0-9a-f]{40}'
# Untrusted text (the tag's name) reaches the shell through env alone: ${{ }} appears only in env values, the job's if and the
# registry login.
inline_of() {
  grep -F '${{' <<<"$1" | grep -vE '^ +[A-Z_]+: \$\{\{ [^}]+ \}\}$' | grep -vE '^    if: ' \
    | grep -vE '^ +(username|password): \$\{\{ (github\.actor|secrets\.GITHUB_TOKEN) \}\}$' || true
}

assets_job="$(job release-assets)"
if [ -n "$assets_job" ]; then pass "there is a release-assets job"; else fail "there is a release-assets job"; fi
check "the assets follow the image job, the arm64 smoke and the GPU digests" grep -qx '    needs: \[image, arm64-smoke, gpu-digests\]' <<<"$assets_job"
assets_if="$(grep -m1 '^    if:' <<<"$assets_job")"
check "the assets are made on a version tag only" grep -qF "startsWith(github.ref, 'refs/tags/v')" <<<"$assets_if"
check "the assets are never made in a fork" grep -qF 'github.event.repository.fork == false' <<<"$assets_if"
check "the assets need the image built" grep -qF "needs.image.result == 'success'" <<<"$assets_if"
check "the assets wait for the arm64 smoke, or its switch" grep -qF "needs.arm64-smoke.result" <<<"$assets_if"
check "the assets are not made when cancelled" grep -qF '!cancelled()' <<<"$assets_if"
if [ "$(perms "$assets_job")" = "contents: read packages: read " ]; then pass "the assets job reads the repository and the package, nothing else"
else fail "the assets job reads the repository and the package, nothing else" "$(perms "$assets_job")"; fi
check "the assets job checks out without keeping the token" grep -qx '          persist-credentials: false' <<<"$assets_job"
inline="$(inline_of "$assets_job")"
if [ -z "$inline" ]; then pass "the assets job's expressions reach the shell through env"; else fail "the assets job's expressions reach the shell through env" "$inline"; fi
check "the tag reaches the shell through env" grep -qxF '      TAG: ${{ github.ref_name }}' <<<"$assets_job"
check "the digest reaches the shell through env" grep -qxF '      DIGEST: ${{ needs.image.outputs.digest }}' <<<"$assets_job"
check "the version reaches the shell through env" grep -qxF '      VERSION: ${{ needs.image.outputs.version }}' <<<"$assets_job"
check "the control host says its release facts" grep -qF '"$IMAGE@$DIGEST" /app/control/Bullseye.Control.Host.dll --release-facts' <<<"$assets_job"
check "the media core says its release facts" grep -qF '"$IMAGE@$DIGEST" /app/media/Bullseye.Media.Host.dll --release-facts' <<<"$assets_job"
check "the facts come from the amd64 image" grep -qF 'docker run --rm --platform linux/amd64 --entrypoint dotnet' <<<"$assets_job"
check "the manifest is made by the tested script" grep -qF 'bash deploy/release/make-release-json.sh' <<<"$assets_job"
check "the manifest names the updater image's digest" grep -qF -- '--updater-digest "$UPDATER_DIGEST"' <<<"$assets_job"
check "the updater digest reaches the shell through env" grep -qxF '      UPDATER_DIGEST: ${{ needs.image.outputs.updater_digest }}' <<<"$assets_job"
check "the manifest's compose contract is read from the compose file" grep -qF -- '--compose-file deploy/docker-compose.yml' <<<"$assets_job"
check "breaking and the minimum come from the tracked release file" grep -qF 'deploy/release/release.conf' <<<"$assets_job"
check "the checksums cover every asset" grep -qF 'sha256sum -- * >SHA256SUMS' <<<"$assets_job"
check "the environment template is published without its leading dot, naming its release" \
  grep -qF 'sed "s/^BULLSEYE_VERSION=.*/BULLSEYE_VERSION=$VERSION/" deploy/.env.example >"$assets/env.example"' <<<"$assets_job"
check "the assets job checks that the template names its release" grep -qF 'grep -qx "BULLSEYE_VERSION=$VERSION" "$assets/env.example"' <<<"$assets_job"
check "the compose file is published" grep -qF 'deploy/docker-compose.yml "$assets/docker-compose.yml"' <<<"$assets_job"
check "the install script is published, always" grep -qxF '          cp deploy/install.sh "$assets/install.sh"' <<<"$assets_job"
check "the assets go on as an artifact, by a pinned action" grep -qE "$pinned_upload" <<<"$assets_job"
check "the assets job removes the image it pulled" grep -qF 'docker image rm "$IMAGE@$DIGEST"' <<<"$assets_job"
check "the assets job cleans up when it fails" grep -q 'if: always()' <<<"$assets_job"
if grep -qE 'gh release|GH_TOKEN|id-token|cosign' <<<"$assets_job"; then fail "the assets job neither drafts nor signs"
else pass "the assets job neither drafts nor signs"; fi

# release-sign: SHA256SUMS alone comes in as an artifact, is signed keyless into a bundle, and the bundle goes out as an artifact.
# Only once public: the signature puts the repository, the ref and the commit in Sigstore's public log.
sumsign_job="$(job release-sign)"
if [ -n "$sumsign_job" ]; then pass "there is a release-sign job"; else fail "there is a release-sign job"; fi
check "the checksums are signed after the assets" grep -qx '    needs: release-assets' <<<"$sumsign_job"
check "the checksums are signed only when public" grep -qF "needs.release-assets.result == 'success' && github.event.repository.private == false" <<<"$(grep -m1 '^    if:' <<<"$sumsign_job")"
if [ "$(perms "$sumsign_job")" = "contents: read id-token: write " ]; then pass "the release-sign job asks for an OIDC token, nothing else"
else fail "the release-sign job asks for an OIDC token, nothing else" "$(perms "$sumsign_job")"; fi
check "the release-sign job takes the assets' artifact by a pinned action" grep -qE "$pinned_download" <<<"$sumsign_job"
check "the release-sign job installs cosign by a pinned action" grep -qE 'uses: sigstore/cosign-installer@[0-9a-f]{40}' <<<"$sumsign_job"
check "the release-sign job pins the cosign release" grep -qE 'cosign-release: v[0-9]+\.[0-9]+\.[0-9]+$' <<<"$sumsign_job"
check "SHA256SUMS is signed into a bundle" grep -qF 'cosign sign-blob --yes --bundle "$sums/SHA256SUMS.sigstore.json" "$sums/SHA256SUMS"' <<<"$sumsign_job"
check "the bundle goes on as an artifact, by a pinned action" grep -qE "$pinned_upload" <<<"$sumsign_job"
if grep -qE 'actions/checkout|gh release|GH_TOKEN|docker ' <<<"$sumsign_job"; then fail "the release-sign job checks out, drafts and runs nothing else"
else pass "the release-sign job checks out, drafts and runs nothing else"; fi
inline="$(inline_of "$sumsign_job")"
if [ -z "$inline" ]; then pass "the release-sign job's expressions reach the shell through env"; else fail "the release-sign job's expressions reach the shell through env" "$inline"; fi
if [ "$(grep -c 'id-token: write' <<<"$code")" -eq 2 ] && grep -qx '      id-token: write' <<<"$sign_job" \
  && grep -qx '      id-token: write' <<<"$sumsign_job"; then
  pass "only the two signing jobs may ask for an OIDC token"; else fail "only the two signing jobs may ask for an OIDC token"; fi

# release: the draft, with the assets and, once public, the signature; a public release is never drafted unsigned.
release_job="$(job release)"
if [ -n "$release_job" ]; then pass "there is a release job"; else fail "there is a release job"; fi
check "the draft follows the assets and their signature" grep -qx '    needs: \[release-assets, release-sign, sign, checks\]' <<<"$release_job"
release_if="$(grep -m1 '^    if:' <<<"$release_job")"
check "the draft needs the assets made" grep -qF "needs.release-assets.result == 'success'" <<<"$release_if"
check "the draft needs the signature, or a private repository" \
  grep -qF "(needs.release-sign.result == 'success' || (needs.release-sign.result == 'skipped' && github.event.repository.private == true))" <<<"$release_if"
# A staging build is offered to servers the moment its release is made, so the images it names are signed by then too.
check "the release waits for the images' signatures, or a private repository" \
  grep -qF "(needs.sign.result == 'success' || (needs.sign.result == 'skipped' && github.event.repository.private == true))" <<<"$release_if"
# The whole suite of checks.yml runs on a release's tag, and its draft waits for it. A staging build does not wait: main.yml runs
# the same suite on the merge itself.
checks_job="$(job checks)"
check "a release runs the full checks" grep -qx '    uses: ./.github/workflows/checks.yml' <<<"$checks_job"
check "a release's checks run on hosted runners" grep -qx '      runner: ubuntu-24.04' <<<"$checks_job"
check "a staging build and a build of main leave the checks out" \
  grep -qF "if: github.ref_type == 'tag' && !contains(github.ref, '-staging.')" <<<"$checks_job"
check "a release is not drafted before its checks pass" \
  grep -qF "(needs.checks.result == 'success' || (needs.checks.result == 'skipped' && contains(github.ref, '-staging.')))" <<<"$release_if"
check "the draft is not made when cancelled" grep -qF '!cancelled()' <<<"$release_if"
if [ "$(perms "$release_job")" = "contents: write " ]; then pass "the release job may write releases, nothing else"
else fail "the release job may write releases, nothing else" "$(perms "$release_job")"; fi
old_job="$(job old-staging)"
if [ "$(grep -c 'contents: write' <<<"$code")" -eq 2 ] && grep -qx '      contents: write' <<<"$old_job"; then
  pass "only the release job and the staging clean-up may write the repository"; else fail "only the release job and the staging clean-up may write the repository"; fi
check "the release job checks out without keeping the token" grep -qx '          persist-credentials: false' <<<"$release_job"
check "the release job takes the artifacts by a pinned action" grep -qE "$pinned_download" <<<"$release_job"
inline="$(inline_of "$release_job")"
if [ -z "$inline" ]; then pass "the release job's expressions reach the shell through env"; else fail "the release job's expressions reach the shell through env" "$inline"; fi
draft_step="$(awk '/^      - name: Draft the release$/ { on = 1; print; next } on && /^      - / { exit } on' <<<"$release_job")"
if [ "$(grep -c 'GH_TOKEN' <<<"$release_job")" -eq 1 ] && grep -qxF '          GH_TOKEN: ${{ github.token }}' <<<"$draft_step"; then
  pass "only the drafting step holds the job token"; else fail "only the drafting step holds the job token"; fi
check "the release has generated notes, of an existing tag" grep -qF 'gh release create "$TAG" --generate-notes --verify-tag "${flags[@]}"' <<<"$release_job"
# A person publishes every release but a staging build, and only a tag of exactly that shape is one.
check "a release is a draft unless its tag is a staging build's" \
  grep -qF 'if ! [[ "$TAG" =~ ^v[0-9]+\.[0-9]+\.[0-9]+-staging\.[0-9]+$ ]]; then flags+=(--draft); fi' <<<"$release_job"
check "the notes start at the release before, not at the last staging build" grep -qF 'bash deploy/release/release-tags.sh previous "${TAG#v}"' <<<"$release_job"
# Latest is set on purpose, never left to GitHub's guess: the detector models' releases (deploy/fetch-models.sh) live in the
# same repository, and releases/latest/download/install.sh must reach the app's newest release.
check "a prerelease tag makes a prerelease, never Latest" grep -qF -- 'flags+=(--prerelease --latest=false)' <<<"$release_job"
check "a release tag is drafted as Latest" grep -qF -- 'flags+=(--latest)' <<<"$release_job"
check "a release of an older line is compared with the Latest one" \
  grep -qF 'bash deploy/release/semver-newer.sh "${TAG#v}" "${current#v}"' <<<"$release_job"
check "a release of an older line does not take Latest from a newer one" grep -qF -- 'flags+=(--latest=false)' <<<"$release_job"
check "the drafting step reads Latest from its own repository" grep -qxF '          GH_REPO: ${{ github.repository }}' <<<"$draft_step"
if grep -qE 'gh release (edit|upload|delete)|--draft=false' <<<"$release_job"; then fail "the release job never publishes or changes a release"
else pass "the release job never publishes or changes a release"; fi

# Old staging builds: after a staging build only, once its release is out, and only what the tested script names. The version check
# reads the newest 30 releases, so builds left to pile up would push the last stable release out of every server's sight.
old_if="$(grep -m1 '^    if:' <<<"$old_job")"
check "the clean-up follows the release" grep -qx '    needs: \[release, promote\]' <<<"$old_job"
check "the clean-up runs after a staging build only" grep -qF "startsWith(github.ref, 'refs/tags/v') && contains(github.ref, '-staging.')" <<<"$old_if"
check "the clean-up never runs in a fork" grep -qF 'github.event.repository.fork == false' <<<"$old_if"
check "the tested script names what goes, ten kept" grep -qF 'bash deploy/release/release-tags.sh old-staging 10 "$TAG"' <<<"$old_job"
if [ "$(perms "$old_job")" = "contents: write " ]; then pass "the clean-up may write releases, nothing else"; else fail "the clean-up may write releases, nothing else" "$(perms "$old_job")"; fi
inline="$(inline_of "$old_job")"
if [ -z "$inline" ]; then pass "the clean-up's expressions reach the shell through env"; else fail "the clean-up's expressions reach the shell through env" "$inline"; fi

# staging.yml: each merge to main becomes a tag vX.Y.Z-staging.N, and publish.yml is started on that tag.
staging="$(grep -v '^[[:space:]]*#' "$root/.github/workflows/staging.yml" 2>/dev/null)"
staging_on="$(awk '/^on:/ { on = 1; next } on && /^[a-z]/ { exit } on && NF' <<<"$staging")"
if grep -qx '    branches: \[main\]' <<<"$staging_on" && ! grep -qE 'pull_request|schedule|tags:' <<<"$staging_on"; then pass "staging: a merge to main alone starts it"
else fail "staging: a merge to main alone starts it" "$staging_on"; fi
check "staging: never in a fork" grep -qF 'if: github.event.repository.fork == false' <<<"$staging"
check "staging: on a hosted runner" grep -qx '    runs-on: ubuntu-24.04' <<<"$staging"
if grep -q 'self-hosted' <<<"$staging"; then fail "staging: never on the self-hosted runner"; else pass "staging: never on the self-hosted runner"; fi
if [ "$(perms "$staging")" = "actions: write contents: write " ]; then pass "staging: may tag and start a workflow, nothing else"; else fail "staging: may tag and start a workflow, nothing else" "$(perms "$staging")"; fi
check "staging: the version comes from the tested script" grep -qF 'bash deploy/release/release-tags.sh next-staging "$count"' <<<"$staging"
check "staging: counted along main, so it only goes up" grep -qF 'git rev-list --count --first-parent HEAD' <<<"$staging"
check "staging: the whole history is there to count" grep -qx '          fetch-depth: 0' <<<"$staging"
check "staging: publish.yml runs on the tag, so it is signed as a release is" grep -qF 'gh workflow run publish.yml --ref "$tag"' <<<"$staging"
check "staging: a build that is out is never made again" grep -qF 'if gh release view "$tag" >/dev/null 2>&1; then' <<<"$staging"
check "staging: the checkout keeps no token" grep -qx '          persist-credentials: false' <<<"$staging"
unpinned="$(grep -E '^[[:space:]-]*uses:' <<<"$staging" | grep -vE '@[0-9a-f]{40}([[:space:]]|$)' || true)"
if [ -n "$staging" ] && [ -z "$unpinned" ]; then pass "staging: every action is pinned by commit"; else fail "staging: every action is pinned by commit" "$unpinned"; fi

# The compose contract: the compose file and the template a release publishes. compose pull never delivers
# a changed compose file, so the file says which contract it is, the release it runs comes from .env, and nothing but an
# opt-in updater would ever hold the Docker socket.
compose_file="$root/deploy/docker-compose.yml"
env_example="$root/deploy/.env.example"
compose_code="$(grep -v '^[[:space:]]*#' "$compose_file")"
if [ "$(grep -c '^x-bullseye-compose:' "$compose_file")" -eq 1 ] && grep -qx 'x-bullseye-compose: 1' "$compose_file"; then
  pass "the compose file is contract 1, said once"; else fail "the compose file is contract 1, said once"; fi
check "the container is told its compose contract, the same number" grep -qx '      BULLSEYE_COMPOSE_CONTRACT: "1"' <<<"$compose_code"
image_line="$(grep -m1 '^    image: ' <<<"$compose_code")"
check "the image is pinned by BULLSEYE_VERSION, and BULLSEYE_IMAGE still names it whole" \
  grep -qxF '    image: ${BULLSEYE_IMAGE:-ghcr.io/homosanians/bullseye:${BULLSEYE_VERSION:?Set BULLSEYE_VERSION in .env}${BULLSEYE_VARIANT:+-${BULLSEYE_VARIANT}}}' <<<"$image_line"
# The image line read the way Compose reads it (the same syntax as the shell's): a version, an image, or neither.
image_expr="${image_line#    image: }"
image_with() { env -u BULLSEYE_IMAGE -u BULLSEYE_VERSION -u BULLSEYE_VARIANT "$@" bash -c "printf '%s' \"$image_expr\"" 2>&1; }
check "a version in .env picks that release" test "$(image_with BULLSEYE_VERSION=0.1.0)" = "ghcr.io/homosanians/bullseye:0.1.0"
check "BULLSEYE_IMAGE wins, with no version needed" test "$(image_with BULLSEYE_IMAGE=bullseye:pr)" = "bullseye:pr"
check "BULLSEYE_VARIANT picks that release's GPU image" \
  test "$(image_with BULLSEYE_VERSION=0.1.0 BULLSEYE_VARIANT=openvino)" = "ghcr.io/homosanians/bullseye:0.1.0-openvino"
check "BULLSEYE_IMAGE wins over the variant too" test "$(image_with BULLSEYE_IMAGE=bullseye:pr BULLSEYE_VARIANT=cuda)" = "bullseye:pr"
if out="$(image_with)"; then fail "no version and no image stops with the reason" "got '$out'"
elif grep -qF 'Set BULLSEYE_VERSION in .env' <<<"$out"; then pass "no version and no image stops with the reason"
else fail "no version and no image stops with the reason" "$out"; fi
if grep -qE ':(latest|main|edge)\}' <<<"$image_line"; then fail "the compose file never defaults to a moving tag"; else pass "the compose file never defaults to a moving tag"; fi
if [ "$(grep -c '^BULLSEYE_VERSION=' "$env_example")" -eq 1 ] && grep -qx 'BULLSEYE_VERSION=' "$env_example"; then
  pass "the template has one BULLSEYE_VERSION line, which the release fills"; else fail "the template has one BULLSEYE_VERSION line, which the release fills"; fi
stamped="$(sed "s/^BULLSEYE_VERSION=.*/BULLSEYE_VERSION=0.1.0/" "$env_example")"
check "the release's template names the release" grep -qx 'BULLSEYE_VERSION=0.1.0' <<<"$stamped"
# The updates volume (the version check's and the updater's request files), shared by the app and the updater.
check "the updates volume is mounted at /updates" grep -qx '      - updates:/updates' <<<"$compose_code"
check "the container is told where the updates folder is" grep -qx '      BULLSEYE_UPDATES_DIR: /updates' <<<"$compose_code"
check "the updates volume is declared" awk '/^volumes:$/ { on = 1; next } on && /^[^ ]/ { on = 0 } on && /^  updates:$/ { f = 1 } END { exit !f }' <<<"$compose_code"
# The updater: opt-in under its profile, the only service that holds the Docker socket; Bullseye never does.
service() { awk -v k="^  $1:\$" '$0 ~ k { on = 1; print; next } on && /^(  )?[a-z]/ { exit } on' <<<"$compose_code"; }
app_service="$(service bullseye)"; updater_service="$(service bullseye-updater)"
check "the updater service is there" test -n "$updater_service"
check "the updater starts only under its profile" grep -qx '    profiles: \[updater\]' <<<"$updater_service"
check "the updater runs its own image, of the release in .env" \
  grep -qxF '    image: ghcr.io/homosanians/bullseye-updater:${BULLSEYE_VERSION:-unset}' <<<"$updater_service"
check "the updater holds the Docker socket" grep -qx '      - /var/run/docker.sock:/var/run/docker.sock' <<<"$updater_service"
if grep -q 'docker\.sock' <<<"$app_service"; then fail "Bullseye never holds the Docker socket"; else pass "Bullseye never holds the Docker socket"; fi
if [ "$(grep -c 'docker\.sock' <<<"$compose_code")" -eq 1 ]; then pass "the socket is mounted once, in the updater"; else fail "the socket is mounted once, in the updater"; fi
if grep -qE '^    (ports|network_mode|privileged):' <<<"$updater_service"; then fail "the updater publishes nothing and is not privileged"
else pass "the updater publishes nothing and is not privileged"; fi
check "the updater mounts the install folder" grep -qx '      - \.:/install' <<<"$updater_service"
check "the updater mounts the data volume for the backup" grep -qx '      - data:/bullseye-data' <<<"$updater_service"
check "the updater shares the updates volume" grep -qx '      - updates:/updates' <<<"$updater_service"
check "the updater acts on this project alone" grep -qx '      COMPOSE_PROJECT_NAME: bullseye' <<<"$updater_service"
check "the project is the compose file's own name" grep -qx 'name: bullseye' <<<"$compose_code"
check "the updater acts on this image repository alone" grep -qx '      BULLSEYE_IMAGE_REPO: ghcr.io/homosanians/bullseye' <<<"$updater_service"
check "the updater drops every capability" grep -qx '    cap_drop: \[ALL\]' <<<"$updater_service"
check "the updater gets back only what the backup needs" grep -qx '    cap_add: \[CHOWN, DAC_OVERRIDE, FOWNER\]' <<<"$updater_service"
check "the updater gains no privileges" grep -qx '      - no-new-privileges:true' <<<"$updater_service"
# The image ships /updates owned by the app's user, as /data, so a new named volume is writable.
dockerfile="$root/Dockerfile"
check "the image makes an empty /updates" grep -qF 'mkdir -p /out/data /out/recordings /out/updates' "$dockerfile"
check "the image's /updates belongs to the app's user" grep -qxF 'COPY --from=build --chown=${APP_UID}:${APP_UID} /out/updates /updates' "$dockerfile"
check "/updates is a volume" grep -qxF 'VOLUME ["/data", "/recordings", "/updates"]' "$dockerfile"
# The pull request's compose check names a version, and checks the other cases: an image beside it, an image alone, and neither.
pr_workflow="$root/.github/workflows/checks.yml"
check "the pull request checks the compose file with a version" \
  grep -qF 'BULLSEYE_VERSION=0.0.0-ci docker compose --env-file /dev/null --file deploy/docker-compose.yml config --quiet' "$pr_workflow"
check "the pull request checks that an image named whole wins over the version" \
  grep -qF 'BULLSEYE_VERSION=0.0.0-ci BULLSEYE_IMAGE=bullseye:pr docker compose --env-file /dev/null --file deploy/docker-compose.yml config --images' "$pr_workflow"
check "the pull request checks the compose file with an image alone" \
  grep -qF 'BULLSEYE_IMAGE=bullseye:pr docker compose --env-file /dev/null --file deploy/docker-compose.yml config --quiet' "$pr_workflow"
check "the pull request checks that neither stops with the reason" grep -qF "grep -qF 'Set BULLSEYE_VERSION in .env'" "$pr_workflow"

# A release never becomes latest before its checks: a version tag pushes only its own X.Y.Z (or X.Y.Z-rc.N) at build time, and
# the moving tags (latest, X.Y, X, staging) follow only after the release job has checked it and written release.json.
check "the build pushes the chosen tags, not every computed one" grep -qxF '          tags: ${{ steps.push-tags.outputs.tags }}' <<<"$image_job"
push_step="$(awk '/^      - id: push-tags$/ { on = 1; print; next } on && /^      - / { exit } on' <<<"$image_job")"
check "a version tag pushes only its own version at build time" grep -qF 'tags="$IMAGE:$VERSION"' <<<"$push_step"
check "main pushes every tag it computes" grep -qF 'tags="$ALL_TAGS"' <<<"$push_step"
check "the image job hands the computed tags on" grep -qxF '      tags: ${{ steps.meta.outputs.tags }}' <<<"$image_job"

# The full checks: one list (checks.yml), called by a pull request on the self-hosted runner, by each merge to main and by a release
# on hosted ones. The caller names the runner, so the fork guard above stays with the one caller that names the self-hosted one.
checks_code="$(grep -v '^[[:space:]]*#' "$root/.github/workflows/checks.yml" 2>/dev/null)"
if [ "$(awk '/^on:/ { on = 1; next } on && /^[a-z]/ { exit } on && /^  [a-z]/' <<<"$checks_code")" = "  workflow_call:" ]; then
  pass "checks: only another workflow starts them"; else fail "checks: only another workflow starts them"; fi
if [ -n "$checks_code" ] && ! grep -E '^    runs-on:' <<<"$checks_code" | grep -qvxF '    runs-on: ${{ inputs.runner }}'; then
  pass "checks: every job runs where the caller says"; else fail "checks: every job runs where the caller says"; fi
if [ -n "$checks_code" ] && ! grep -qE ': write$' <<<"$checks_code"; then pass "checks: read-only"; else fail "checks: read-only"; fi
unpinned="$(grep -E '^[[:space:]-]*uses:' <<<"$checks_code" | grep -vE '@[0-9a-f]{40}([[:space:]]|$)' || true)"
if [ -n "$checks_code" ] && [ -z "$unpinned" ]; then pass "checks: every action is pinned by commit"; else fail "checks: every action is pinned by commit" "$unpinned"; fi
for name in dotnet camerasim image e2e web-lint web-test web-e2e; do
  check "checks: there is a $name job" grep -qx "  $name:" <<<"$checks_code"
done
check "a pull request runs the full checks" grep -qx '    uses: ./.github/workflows/checks.yml' "$root/.github/workflows/pull_request.yml"
main_code="$(grep -v '^[[:space:]]*#' "$root/.github/workflows/main.yml" 2>/dev/null)"
main_on="$(awk '/^on:/ { on = 1; next } on && /^[a-z]/ { exit } on && NF' <<<"$main_code")"
if grep -qx '    branches: \[main\]' <<<"$main_on" && ! grep -qE 'pull_request|schedule|tags:|workflow_dispatch' <<<"$main_on"; then
  pass "main: a merge to main alone starts it"; else fail "main: a merge to main alone starts it" "$main_on"; fi
check "main: runs the full checks" grep -qx '    uses: ./.github/workflows/checks.yml' <<<"$main_code"
check "main: on hosted runners" grep -qx '      runner: ubuntu-24.04' <<<"$main_code"
check "main: never in a fork" grep -qF 'if: github.event.repository.fork == false' <<<"$main_code"
if [ -n "$main_code" ] && ! grep -qE 'self-hosted|: write$|cancel-in-progress' <<<"$main_code"; then
  pass "main: read-only, never self-hosted, and no merge's run is cancelled"; else fail "main: read-only, never self-hosted, and no merge's run is cancelled"; fi

# The GPU images: the Dockerfile's openvino and cuda targets, amd64 only, in a job of their own after the plain image, on a version
# tag always and on main only when the repository variable says so; started once before their digest is handed on; one place
# (gpu-digests) for the digests the signature, release.json and the moving tags use. A failed leg never stops the release.
gpu_job="$(job gpu-image)"; digests_job="$(job gpu-digests)"
if [ -n "$gpu_job" ] && [ -n "$digests_job" ]; then pass "there are gpu-image and gpu-digests jobs"; else fail "there are gpu-image and gpu-digests jobs"; fi
check "the GPU images follow the plain image" grep -qx '    needs: image' <<<"$gpu_job"
check "the GPU images are built on a tag, or on main when asked" \
  grep -qF "needs.image.result == 'success' && ((github.ref_type == 'tag' && !contains(github.ref, '-staging.')) || vars.BULLSEYE_GPU_IMAGES_ON_MAIN == 'on')" <<<"$(grep -m1 '^    if:' <<<"$gpu_job")"
check "one leg per GPU image, none cancelling the other" grep -qx '      fail-fast: false' <<<"$gpu_job"
check "the legs are openvino and cuda" grep -qx '        variant: \[openvino, cuda\]' <<<"$gpu_job"
check "each leg builds its own target" grep -qxF '          target: ${{ matrix.variant }}' <<<"$gpu_job"
check "the GPU images are amd64 only" grep -qxF '          platforms: linux/amd64' <<<"$gpu_job"
check "a GPU image's tag is the version or edge with its suffix" grep -qF 'if [ "$REF_TYPE" = tag ]; then tag="$VERSION"; else tag=edge; fi' <<<"$gpu_job"
check "the GPU tag carries the variant" grep -qF 'echo "tags=$IMAGE:$tag-$VARIANT"' <<<"$gpu_job"
# A GPU image is pushed by digest alone and tagged only after it started, so a failed one never has a version or edge tag.
gpu_build="$(awk '/^      - id: gpu-build$/ { on = 1; print; next } on && /^      - / { exit } on' <<<"$gpu_job")"
check "the GPU image is pushed by digest, with no tag" grep -qxF '          outputs: type=image,name=${{ env.IMAGE }},push-by-digest=true,name-canonical=true,push=true' <<<"$gpu_build"
if grep -qE '^ +(tags|push):' <<<"$gpu_build"; then fail "the GPU build step sets no tag and no push"; else pass "the GPU build step sets no tag and no push"; fi
check "the GPU image carries the plain image's labels" grep -qxF '          labels: ${{ needs.image.outputs.labels }}' <<<"$gpu_build"
check "the image job hands its labels on" grep -qxF '      labels: ${{ steps.meta.outputs.labels }}' <<<"$image_job"
start_line="$(line_of 'name: Start the GPU image once')"; tag_line="$(line_of 'name: Tag the started GPU image')"
if [ -n "$start_line" ] && [ -n "$tag_line" ] && [ "$start_line" -lt "$tag_line" ]; then pass "a GPU image is tagged only after it started"
else fail "a GPU image is tagged only after it started"; fi
check "the GPU tag is checked to be the started digest" grep -qF '[ "$got" = "$DIGEST" ]' <<<"$gpu_job"
check "the GPU image says this build" grep -qF '[ "$printed" = "$VERSION+$GITHUB_SHA" ]' <<<"$gpu_job"
check "the GPU image's AI host passes its self-test on the CPU" grep -qF '*"on device cpu"*' <<<"$gpu_job"
check "the GPU image says its own variant" grep -qF '[ "$kind" = "$VARIANT" ]' <<<"$gpu_job"
start_line="$(line_of 'name: Start the GPU image once')"; hand_line="$(line_of 'name: Hand the digest on')"
if [ -n "$start_line" ] && [ -n "$hand_line" ] && [ "$start_line" -lt "$hand_line" ]; then pass "a GPU digest is handed on only after its image started"
else fail "a GPU digest is handed on only after its image started"; fi
check "the GPU digests are read whatever the legs did" grep -qF "if: \${{ !cancelled() && needs.image.result == 'success' }}" <<<"$digests_job"
check "the GPU digests follow the legs" grep -qx '    needs: \[image, gpu-image\]' <<<"$digests_job"
check "a GPU digest that is not sha256 fails the digests job" grep -qF '^sha256:[0-9a-f]{64}$' <<<"$digests_job"
for v in openvino cuda; do
  up="$(tr '[:lower:]' '[:upper:]' <<<"$v")"
  check "the digests job hands the $v digest on" grep -qxF "      ${v}_digest: \${{ steps.read.outputs.${v}_digest }}" <<<"$digests_job"
  check "the sign job signs the $v digest when it passed" grep -qF "refs+=(\"\$IMAGE@\$${up}_DIGEST\")" <<<"$sign_job"
  for j in sign release-assets promote; do
    check "the $j job takes the $v digest from gpu-digests" grep -qxF "      ${up}_DIGEST: \${{ needs.gpu-digests.outputs.${v}_digest }}" <<<"$(job "$j")"
  done
  check "release.json names the $v digest, or none" grep -qF -- "--$v-digest \"\${${up}_DIGEST:-none}\"" <<<"$(job release-assets)"
done
if grep -qE 'openvino|cuda' <<<"$image_job"; then fail "the plain image job builds no GPU image"; else pass "the plain image job builds no GPU image"; fi
promote_job="$(job promote)"
if [ -n "$promote_job" ]; then pass "there is a promote job"; else fail "there is a promote job"; fi
check "the moving tags wait for the release job, the signature and the GPU digests" grep -qx '    needs: \[image, release, sign, gpu-digests\]' <<<"$promote_job"
promote_if="$(grep -m1 '^    if:' <<<"$promote_job")"
# Once public, latest never names an unsigned digest: a skipped signature is fine only while the repository is private.
check "the moving tags need the signature, or a private repository" \
  grep -qF "(needs.sign.result == 'success' || (needs.sign.result == 'skipped' && github.event.repository.private == true))" <<<"$promote_if"
# Two version tags never race: one promote at a time, none cancelled, and no moving tag goes back to an older version.
check "one promote at a time" grep -qx '      group: publish-promote' <<<"$promote_job"
check "a waiting promote is never cancelled" grep -qx '      cancel-in-progress: false' <<<"$promote_job"
check "the promote job checks out the comparison script" grep -qE 'uses: actions/checkout@[0-9a-f]{40}' <<<"$promote_job"
check "the moving tags need the release checks passed" grep -qF "needs.release.result == 'success'" <<<"$promote_if"
check "the moving tags move on a version tag only" grep -qF "startsWith(github.ref, 'refs/tags/v')" <<<"$promote_if"
check "the moving tags never move in a fork" grep -qF 'github.event.repository.fork == false' <<<"$promote_if"
promote_perms="$(awk '/^    permissions:$/ { on = 1; next } on && /^      [a-z-]+: / { sub(/^ +/, ""); print; next } on { exit }' <<<"$promote_job")"
if [ "$(sort <<<"$promote_perms" | tr '\n' ' ')" = "contents: read packages: write " ]; then pass "the promote job may write packages, nothing else"
else fail "the promote job may write packages, nothing else" "$(tr '\n' ' ' <<<"$promote_perms")"; fi
check "the tags reach the shell through env" grep -qxF '      TAGS: ${{ needs.image.outputs.tags }}' <<<"$promote_job"
check "the version reaches the promote shell through env" grep -qxF '      VERSION: ${{ needs.image.outputs.version }}' <<<"$promote_job"
# What the moves do (never back to an older version, every digest checked first, the GPU tags to their own digests, safe to
# run again) is tested on the script itself, in deploy/release/promote-tags.test.sh.
check "the moving tags are moved by the tested script" grep -qxF '        run: bash deploy/release/promote-tags.sh' <<<"$promote_job"
check "the promote job reads the plain digest" grep -qxF '      DIGEST: ${{ needs.image.outputs.digest }}' <<<"$promote_job"
inline="$(grep -F '${{' <<<"$promote_job" | grep -vE '^ +[A-Z_]+: \$\{\{ [^}]+ \}\}$' | grep -vE '^    if: ' \
  | grep -vE '^ +(username|password): \$\{\{ (github\.actor|secrets\.GITHUB_TOKEN) \}\}$' || true)"
if [ -z "$inline" ]; then pass "the promote job's expressions reach the shell through env"; else fail "the promote job's expressions reach the shell through env" "$inline"; fi

# "Re-run failed jobs" does not run the jobs that passed again: what they handed on must still be there days later.
if grep -qE '^ +retention-days: [1-6]$' <<<"$code"; then fail "what a job hands on is kept for a re-run days later"
else pass "what a job hands on is kept for a re-run days later"; fi

# Release notes grouped by label, chores left out.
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
