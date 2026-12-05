#!/usr/bin/env bash
set -u
export DOTNET_ROOT=/opt/homebrew/Cellar/dotnet/10.0.302/libexec
SCRATCH=/Users/jonathanbaldie/.fleet/events/scratch/9e932f11915a5ee3430177c9f68ebaaa68e369bc82fb43635958c4ba7b0ee47f/et.9VTCBV
DLL=/Users/jonathanbaldie/Code-2/github.com/quality-gates/messfsharp/src/MessFSharp/bin/Release/net10.0/messfsharp.dll
cd "$SCRATCH/case9" || exit 1
run() {
  echo "### $*"
  dotnet "$DLL" "$@" >"$SCRATCH/logs/last.out" 2>"$SCRATCH/logs/last.err"
  echo "exit=$?"
  echo "--stdout--"; cat "$SCRATCH/logs/last.out"
  echo "--stderr--"; cat "$SCRATCH/logs/last.err"
  echo
}
mkdir -p src
cat > src/P1.fs <<'EOF'
module P1
type Colour = Red | Green of int
let isGreen c = match c with Green _ -> true | _ -> false
EOF
cat > src/P2.fs <<'EOF'
module P2
type Colour = Red | Green of int
let isRed c = match c with Red -> true | _ -> false
EOF
cat > src/P3.fs <<'EOF'
module P3
type Colour = Red | Green of int
let make () = Green 42
EOF
cat > src/P4.fs <<'EOF'
module P4
type Colour = Red | Green of int
let get c = match c with Green n -> n | Red -> 0
EOF
cat > src/P5.fs <<'EOF'
module P5
let describe opt = match opt with Some x -> x | None -> 0
EOF
cat > src/P6.fs <<'EOF'
module P6
type Pair = Pair of int * int
let unpair p = match p with Pair (a, b) -> a + b
EOF
for f in P1 P2 P3 P4 P5 P6; do run "src/$f.fs" text explicitness; done
