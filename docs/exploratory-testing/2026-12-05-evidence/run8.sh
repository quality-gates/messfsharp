#!/usr/bin/env bash
set -u
export DOTNET_ROOT=/opt/homebrew/Cellar/dotnet/10.0.302/libexec
SCRATCH=/Users/jonathanbaldie/.fleet/events/scratch/9e932f11915a5ee3430177c9f68ebaaa68e369bc82fb43635958c4ba7b0ee47f/et.9VTCBV
DLL=/Users/jonathanbaldie/Code-2/github.com/quality-gates/messfsharp/src/MessFSharp/bin/Release/net10.0/messfsharp.dll
cd "$SCRATCH/case8" || exit 1
run() {
  echo "### $*"
  dotnet "$DLL" "$@" >"$SCRATCH/logs/last.out" 2>"$SCRATCH/logs/last.err"
  echo "exit=$?"
  echo "--stdout--"; cat "$SCRATCH/logs/last.out"
  echo "--stderr--"; cat "$SCRATCH/logs/last.err"
  echo
}
mkdir -p src
cat > src/DU.fs <<'EOF'
module Beta

type Colour =
    | Red
    | Green of int
    | Blue of string * int

let colourName c =
    match c with
    | Red -> "red"
    | Green n -> $"green {n}"
    | Blue (s, n) -> $"{s} {n}"
EOF
cat > src/DU2.fs <<'EOF'
module Beta2

type Colour =
    | Red
    | Green of int

let makeGreen () = Green 42
let isGreen c = match c with Green _ -> true | _ -> false
EOF
cat > src/Opt.fs <<'EOF'
module Opt

let describe opt =
    match opt with
    | Some x -> x
    | None -> 0
EOF
cat > src/List.fs <<'EOF'
module Lists

let f xs =
    xs
    |> List.map (fun x -> x + 1)
    |> List.filter (fun x -> x > 0)
EOF
run src/DU.fs text explicitness
run src/DU2.fs text explicitness
run src/Opt.fs text explicitness
run src/List.fs text explicitness
