module Issue246

type Colour =
    | Red
    | Green of int

type Payload = Pair of int * int

let isGreen colour =
    match colour with
    | Green _ -> true
    | _ -> false

let greenValue colour =
    match colour with
    | Green n -> n
    | _ -> 0

let pairSum payload =
    match payload with
    | Pair(a, b) -> a + b

let make () = Green 42

let isRed colour =
    match colour with
    | Red -> true
    | _ -> false

let optionValue opt =
    match opt with
    | Some x -> x
    | None -> 0

let greenParameter (Green n) = n

let greenFromLet colour =
    let (Green n) = colour
    n

let unknownPattern value =
    match value with
    | UnknownCase n -> n
    | _ -> 0

module Inner =
    type Shade =
        | Dark
        | Light of int

    let isLight shade =
        match shade with
        | Light _ -> true
        | _ -> false

    let isGreen colour =
        match colour with
        | Green _ -> true
        | _ -> false
