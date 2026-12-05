#!/usr/bin/env bash
set -u
export DOTNET_ROOT=/opt/homebrew/Cellar/dotnet/10.0.302/libexec
SCRATCH=/Users/jonathanbaldie/.fleet/events/scratch/9e932f11915a5ee3430177c9f68ebaaa68e369bc82fb43635958c4ba7b0ee47f/et.fix.jXIBs3
LOG="$SCRATCH/run10.log"
REPO=/Users/jonathanbaldie/Code-2/github.com/quality-gates/messfsharp
DLL="$REPO/src/MessFSharp/bin/Release/net10.0/messfsharp.dll"
{
  echo "### repo self-analysis (mirrors .github/workflows/ci.yml self-analysis job)"
  echo "command: dotnet $DLL src/MessFSharp text fsharp,codesize,design --ignore-tests"
  cd "$REPO" || exit 1
  dotnet "$DLL" src/MessFSharp text fsharp,codesize,design --ignore-tests >"$SCRATCH/self-stdout.txt" 2>"$SCRATCH/self-stderr.txt"
  code=$?
  echo "exit=$code"
  echo "--stdout--"; cat "$SCRATCH/self-stdout.txt"
  echo "--stderr--"; cat "$SCRATCH/self-stderr.txt"
  echo "stdout bytes: $(wc -c < "$SCRATCH/self-stdout.txt")"
  echo "stderr bytes: $(wc -c < "$SCRATCH/self-stderr.txt")"
} >"$LOG" 2>&1
cat "$LOG"
