#!/usr/bin/env bash
set -u
export DOTNET_ROOT=/opt/homebrew/Cellar/dotnet/10.0.302/libexec
SCRATCH=/Users/jonathanbaldie/.fleet/events/scratch/9e932f11915a5ee3430177c9f68ebaaa68e369bc82fb43635958c4ba7b0ee47f/et.9VTCBV
DLL=/Users/jonathanbaldie/Code-2/github.com/quality-gates/messfsharp/src/MessFSharp/bin/Release/net10.0/messfsharp.dll
cd "$SCRATCH/case" || exit 1
run() {
  echo "### $*"
  dotnet "$DLL" "$@" >"$SCRATCH/logs/last.out" 2>"$SCRATCH/logs/last.err"
  echo "exit=$?"
  echo "--stdout--"; cat "$SCRATCH/logs/last.out"
  echo "--stderr--"; cat "$SCRATCH/logs/last.err"
  echo
}
mkdir -p clean dirty nested/Tests "space dir" help
printf 'module Clean\nlet add x y = x + y\n' > clean/Clean.fs
printf 'module Messy\nlet mutable counter = 0\nlet extraordinaryLongVariableName = 1\nlet f x =\n    counter <- counter + 1\n    x\n' > dirty/Messy.fs
printf 'module Broken\nlet x = \n' > dirty/Broken.fs
printf 'let mutable scriptCounter = 0\nscriptCounter <- 1\n' > dirty/script.fsx
printf 'namespace Dirty\ntype IFoo =\n    abstract Member: x:int -> int\n' > dirty/iface.fsi
printf 'module Ignored\nlet mutable ignoredCounter = 0\n' > nested/Tests/Ignored.fs
printf 'module Kept\nlet mutable keptCounter = 0\n' > nested/Kept.fs
printf 'module Spaced\nlet mutable spacedCounter = 0\n' > "space dir/Spaced.fs"
printf '[<System.Diagnostics.CodeAnalysis.SuppressMessage("messfsharp", "GlobalVariable")>]\nmodule Suppressed\nlet mutable suppressedCounter = 0\n' > suppressed.fs
printf '<?xml version="1.0" encoding="utf-8"?>\n<ruleset name="custom">\n  <rule ref="LongVariable" max="8" />\n</ruleset>\n' > custom.xml

run --help
run --version
run clean text fsharp
run dirty text fsharp
run dirty json fsharp
run dirty sarif fsharp
run dirty github fsharp
run dirty gitlab fsharp
run dirty checkstyle fsharp
run dirty xml fsharp
run dirty html fsharp
run dirty ansi fsharp
run nested text fsharp
run nested text fsharp --ignore-tests
run "space dir" sarif fsharp
run "space dir" github fsharp
run "space dir" json fsharp
run dirty text custom.xml
run dirty text FSHARP
run dirty text fsharp --only GlobalVariable
run dirty text fsharp --only globalvariable
run dirty text fsharp --disable GlobalVariable
run dirty text fsharp --disable NoSuchRule
run dirty text fsharp --only NoSuchRule
run dirty text fsharp --minimumpriority 1
run dirty text fsharp --maximumpriority 5
run dirty text fsharp --minimumpriority 5
run suppressed text fsharp
run suppressed text fsharp --strict
run dirty text unknownruleset
run dirty bogusformat fsharp
run missingpath text fsharp
run clean text fsharp --reportfile reports/out.txt
ls -R reports 2>&1; cat reports/out.txt 2>&1
run clean text fsharp --suffixes .txt
run dirty text fsharp --suffixes .fsx
run dirty text fsharp --exclude Broken
run dirty text fsharp --basedir /nonexistent-base
run dirty text fsharp --basedir .
run "dirty/Messy.fs,dirty/script.fsx" text fsharp
run "dirty/Messy.fs,dirty/Messy.fs" text fsharp
run dirty text fsharp extra1 extra2
run --unknownopt dirty text fsharp
run dirty text
run
run help text fsharp
cp clean/Clean.fs help/Clean.fs
run help text fsharp
run dirty text fsharp --reportfile=reports/eq.txt
cat reports/eq.txt 2>&1 | head -20
run dirty text fsharp --minimumpriority=3
run dirty text fsharp --only
run dirty text fsharp --only=
run dirty text fsharp --exclude ''
run clean text fsharp --ignore-errors-on-exit
run dirty text fsharp --ignore-violations-on-exit
run dirty/Broken.fs text fsharp --ignore-errors-on-exit
run dirty/Broken.fs text fsharp --ignore-errors-on-exit --ignore-violations-on-exit
run clean text fsharp --color
echo "### color od"
dotnet "$DLL" dirty text fsharp --color 2>/dev/null | od -c | head -5
echo "### ansi od"
dotnet "$DLL" dirty ansi fsharp 2>/dev/null | od -c | head -5
echo "### text no-color od (piped)"
dotnet "$DLL" dirty text fsharp 2>/dev/null | od -c | head -5
