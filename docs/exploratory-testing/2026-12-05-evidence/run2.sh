#!/usr/bin/env bash
set -u
export DOTNET_ROOT=/opt/homebrew/Cellar/dotnet/10.0.302/libexec
SCRATCH=/Users/jonathanbaldie/.fleet/events/scratch/9e932f11915a5ee3430177c9f68ebaaa68e369bc82fb43635958c4ba7b0ee47f/et.9VTCBV
DLL=/Users/jonathanbaldie/Code-2/github.com/quality-gates/messfsharp/src/MessFSharp/bin/Release/net10.0/messfsharp.dll
cd "$SCRATCH/case2" || exit 1
run() {
  echo "### $*"
  dotnet "$DLL" "$@" >"$SCRATCH/logs/last.out" 2>"$SCRATCH/logs/last.err"
  echo "exit=$?"
  echo "--stdout--"; cat "$SCRATCH/logs/last.out"
  echo "--stderr--"; cat "$SCRATCH/logs/last.err"
  echo
}
mkdir -p dirty nested/Tests "space dir" "hash#dir" "amp&dir" empty bin obj .git node_modules "comma,dir"
printf 'module Messy\nlet mutable counter = 0\nlet extraordinaryLongVariableName = 1\nlet f x =\n    counter <- counter + 1\n    x\n' > dirty/Messy.fs
printf 'module Kept\nlet mutable keptCounter = 0\nlet bump () = keptCounter <- keptCounter + 1\n' > nested/Kept.fs
printf 'module Ignored\nlet mutable ignoredCounter = 0\nlet bump () = ignoredCounter <- ignoredCounter + 1\n' > nested/Tests/Ignored.fs
printf 'module Ignored\nlet mutable ignoredCounter = 0\nlet bump () = ignoredCounter <- ignoredCounter + 1\n' > nested/Tests/Ignored2.fsx
printf 'module Spaced\nlet mutable spacedCounter = 0\nlet bump () = spacedCounter <- spacedCounter + 1\n' > "space dir/Spaced.fs"
printf 'module Hashed\nlet mutable hashedCounter = 0\nlet bump () = hashedCounter <- hashedCounter + 1\n' > "hash#dir/Hashed.fs"
printf 'module Amped\nlet mutable ampCounter = 0\nlet bump () = ampCounter <- ampCounter + 1\n' > "amp&dir/Amped.fs"
printf 'module Comma\nlet mutable commaCounter = 0\nlet bump () = commaCounter <- commaCounter + 1\n' > "comma,dir/Comma.fs"
printf 'module Binned\nlet mutable binCounter = 0\nlet bump () = binCounter <- binCounter + 1\n' > bin/Binned.fs
printf 'module Obj\nlet mutable objCounter = 0\nlet bump () = objCounter <- objCounter + 1\n' > obj/Obj.fs
printf 'module Gitd\nlet mutable gitCounter = 0\nlet bump () = gitCounter <- gitCounter + 1\n' > .git/Gitd.fs
printf 'module Node\nlet mutable nodeCounter = 0\nlet bump () = nodeCounter <- nodeCounter + 1\n' > node_modules/Node.fs
printf '[<System.Diagnostics.CodeAnalysis.SuppressMessage("messfsharp", "GlobalVariable")>]\nmodule Suppressed\nlet mutable suppressedCounter = 0\nlet bump () = suppressedCounter <- suppressedCounter + 1\n' > suppressed.fs
printf '<?xml version="1.0" encoding="utf-8"?>\n<ruleset name="custom">\n  <rule ref="LongVariable">\n    <properties><property name="maximum" value="8" /></properties>\n  </rule>\n</ruleset>\n' > custom.xml
printf '<?xml version="1.0" encoding="utf-8"?>\n<ruleset name="custom40">\n  <rule ref="LongVariable">\n    <properties><property name="maximum" value="40" /></properties>\n  </rule>\n</ruleset>\n' > custom40.xml
printf 'not xml at all' > bad.xml
printf '<?xml version="1.0"?>\n<ruleset name="x"><rule ref="NoSuchRuleXYZ" /></ruleset>\n' > unknownrule.xml
printf 'module Plain\nlet mutable pCounter = 0\nlet bump () = pCounter <- pCounter + 1\n' > plain.txt

run dirty text custom.xml
run dirty text custom40.xml
run dirty text bad.xml
run dirty text unknownrule.xml
run dirty text unknownrule.xml --verbose
run dirty text fsharp --verbose
run nested text fsharp
run nested text fsharp --ignore-tests
run nested/Tests/Ignored.fs text fsharp --ignore-tests
run nested/Tests text fsharp --ignore-tests
run "space dir" sarif fsharp
run "space dir" github fsharp
run "space dir" json fsharp
run "space dir" xml fsharp
run "space dir" html fsharp
run "hash#dir" sarif fsharp
run "hash#dir" github fsharp
run "hash#dir" json fsharp
run "amp&dir" xml fsharp
run "amp&dir" html fsharp
run "amp&dir" checkstyle fsharp
run "comma,dir" text fsharp
run "comma,dir/Comma.fs" text fsharp
run . text fsharp
run bin text fsharp
run bin/Binned.fs text fsharp
run empty text fsharp
run empty json fsharp
run plain.txt text fsharp
run plain.txt text fsharp --suffixes .txt
run dirty TEXT fsharp
run dirty Json fsharp
run dirty text fsharp,opinionated
run dirty text opinionated,fsharp
run dirty text fsharp,fsharp
run dirty text fsharp --only GlobalVariable --disable GlobalVariable
run dirty text fsharp --disable GlobalVariable --only GlobalVariable
run --ignore-tests nested text fsharp
run dirty --ignore-tests text fsharp
run --verbose dirty text fsharp
run dirty text fsharp --reportfile reports2/out.json
cat reports2/out.json 2>&1 | head -5
run dirty text fsharp --reportfile reports2
run dirty text fsharp --reportfile /nonexistent-root-xyz/out.txt
run dirty text unknownrule.xml --reportfile reports2/ruleset-err.txt
cat reports2/ruleset-err.txt 2>&1
run missingpath text fsharp --reportfile reports2/missing.txt
cat reports2/missing.txt 2>&1
run dirty text fsharp --suffixes fs
run dirty text fsharp --suffixes FS
run dirty text fsharp --suffixes .FS
run dirty text fsharp --suffixes '.fs, .fsx'
run dirty text fsharp --exclude messy
run dirty text fsharp --exclude MESSY
run dirty text fsharp --exclude dirty
run dirty text fsharp --basedir dirty
run dirty text fsharp --basedir dirty/
run dirty text fsharp --basedir ./dirty
run dirty text fsharp --basedir ../case2/dirty
run suppressed.fs text fsharp
run suppressed.fs text fsharp --strict
run dirty text fsharp -- --ignore-tests
run -- dirty text fsharp
run dirty text fsharp -v
run dirty text fsharp --minimumpriority 0
run dirty text fsharp --minimumpriority 6
run dirty text fsharp --minimumpriority abc
run dirty text fsharp --minimumpriority 3.5
run dirty text fsharp --minimumpriority -1
