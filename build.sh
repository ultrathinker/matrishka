#!/usr/bin/env bash
# Build self-contained single-file binaries for all major platforms.
# Output: dist/<rid>/matrishka  (or matrishka.exe on Windows).

set -euo pipefail
cd "$(dirname "$0")"

PROJECT="src/Matrishka.App/Matrishka.App.csproj"
OUT_ROOT="dist"

RIDS=("${@:-linux-x64 linux-arm64 win-x64 osx-x64 osx-arm64}")

rm -rf "$OUT_ROOT"
mkdir -p "$OUT_ROOT"

for rid in $RIDS; do
    echo "==> Publishing $rid"
    out="$OUT_ROOT/$rid"
    dotnet publish "$PROJECT" \
        --configuration Release \
        --runtime "$rid" \
        --self-contained true \
        --output "$out" \
        --verbosity quiet \
        -p:PublishSingleFile=true \
        -p:EnableCompressionInSingleFile=true

    # Trim down to just the binary (debug symbols are embedded)
    find "$out" -maxdepth 1 -type f \
        ! -name 'matrishka' \
        ! -name 'matrishka.exe' \
        -delete

    bin=$(find "$out" -maxdepth 1 -type f \( -name matrishka -o -name matrishka.exe \))
    size=$(stat -c%s "$bin")
    printf "    %s  (%.1f MB)\n" "$bin" "$(echo "scale=1; $size / 1048576" | bc)"
done

echo
echo "Done. Binaries in $OUT_ROOT/"
