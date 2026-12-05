#!/usr/bin/env bash
set -u
export DOTNET_ROOT=/opt/homebrew/Cellar/dotnet/10.0.302/libexec
SCRATCH=/Users/jonathanbaldie/.fleet/events/scratch/9e932f11915a5ee3430177c9f68ebaaa68e369bc82fb43635958c4ba7b0ee47f/et.9VTCBV
DLL=/Users/jonathanbaldie/Code-2/github.com/quality-gates/messfsharp/src/MessFSharp/bin/Release/net10.0/messfsharp.dll
cd "$SCRATCH/case7" || exit 1
run() {
  echo "### $*"
  dotnet "$DLL" "$@" >"$SCRATCH/logs/last.out" 2>"$SCRATCH/logs/last.err"
  echo "exit=$?"
  echo "--stdout--"; cat "$SCRATCH/logs/last.out"
  echo "--stderr--"; cat "$SCRATCH/logs/last.err"
  echo
}
mkdir -p src
cat > src/Min.fs <<'EOF'
module Min

type Service() =
    let helper x = x + 1
    member this.Run() = helper 1
EOF
cat > src/ValueField.fs <<'EOF'
module Val

type Service() =
    let state = 0
    member this.Run() = state + 1
EOF
cat > src/UnusedFn.fs <<'EOF'
module Unused

type Service() =
    let helper x = x + 1
    member this.Run() = 42
EOF
cat > src/After.fs <<'EOF'
module After

type Service() =
    member this.Run() = helper 1
    let helper x = x + 1
EOF
cat > src/ModuleFn.fs <<'EOF'
module Mod

let helper x = x + 1
let runIt () = helper 1
EOF
cat > src/LocalFn.fs <<'EOF'
module Local

let outer () =
    let helper x = x + 1
    helper 1
EOF
for f in Min ValueField UnusedFn After ModuleFn LocalFn; do
  run "src/$f.fs" text fsharp
  run "src/$f.fs" text fsharp --only UnusedLocalVariable,UnusedPrivateField,UnusedPrivateMethod
done
