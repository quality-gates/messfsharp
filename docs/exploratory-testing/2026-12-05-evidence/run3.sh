#!/usr/bin/env bash
set -u
export DOTNET_ROOT=/opt/homebrew/Cellar/dotnet/10.0.302/libexec
SCRATCH=/Users/jonathanbaldie/.fleet/events/scratch/9e932f11915a5ee3430177c9f68ebaaa68e369bc82fb43635958c4ba7b0ee47f/et.9VTCBV
DLL=/Users/jonathanbaldie/Code-2/github.com/quality-gates/messfsharp/src/MessFSharp/bin/Release/net10.0/messfsharp.dll
cd "$SCRATCH/case3" || exit 1
run() {
  echo "### $*"
  dotnet "$DLL" "$@" >"$SCRATCH/logs/last.out" 2>"$SCRATCH/logs/last.err"
  echo "exit=$?"
  echo "--stdout--"; cat "$SCRATCH/logs/last.out"
  echo "--stderr--"; cat "$SCRATCH/logs/last.err"
  echo
}
mkdir -p dirty emptydir crlf bom symlinkdir
printf 'module Messy\nlet mutable counter = 0\nlet extraordinaryLongVariableName = 1\nlet f x =\n    counter <- counter + 1\n    x\n' > dirty/Messy.fs
printf 'module Clean\nlet add x y = x + y\n' > dirty/Clean.fs
printf '' > emptydir/Empty.fs
printf 'module CrLf\r\nlet mutable cCounter = 0\r\nlet bump () = cCounter <- cCounter + 1\r\n' > crlf/CrLf.fs
printf '\xef\xbb\xbfmodule Bom\nlet mutable bCounter = 0\nlet bump () = bCounter <- bCounter + 1\n' > bom/Bom.fs
ln -sfn "$SCRATCH/case3/dirty/Messy.fs" symlinkdir/Link.fs
ln -sfn "$SCRATCH/case3/dirty" symlinkdir/DirLink
ln -sfn .. symlinkdir/loop
printf 'module Unreadable\nlet mutable uCounter = 0\nlet bump () = uCounter <- uCounter + 1\n' > dirty/Unreadable.fs
chmod 000 dirty/Unreadable.fs

for fmt in text json xml html github gitlab checkstyle sarif ansi; do
  run missingpath "$fmt" fsharp
  run dirty "$fmt" unknownruleset
  run dirty "$fmt" bad.xml
done
printf 'not xml' > bad.xml
for fmt in text json sarif github; do
  run dirty "$fmt" bad.xml
done

run cleanref text fsharp --reportfile reportsdir --ignore-errors-on-exit
run dirty text fsharp --reportfile reportsdir --ignore-errors-on-exit
run dirty text fsharp --reportfile reportsdir --ignore-violations-on-exit
run dirty text unknownruleset --ignore-errors-on-exit
run dirty json unknownruleset --ignore-errors-on-exit
run dirty text fsharp --reportfile a.txt --reportfile b.txt
ls -l a.txt b.txt 2>&1
run dirty text fsharp --basedir dirty --basedir .
run dirty text fsharp --suffixes .fsx --suffixes .fs
run dirty text fsharp --only GlobalVariable --only LongVariable
run dirty text fsharp --disable GlobalVariable --disable LongVariable
run dirty text fsharp --exclude Messy --exclude Clean
run dirty text fsharp --minimumpriority 1 --minimumpriority 5
run emptydir text fsharp
run crlf text fsharp
run bom text fsharp
run symlinkdir text fsharp
run symlinkdir/Link.fs text fsharp
run "dirty/./Messy.fs" text fsharp
run "dirty/../dirty/Messy.fs" text fsharp
run "dirty/Messy.fs,./dirty/Messy.fs,dirty/../dirty/Messy.fs" text fsharp
run dirty/Unreadable.fs text fsharp
run dirty text fsharp
chmod 644 dirty/Unreadable.fs
run "" text fsharp
run dirty text ""
run dirty "" fsharp
run dirty text "fsharp, codesize"
run dirty text " fsharp "
run dirty text fsharp --only "GlobalVariable, LongVariable"
run dirty text fsharp --only "GlobalVariable,LongVariable"
mkdir -p upper && printf 'module Upper\nlet mutable uCounter = 0\nlet bump () = uCounter <- uCounter + 1\n' > upper/Upper.FS
run upper text fsharp
run upper text fsharp --suffixes .fs
# reportfile inside scanned dir with source suffix, run twice
run dirty text fsharp --reportfile dirty/report.fs
run dirty text fsharp --reportfile dirty/report.fs
cat dirty/report.fs 2>&1 | head
rm -f dirty/report.fs
chmod 644 dirty/Unreadable.fs
