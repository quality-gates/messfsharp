#!/usr/bin/env bash
set -u
export DOTNET_ROOT=/opt/homebrew/Cellar/dotnet/10.0.302/libexec
SCRATCH=/Users/jonathanbaldie/.fleet/events/scratch/9e932f11915a5ee3430177c9f68ebaaa68e369bc82fb43635958c4ba7b0ee47f/et.9VTCBV
DLL=/Users/jonathanbaldie/Code-2/github.com/quality-gates/messfsharp/src/MessFSharp/bin/Release/net10.0/messfsharp.dll
ROOT="$SCRATCH/replay2-case"
rm -rf "$ROOT"; mkdir -p "$ROOT/src"
cat > "$ROOT/src/P1.fs" <<'EOF'
module P1
type Colour = Red | Green of int
let isGreen c = match c with Green _ -> true | _ -> false
EOF
cat > "$ROOT/src/P3.fs" <<'EOF'
module P3
type Colour = Red | Green of int
let make () = Green 42
EOF
cat > "$ROOT/src/P5.fs" <<'EOF'
module P5
let describe opt = match opt with Some x -> x | None -> 0
EOF
cd "$ROOT" || exit 1
for i in 1 2; do
  echo "=== replay $i pattern ==="
  dotnet "$DLL" src/P1.fs text explicitness; echo "exit=$?"
  echo "=== replay $i construction ==="
  dotnet "$DLL" src/P3.fs text explicitness; echo "exit=$?"
  echo "=== replay $i stdlib pattern ==="
  dotnet "$DLL" src/P5.fs text explicitness; echo "exit=$?"
done
