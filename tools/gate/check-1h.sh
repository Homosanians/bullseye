#!/usr/bin/env bash
# The Phase 1h gate's dry check (1h Task 17): every gate line that needs no real camera, run on this machine against the fake face family
# (Bullseye.Ai.Testing's FakeFaceFamily: the real face pipeline over a fake detector, embedder and body re-ID model, no real face) and the
# control host's stores, and a PASS or FAIL per line. The unit tests are built once, then each of a line's tests runs on its own with
# --no-build; a line fails when any of its names matches no test, so a renamed test cannot pass a line silently.
#
#   1  An enrolled person is named on the eye-level camera, with the method and the confidence shown
#   2  On a 2 or 4 MP camera the middle tier names or suggests, with its method shown
#   3  A newly adopted camera takes face recognition from the global setting: off unless faces is on for all cameras
#   4  Deleting a person removes all their data, and the audit log shows it
#   5  Memory and CPU per feature recorded: PASS once faces.json's budget says measured: true, else OWNER (tools/gate/measure-1h.sh day on
#      the owner's server gives budget.json)
#
# Lines 1 and 2 on the owner's real cameras, and the rest of the gate, are the owner's: docs/src/content/docs/development/measuring-faces.md.
# It reads and writes nothing outside the build's own output, and talks to no server.
#
# usage: tools/gate/check-1h.sh [--no-build]
# environment:
#   BULLSEYE_FACES_MANIFEST  the faces manifest to read the budget from (default src/Bullseye.Control.Host/Modules/manifests/faces.json)
set -euo pipefail

me=check-1h
build=1
while [ $# -gt 0 ]; do
  case "$1" in
    --no-build) build=0; shift ;;
    *) sed -n '2,/^set -euo/p' "$0" | sed '$d' >&2; exit 2 ;;
  esac
done
here="$(cd "$(dirname "$0")" && pwd)"
root="$(git -C "$here" rev-parse --show-toplevel 2>/dev/null || (cd "$here/../.." && pwd))"
project="$root/tests/Bullseye.Tests.Unit/Bullseye.Tests.Unit.csproj"
manifest="${BULLSEYE_FACES_MANIFEST:-$root/src/Bullseye.Control.Host/Modules/manifests/faces.json}"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

lines=(
  "An enrolled person is named on the eye-level camera, with the method and the confidence shown"
  "On a 2 or 4 MP camera the middle tier names or suggests, with its method shown"
  "A newly adopted camera takes face recognition from the global setting: off unless faces is on for all cameras"
  "Deleting a person removes all their data, and the audit log shows it"
)
# Each line's tests, space-separated: each runs on its own (FullyQualifiedName~<test>), and every one must match a test and pass.
tests=(
  "FaceIngestTests.An_enrolled_person_above_threshold_is_named_with_method_face
   FaceIngestTests.Once_calibrated_a_strong_match_is_called_high_and_a_near_one_likely
   FaceIngestTests.Each_outcome_writes_what_the_face_conditions_read
   FaceMatchingTests.An_enrolled_person_above_threshold_is_named_with_method_face
   FaceFamilyTests"
  "FaceMiddleTierJobTests
   FaceMatchingTests.The_middle_tier_method_needs_two_large_crops_body_linked_in_one_job
   FaceMatchingTests.A_middle_tier_near_miss_is_a_suggestion
   FaceIngestTests.A_middle_tier_near_miss_is_a_suggestion_and_never_an_alert"
  "ModuleManifestTests.A_newly_adopted_camera_takes_face_recognition_from_the_global_setting_when_off
   ModuleManifestTests.A_newly_adopted_camera_takes_face_recognition_from_the_global_setting_when_on"
  "IdentityDeletionEndToEndTests FacePeopleDeletionTests"
)
hows=(
  "FaceIngestTests (named, method face, confidence and word), FaceMatchingTests, FaceFamilyTests (the fake family's crops)"
  "FaceMiddleTierJobTests (the fake family with body re-ID), FaceMatchingTests and FaceIngestTests (crops + body names, a near miss suggests and never alerts)"
  "ModuleManifestTests: a camera with no layer of its own resolves from the global setting, off and on"
  "IdentityDeletionEndToEndTests (enrolled, named, pushed, deleted: nothing left but the audit), FacePeopleDeletionTests"
)

if [ "$build" = 1 ]; then
  echo "$me: building the unit tests" >&2
  if ! dotnet build "$project" --nologo -v q >"$work/build.log" 2>&1; then
    tail -n 30 "$work/build.log" >&2
    echo "$me: the build failed: no gate line was checked" >&2
    exit 2
  fi
fi

echo "| # | gate line | dry check | how |"
echo "| --- | --- | --- | --- |"
failed=0
for i in "${!lines[@]}"; do
  result=PASS how="${hows[$i]}"
  for test in ${tests[$i]}; do
    log="$work/line$i.log"
    code=0
    dotnet test "$project" --no-build --nologo -v q --filter "FullyQualifiedName~$test" >"$log" 2>&1 || code=$?
    if [ "$code" = 0 ] && grep -qE 'Passed: +[1-9]' "$log"; then continue
    elif [ "$code" = 0 ]; then result=FAIL how="no test matched $test: ${hows[$i]}"
    else result=FAIL how="$test failed: $(grep -m 1 -E 'Failed!|error' "$log" || echo "dotnet test exited $code")"
    fi
    failed=1
    break
  done
  echo "| $((i + 1)) | ${lines[$i]} | $result | $how |"
done

if grep -qE '"measured"[[:space:]]*:[[:space:]]*true' "$manifest" 2>/dev/null; then
  echo "| 5 | Memory and CPU per feature recorded | PASS | faces.json's budget says measured: true |"
else
  echo "| 5 | Memory and CPU per feature recorded | OWNER | needs the owner's run: tools/gate/measure-1h.sh day, then budget.json into faces.json |"
fi
exit "$failed"
