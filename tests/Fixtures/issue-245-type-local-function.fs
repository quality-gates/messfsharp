module Issue245

type Service() =
    let helper x = x + 1
    member _.Run() = helper 1

type ServiceAfter() =
    member _.Run() = helper 1
    let helper x = x + 1

type ServiceUnused() =
    let helper x = x + 1
    member _.Run() = 42

type ServiceValue() =
    let state = 0
    member _.Run() = state + 1

let moduleHelper x = x + 1

let moduleRun () = moduleHelper 1

type ServiceLocal() =
    member _.Run() =
        let helper x = x + 1
        helper 1
