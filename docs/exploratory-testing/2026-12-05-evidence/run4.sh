#!/usr/bin/env bash
set -u
export DOTNET_ROOT=/opt/homebrew/Cellar/dotnet/10.0.302/libexec
SCRATCH=/Users/jonathanbaldie/.fleet/events/scratch/9e932f11915a5ee3430177c9f68ebaaa68e369bc82fb43635958c4ba7b0ee47f/et.9VTCBV
DLL=/Users/jonathanbaldie/Code-2/github.com/quality-gates/messfsharp/src/MessFSharp/bin/Release/net10.0/messfsharp.dll
cd "$SCRATCH/case4" || exit 1
run() {
  echo "### $*"
  dotnet "$DLL" "$@" >"$SCRATCH/logs/last.out" 2>"$SCRATCH/logs/last.err"
  echo "exit=$?"
  echo "--stdout--"; cat "$SCRATCH/logs/last.out"
  echo "--stderr--"; cat "$SCRATCH/logs/last.err"
  echo
}
mkdir -p src
printf 'namespace Test\ntype IFoo =\n    abstract AnExtremelyLongMemberNameThatExceeds: x:int -> int\n    abstract M: x:int -> int\nval extraordinaryLongFunctionName: x:int -> int\n' > src/Iface.fsi
printf 'let mutable c = 0\nprintfn "hi %%d" c\nc <- 1\nlet x = 1\n' > src/script.fsx
printf 'module M\nlet mutable counter = 0\nlet bump () = counter <- counter + 1\nlet aVeryLongVariableNameHere = 1\nlet f x = if x then 1 else 2\n' > src/M.fs
printf 'module M\n#if DEBUG\nlet mutable counter = 0\nlet bump () = counter <- counter + 1\n#endif\nlet clean = 1\n' > src/Cond.fs
printf 'module M\n\xff\xfe bad bytes\n' > src/BadBytes.fs
printf 'module M\n// only comments\n// more\n' > src/Comments.fs
printf '\xef\xbb\xbf<?xml version="1.0" encoding="utf-8"?>\n<ruleset name="bom">\n  <rule name="LongVariable">\n    <properties><property name="maximum" value="8" /></properties>\n  </rule>\n</ruleset>\n' > bom.xml
printf '<?xml version="1.0" encoding="utf-8"?>\n<ruleset name="docs-example">\n  <rule ref="codesize">\n    <exclude name="ExcessiveClassLength" />\n    <priority>2</priority>\n  </rule>\n  <rule ref="naming/LongVariable">\n    <properties>\n      <property name="maximum" value="30" />\n    </properties>\n  </rule>\n</ruleset>\n' > docs-example.xml
printf '<?xml version="1.0"?>\n<ruleset name="prio"><rule ref="GlobalVariable"><priority>1</priority></rule><rule ref="LongVariable"><priority>5</priority><properties><property name="maximum" value="8" /></properties></rule></ruleset>\n' > prio.xml
printf '<?xml version="1.0"?>\n<ruleset name="missingref"><rule ref="no-such-file.xml" /></ruleset>\n' > missingref.xml
printf '<?xml version="1.0"?>\n<ruleset name="circular"><rule ref="circular.xml" /></ruleset>\n' > circular.xml

run src text fsharp
run src/Iface.fsi text fsharp
run src/Iface.fsi json fsharp
run src/script.fsx text fsharp
run src/Cond.fs text fsharp
run src/BadBytes.fs text fsharp
run src/Comments.fs text fsharp
run src text bom.xml
run src text docs-example.xml
run src text docs-example.xml --verbose
run src/M.fs text prio.xml
run src/M.fs text prio.xml --minimumpriority 1
run src/M.fs text prio.xml --minimumpriority 2
run src/M.fs text prio.xml --maximumpriority 5
run src/M.fs text prio.xml --maximumpriority 4
run src/M.fs text prio.xml --minimumpriority 2 --maximumpriority 4
run src text missingref.xml
run src text missingref.xml --verbose
run src text circular.xml
run src text fsharp --only CyclomaticComplexity
# opionated vs fsharp on short vars
printf 'module S\nlet f x = x + 1\nlet g ab = ab + 1\n' > src/Short.fs
run src/Short.fs text fsharp
run src/Short.fs text opinionated
run src/Short.fs text naming
run src/M.fs text explicitness
run src/M.fs text explicitness,strictexplicitness
run src text naming,unusedcode,cleancode,design,controversial,codesize
run src json naming,unusedcode,cleancode,design,controversial,codesize
