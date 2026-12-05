#!/usr/bin/env bash
set -u
export DOTNET_ROOT=/opt/homebrew/Cellar/dotnet/10.0.302/libexec
SCRATCH=/Users/jonathanbaldie/.fleet/events/scratch/9e932f11915a5ee3430177c9f68ebaaa68e369bc82fb43635958c4ba7b0ee47f/et.9VTCBV
DLL=/Users/jonathanbaldie/Code-2/github.com/quality-gates/messfsharp/src/MessFSharp/bin/Release/net10.0/messfsharp.dll
ROOT="$SCRATCH/replay-case"
rm -rf "$ROOT"; mkdir -p "$ROOT/src"
cat > "$ROOT/src/Min.fs" <<'EOF'
module Min

type Service() =
    let helper x = x + 1
    member this.Run() = helper 1
EOF
cd "$ROOT" || exit 1
for i in 1 2; do
  echo "=== replay $i ==="
  dotnet "$DLL" src text fsharp; echo "exit=$?"
  dotnet "$DLL" src/Min.fs text fsharp --only UnusedLocalVariable,UnusedPrivateField,UnusedPrivateMethod; echo "exit=$?"
done
cat > "$ROOT/src/C.fs" <<'EOF'
module Gamma

type Service() =
    let mutable state = 0
    let helper x = x + state
    member this.Run() = helper 1
    member this.State = state
    member this.Increment() = state <- state + 1
EOF
echo "=== LCOM case ==="
dotnet "$DLL" src/C.fs text fsharp --only LackOfCohesionOfMethods,UnusedLocalVariable; echo "exit=$?"
