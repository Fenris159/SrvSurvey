#!/usr/bin/env bash
set -euo pipefail

source_dir=$(realpath "$1")
output=$(realpath -m "$2")
bridge=$(realpath "$(dirname "$0")")
work=$(mktemp -d)
# A failed step can leave a compiler running, so let it finish before removing its files.
trap 'wait; rm -rf "$work"' EXIT
cd "$work"

# Node and esbuild quote source lines when they fail, and release logs are public.
quiet() {
    "$@" > log 2>&1 && return
    [[ -n ${CI:-} ]] || cat log
    echo "PEGE packaging failed: $1 $2" >&2
    exit 1
}

curl -fsSL --proto '=https' --retry 3 https://bellard.org/quickjs/quickjs-2026-06-04.tar.xz -o quickjs.tar.xz
curl -fsSL --proto '=https' --retry 3 https://registry.npmjs.org/@esbuild/linux-x64/-/linux-x64-0.25.12.tgz -o esbuild.tgz
sha256sum -c <<'SUMS'
b376e839b322978313d929fd20663b11ba58b75df5a46c126dd19ea2fa70ad2a  quickjs.tar.xz
f7efc127658a108dcda9d4210b01804ee8f5d6b3acbd6d63f20aa51d3b50bd5f  esbuild.tgz
SUMS
tar xf quickjs.tar.xz --strip-components=1
tar xf esbuild.tgz package/bin/esbuild
make -j4 qjsc &
compiler=$!
cp "$bridge"/predict.{js,c} "$bridge"/{pack,strip}.mjs .
mkdir dist
cp "$source_dir"/dist/*.js dist/
cp "$source_dir/data/pege-runtime.bin" .
echo '{"type":"module","sideEffects":false}' > package.json
printf '\nexport { normalizedName };\n' >> dist/galaxy-runtime-model.js
cat >> dist/galaxy-runtime-data.js <<'JS'

export {
    Reader, Writer, crc32, readResources, writeResources, readAuxiliaryDensity, writeAuxiliaryDensity,
    readCollection, writeCollection, readInfluenceVolume, writeInfluenceVolume, readNamedRegion, writeNamedRegion,
    readAuthoredSystem, writeAuthoredSystem,
    readPlacementPrefix, writePlacementPrefix, readProceduralNameOverride, writeProceduralNameOverride
};
JS
quiet node pack.mjs
# Both x64 targets can copy little-endian grid rows in bulk.
sed -i -e '/const row = new Uint32Array(length);/,/row\[index\] = reader.u32();/c\        const row = new Uint32Array(reader.raw(length * 4).slice().buffer);' \
       -e '/const row = new Uint16Array(length);/,/row\[index\] = reader.u16();/c\        const row = new Uint16Array(reader.raw(length * 2).slice().buffer);' dist/galaxy-runtime-data.js
quiet node strip.mjs
quiet package/bin/esbuild predict.js --bundle --format=iife --minify --legal-comments=none \
    --mangle-props=. --reserve-props="$(cat reserved.txt)" --outfile=bundle.js --analyze
if grep -qE 'hierarchy|neighbor|stellar-record\.js|-view|-tile|webgpu' log; then
    echo "The bundle must contain only boxel placement and names" >&2
    exit 1
fi
wait $compiler
./qjsc -c -s -N engine -o predict.inc bundle.js

cat > galaxy.S <<'ASM'
#ifdef _WIN32
.section .rdata,"dr"
#else
.section .note.GNU-stack,"",@progbits
.section .rodata
.hidden galaxy_data
#endif
.globl galaxy_data
galaxy_data:
.incbin "galaxy.bin"
ASM

sources=(predict.c galaxy.S quickjs.c dtoa.c libregexp.c libunicode.c cutils.c)
flags=(-shared -O2 -s -fwrapv -D_GNU_SOURCE "-DCONFIG_VERSION=\"$(cat VERSION)\"" "-DGALAXY_SIZE=$(stat -c %s galaxy.bin)")
for rid in linux-x64 win-x64; do
    mkdir -p "$output/$rid"
    cp "$source_dir/LICENSE" "$output/$rid/PEGE-LICENSE"
    cp LICENSE "$output/$rid/QuickJS-LICENSE"
done
gcc "${flags[@]}" -fvisibility=hidden -fPIC "${sources[@]}" -lm -o "$output/linux-x64/libpege.so" &
linux=$!
x86_64-w64-mingw32-gcc "${flags[@]}" -static -D__USE_MINGW_ANSI_STDIO "${sources[@]}" -lwinpthread -o "$output/win-x64/pege.dll"
wait $linux
