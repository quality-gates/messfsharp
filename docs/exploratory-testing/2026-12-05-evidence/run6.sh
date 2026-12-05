#!/usr/bin/env bash
set -u
export DOTNET_ROOT=/opt/homebrew/Cellar/dotnet/10.0.302/libexec
SCRATCH=/Users/jonathanbaldie/.fleet/events/scratch/9e932f11915a5ee3430177c9f68ebaaa68e369bc82fb43635958c4ba7b0ee47f/et.9VTCBV
DLL=/Users/jonathanbaldie/Code-2/github.com/quality-gates/messfsharp/src/MessFSharp/bin/Release/net10.0/messfsharp.dll
cd "$SCRATCH/case6" || exit 1
run() {
  echo "### $*"
  dotnet "$DLL" "$@" >"$SCRATCH/logs/last.out" 2>"$SCRATCH/logs/last.err"
  echo "exit=$?"
  echo "--stdout--"; cat "$SCRATCH/logs/last.out"
  echo "--stderr--"; cat "$SCRATCH/logs/last.err"
  echo
}
mkdir -p src
cat > src/A.fs <<'EOF'
module Alpha

type Widget =
    { Name: string
      Count: int }

let describe (w: Widget) =
    match w with
    | { Name = n; Count = c } -> $"{n} has {c}"
    | _ -> "none"

let rec factorial n =
    if n <= 1 then 1 else n * factorial (n - 1)

let pipeline value =
    value
    |> List.map (fun x -> x + 1)
    |> List.filter (fun x -> x > 0)
    |> List.sum

let useAsync () =
    async {
        let! x = Async.Sleep(1)
        return x
    }
EOF
cat > src/B.fs <<'EOF'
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

let mutable cache = System.Collections.Generic.Dictionary<string, int>()

let getOrAdd key =
    match cache.TryGetValue(key) with
    | true, v -> v
    | false, _ ->
        let v = key.Length
        cache.[key] <- v
        v
EOF
cat > src/C.fs <<'EOF'
module Gamma

type Service() =
    let mutable state = 0
    let helper x = x + state
    member this.Run() = helper 1
    member this.State = state
    member this.Increment() = state <- state + 1

let createService () =
    let svc = Service()
    svc.Increment()
    svc.State
EOF
cat > src/D.fs <<'EOF'
module Delta

let expensive = lazy (System.Threading.Thread.Sleep(10); 42)
let forceIt () = expensive.Value

let seqStuff =
    seq {
        for i in 1 .. 10 do
            if i % 2 = 0 then yield i
    }

let tryStuff () =
    try
        failwith "oops"
    with
    | :? System.InvalidOperationException -> 1
    | _ -> 0
EOF
cat > src/E.fs <<'EOF'
module Epsilon

[<EntryPoint>]
let main argv =
    printfn "args: %A" argv
    0

let unusedParam (used: int) (unused: string) = used

let unusedLocal =
    let x = 1
    let y = 2
    x
EOF
run src text fsharp
run src text fsharp,opinionated
run src json fsharp,opinionated
run src text explicitness
run src text unusedcode
run src text naming
run src text cleancode,design,controversial
run src text codesize
