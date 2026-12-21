#!/usr/bin/env bash
# Mutation harness for the W3 engine limits (t_6da02fdb).
#
# The audit (t_8dd1cec9 item 3) showed the limits were exercised but NOT pinned: moving
# MaxConcurrentContinuous 3->2, ContinuousTimeoutMs 600->60000, DedupeMs 8->7 or StartsPerSecond
# 40->39 left the whole suite green, so the shipped numbers could not be falsified. This script
# proves each new test fails under its one-line mutation, then restores the source.
#
# Usage: scripts/verify-limit-mutations.sh [outfile]
set -u

cd "$(dirname "$0")/.." || exit 2
export PATH="$HOME/.dotnet:$PATH"
export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1

OUT="${1:-/tmp/limit-mutations.txt}"
ENGINE=src/EdMoza.Weapons/WeaponEngine.cs
PLAN=src/EdMoza.Weapons/VoicePlan.cs
FILTER='FullyQualifiedName~WeaponEngineLimitsTests|FullyQualifiedName~VoicePlanUnmappedTests'
BACKUP_DIR="$(mktemp -d)"
cp "$ENGINE" "$BACKUP_DIR/engine.cs"
cp "$PLAN" "$BACKUP_DIR/plan.cs"
restore() { cp "$BACKUP_DIR/engine.cs" "$ENGINE"; cp "$BACKUP_DIR/plan.cs" "$PLAN"; }
trap restore EXIT

: > "$OUT"
echo "limit mutations: $(date -u +%FT%TZ)" >> "$OUT"

mutate() {   # mutate <label> <file> <literal from> <literal to>
    local label="$1" file="$2" from="$3" to="$4"
    restore
    if ! grep -qF "$from" "$file"; then
        echo "SKIP  $label (pattern not found: $from)" | tee -a "$OUT"
        return
    fi
    sed -i "s|$from|$to|" "$file"
    if ! grep -qF "$to" "$file"; then
        echo "INVALID $label (sed did not apply; use a pattern with no regex metacharacters)" | tee -a "$OUT"
        return
    fi
    local log
    log=$(mktemp)
    dotnet test src/EdMoza.Weapons.Tests/EdMoza.Weapons.Tests.csproj \
        -c Release -p:SatelliteResourceLanguages=en --filter "$FILTER" > "$log" 2>&1
    local summary failed
    summary=$(grep -E "^(Passed!|Failed!)" "$log" | tail -1)
    failed=$(grep -E "\[FAIL\]" "$log" | sed 's/ *\[FAIL\]//' | sort -u | tr '\n' ' ')
    echo "$label => ${summary:-BUILD FAILED}" >> "$OUT"
    [ -n "$failed" ] && echo "        failing: ${failed% }" >> "$OUT"
    echo "$label => ${summary:-BUILD FAILED}"
    rm -f "$log"
}

mutate "MaxConcurrentContinuous 3->2"   "$ENGINE" "MaxConcurrentContinuous { get; init; } = 3;"  "MaxConcurrentContinuous { get; init; } = 2;"
mutate "MaxConcurrentContinuous 3->4"   "$ENGINE" "MaxConcurrentContinuous { get; init; } = 3;"  "MaxConcurrentContinuous { get; init; } = 4;"
mutate "ContinuousTimeoutMs 600->60000" "$ENGINE" "ContinuousTimeoutMs { get; init; } = 600;"    "ContinuousTimeoutMs { get; init; } = 60000;"
mutate "ContinuousTimeoutMs 600->500"   "$ENGINE" "ContinuousTimeoutMs { get; init; } = 600;"    "ContinuousTimeoutMs { get; init; } = 500;"
mutate "DedupeMs 8->7"                  "$ENGINE" "DedupeMs { get; init; } = 8;"                "DedupeMs { get; init; } = 7;"
mutate "DedupeMs 8->9"                  "$ENGINE" "DedupeMs { get; init; } = 8;"                "DedupeMs { get; init; } = 9;"
mutate "StartsPerSecond 40->39"         "$ENGINE" "StartsPerSecond { get; init; } = 40;"         "StartsPerSecond { get; init; } = 39;"
mutate "StartsPerSecond 40->20"         "$ENGINE" "StartsPerSecond { get; init; } = 40;"         "StartsPerSecond { get; init; } = 20;"
mutate "repeater recipe removed"        "$PLAN"   '"repeater"] = new(4, 40'     '"repeater_off"] = new(4, 40'
mutate "unknown family plans a guess"   "$PLAN"   'if (!Recipes.TryGetValue(hit.Family, out var r)) return null;' \
        'if (!Recipes.TryGetValue(hit.Family, out var r)) r = new Recipe(15, 120, "impulse", 0, "guess");'

restore
echo "restored; see $OUT"
