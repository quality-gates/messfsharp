#!/usr/bin/env bash
set -u
export DOTNET_ROOT=/opt/homebrew/Cellar/dotnet/10.0.302/libexec
SCRATCH=/Users/jonathanbaldie/.fleet/events/scratch/9e932f11915a5ee3430177c9f68ebaaa68e369bc82fb43635958c4ba7b0ee47f/et.9VTCBV
DLL=/Users/jonathanbaldie/Code-2/github.com/quality-gates/messfsharp/src/MessFSharp/bin/Release/net10.0/messfsharp.dll
cd "$SCRATCH/case5" || exit 1
run() {
  echo "### $*"
  dotnet "$DLL" "$@" >"$SCRATCH/logs/last.out" 2>"$SCRATCH/logs/last.err"
  echo "exit=$?"
  echo "--stdout--"; cat "$SCRATCH/logs/last.out"
  echo "--stderr--"; cat "$SCRATCH/logs/last.err"
  echo
}
mkdir -p "lt<dir" "quote'dir" 'back\slash' "unié😀" supp
printf 'module Weird\nlet mutable ``weird<name>`` = 0\nlet bump () = ``weird<name>`` <- 1\n' > "lt<dir/Weird.fs"
printf 'module Q\nlet mutable qCounter = 0\nlet bump () = qCounter <- qCounter + 1\n' > "quote'dir/Q.fs"
printf 'module Uni\nlet mutable uniCounter = 0\nlet bump () = uniCounter <- uniCounter + 1\n' > "unié😀/Uni.fs"
printf '[<System.Diagnostics.CodeAnalysis.SuppressMessage("messfsharp", "GlobalVariable")>]\nmodule Supp\nlet mutable c1 = 0\nlet bump () = c1 <- c1 + 1\n' > supp/A.fs
printf 'module SuppB\n[<System.Diagnostics.CodeAnalysis.SuppressMessage("messfsharp", "GlobalVariable")>]\nlet mutable c2 = 0\nlet bump () = c2 <- c2 + 1\n' > supp/B.fs
printf 'module SuppC\nlet mutable c3 = 0\n[<System.Diagnostics.CodeAnalysis.SuppressMessage("messfsharp", "GlobalVariable")>]\nlet bump () = c3 <- c3 + 1\n' > supp/C.fs
printf '[<System.Diagnostics.CodeAnalysis.SuppressMessage(category = "messfsharp", checkId = "GlobalVariable")>]\nmodule SuppD\nlet mutable c4 = 0\nlet bump () = c4 <- c4 + 1\n' > supp/D.fs
printf '[<System.Diagnostics.CodeAnalysis.SuppressMessage("messfsharp", "globalvariable")>]\nmodule SuppE\nlet mutable c5 = 0\nlet bump () = c5 <- c5 + 1\n' > supp/E.fs
printf '[<System.Diagnostics.CodeAnalysis.SuppressMessage("OtherCategory", "GlobalVariable")>]\nmodule SuppF\nlet mutable c6 = 0\nlet bump () = c6 <- c6 + 1\n' > supp/F.fs

for f in A B C D E F; do run "supp/$f.fs" text fsharp; run "supp/$f.fs" text fsharp --strict; done
run "lt<dir" xml fsharp
run "lt<dir" html fsharp
run "lt<dir" json fsharp
run "lt<dir" checkstyle fsharp
run "lt<dir" sarif fsharp
run "lt<dir" github fsharp
run "lt<dir" gitlab fsharp
run "lt<dir" text fsharp
run "quote'dir" xml fsharp
run "quote'dir" html fsharp
run "unié😀" json fsharp
run "unié😀" sarif fsharp
run "unié😀" xml fsharp
run "unié😀" github fsharp
run "unié😀" text fsharp
# validate json/xmlparse for each format on lt dir
for fmt in json xml checkstyle sarif gitlab; do
  echo "### validate $fmt"
  dotnet "$DLL" "lt<dir" "$fmt" fsharp > "$SCRATCH/logs/val.$fmt" 2>/dev/null; echo "cli_exit=$?"
  python3 - "$fmt" <<'PY'
import sys, json, xml.etree.ElementTree as ET, pathlib
fmt=sys.argv[1]
p=pathlib.Path("/Users/jonathanbaldie/.fleet/events/scratch/9e932f11915a5ee3430177c9f68ebaaa68e369bc82fb43635958c4ba7b0ee47f/et.9VTCBV/logs/val."+fmt)
data=p.read_bytes()
try:
    if fmt in ("json","sarif","gitlab"):
        json.loads(data); print("json OK")
    else:
        ET.fromstring(data); print("xml OK")
except Exception as e:
    print("PARSE FAIL", e)
PY
done
