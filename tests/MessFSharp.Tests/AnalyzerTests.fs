namespace MessFSharp.Tests

open System
open System.IO
open Xunit
open MessFSharp
open MessFSharp.Domain

module AnalyzerTests =
    let private fixture name =
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Fixtures", name))

    let private options paths rulesets format =
        { Defaults.analysisOptions with
            Paths = paths
            Rulesets = rulesets
            Format = format }

    let private analyzeSource text =
        let source =
            SourceFile.ofText (Path.Combine(Path.GetTempPath(), "messfsharp-model.fs")) Implementation text

        match Parsing.parse source with
        | Ok parsedInput -> Model.analyze source parsedInput
        | Error errors -> failwithf "Expected valid F# source, got %A" errors

    let private namingSelections =
        [ "ShortClassName"
          "LongClassName"
          "ShortVariable"
          "LongVariable"
          "ShortMethodName"
          "ConstantNamingConventions"
          "BooleanGetMethodName" ]
        |> List.map (fun name ->
            match Rules.byName |> Map.tryFind (name.ToLowerInvariant()) with
            | Some rule ->
                { Name = rule.Name
                  RulesetName = "naming"
                  Priority = rule.DefaultPriority
                  Properties = rule.DefaultProperties }
            | None -> failwithf "Unknown rule '%s'." name)

    [<Fact>]
    let ``rule checks return findings using only configured properties`` () =
        let analyzed = analyzeSource "module Sample\nlet n = 1\n"
        let rule = Rules.byName["shortvariable"]
        let findings = rule.Check analyzed (Map.ofList [ "minimum", "3" ])

        Assert.Contains(
            findings,
            fun finding -> finding.Declaration |> Option.exists (fun declaration -> declaration.Name = "n")
        )

    [<Fact>]
    let ``engine attaches selection metadata and location context to findings`` () =
        let source =
            SourceFile.ofText "sample.fs" Implementation "module Sample\nlet n = 1\n"

        let selection =
            { Name = "ShortVariable"
              RulesetName = "custom"
              Priority = 1
              Properties = Map.ofList [ "minimum", "3" ] }

        match Engine.analyzeSource false [ selection ] source with
        | Error errors -> failwithf "Expected valid source: %A" errors
        | Ok violations ->
            let violation = Assert.Single violations
            Assert.Equal("ShortVariable", violation.RuleName)
            Assert.Equal("custom", violation.RulesetName)
            Assert.Equal(1, violation.Priority)
            Assert.Equal(Some "https://github.com/quality-gates/messfsharp#shortvariable", violation.HelpUri)
            Assert.Equal(Some "Sample", violation.Context.Module)

    [<Fact>]
    let ``engine attributes nested lazy effects to the lazy owner`` () =
        let source =
            SourceFile.ofText
                "sample.fs"
                Implementation
                "module Sample\ntype Widget() =\n    member _.Run() = lazy (printfn \"hello\")\n"

        let rule = Rules.byName["implicitoutput"]

        let selection =
            { Name = rule.Name
              RulesetName = "explicitness"
              Priority = 3
              Properties = Map.empty }

        match Engine.analyzeSource false [ selection ] source with
        | Error errors -> failwithf "Expected valid source: %A" errors
        | Ok violations ->
            let violation = Assert.Single violations
            Assert.Equal(Some "<lazy>", violation.Context.Member)

    [<Fact>]
    let ``source file of text normalizes carriage returns into lines`` () =
        let source =
            SourceFile.ofText "sample.fs" Implementation "let a = 1\r\nlet b = 2\rlet c = 3\n"

        Assert.Equal("sample.fs", source.FullPath)
        Assert.Equal(Implementation, source.Kind)
        Assert.Equal("let a = 1\r\nlet b = 2\rlet c = 3\n", source.Text)
        Assert.Equal<string>([| "let a = 1"; "let b = 2"; "let c = 3"; "" |], source.Lines)

    [<Fact>]
    let ``prefix generic parameters and inline attributes are registered as type declarations`` () =
        let analyzed =
            analyzeSource
                """module ReproPrefixType

type 'a C =
    { Item: 'a }

type [<NoEquality>] F =
    { X: int }
"""

        Assert.Contains(analyzed.Declarations, fun d -> d.Kind = Type && d.Name = "C")
        Assert.Contains(analyzed.Declarations, fun d -> d.Kind = Type && d.Name = "F")

        let c = analyzed.Declarations |> List.find (fun d -> d.Kind = Type && d.Name = "C")
        let f = analyzed.Declarations |> List.find (fun d -> d.Kind = Type && d.Name = "F")
        Assert.True(c.IsRecord)
        Assert.Equal(RecordType, c.TypeShape)
        Assert.True(f.IsRecord)
        Assert.Equal(RecordType, f.TypeShape)

        Assert.Contains(analyzed.Declarations, fun d -> d.Kind = Field && d.Name = "Item" && d.Parent = Some "C")

    [<Fact>]
    let ``compiler syntax supplies data types interfaces scopes expressions and references`` () =
        let analyzed =
            analyzeSource
                """module ModelShapes

type Email = Email of string

type IClock =
    abstract member Now: unit -> System.DateTime

let choose condition left right =
    if condition then left else right
"""

        let typeNamed name =
            analyzed.Declarations
            |> List.find (fun declaration -> declaration.Kind = Type && declaration.Name = name)

        Assert.Equal(UnionType, (typeNamed "Email").TypeShape)
        Assert.True((typeNamed "Email").IsUnion)
        Assert.Equal(InterfaceType, (typeNamed "IClock").TypeShape)
        Assert.True((typeNamed "IClock").IsInterface)

        Assert.Contains(
            analyzed.Declarations,
            fun declaration -> declaration.Kind = UnionCase && declaration.Name = "Email"
        )

        Assert.Contains(analyzed.Expressions, fun expression -> expression.Kind = ConditionalExpression)
        Assert.Contains(analyzed.SyntacticReferences, fun reference -> reference.Name = "condition")
        Assert.NotEmpty(analyzed.LexicalScopes)

    [<Fact>]
    let ``compiler syntax collects syntactic references from mutation targets`` () =
        let analyzed =
            analyzeSource
                """module MutationSyntax
let mutable value = 0
let update () =
    value <- 1
    (value) <- 2
"""

        let valueReferences =
            analyzed.SyntacticReferences
            |> List.filter (fun reference -> reference.Name = "value")

        Assert.NotEmpty(valueReferences)

    [<Fact>]
    let ``compiler bindings match existing member and property declarations`` () =
        let analyzed =
            analyzeSource
                """module TestMemberBindings

type Service() =
    member private this.Helper() = 42
    member this.Compute(amount: int) = this.Helper() + amount
    member this.Rate with get() = 1
"""

        let declarationCount name =
            analyzed.Declarations
            |> List.filter (fun declaration -> declaration.Name = name)
            |> List.length

        Assert.Equal(1, declarationCount "Helper")
        Assert.Equal(1, declarationCount "Compute")
        Assert.Equal(1, declarationCount "Rate")

    [<Fact>]
    let ``operator compiler bindings retain one source-facing declaration`` () =
        let analyzed =
            analyzeSource
                """module Sample

let ( +++ ) left right = left + right
"""

        let operatorNames =
            analyzed.Declarations
            |> List.filter (fun declaration ->
                declaration.Parent = Some "Sample"
                && declaration.IsPublic
                && (declaration.Kind = Function || declaration.Kind = Value))
            |> List.map (fun declaration -> declaration.Name)

        Assert.Equal<string list>([ "+++" ], operatorNames)

    [<Fact>]
    let ``tuple destructuring bindings are values rather than functions and parameters`` () =
        let analyzed =
            analyzeSource
                """module Sample

let (first, second) = (1, 2)
let total = first + second
"""

        let declaration name =
            analyzed.Declarations |> List.find (fun item -> item.Name = name)

        let first = declaration "first"
        let second = declaration "second"

        Assert.Equal(Value, first.Kind)
        Assert.False(first.IsFunction)
        Assert.Equal(0, first.ParameterCount)
        Assert.Equal(Some "Sample", first.Parent)
        Assert.Equal(Value, second.Kind)
        Assert.False(second.IsFunction)
        Assert.Equal(0, second.ParameterCount)
        Assert.Equal(Some "Sample", second.Parent)
        Assert.DoesNotContain(analyzed.Declarations, fun item -> item.Kind = Parameter)

        Assert.DoesNotContain(
            analyzed.TypeMethods |> Map.tryFind "Sample" |> Option.defaultValue [],
            fun item -> item.Name = "first" || item.Name = "second"
        )

        let rule = Rules.all |> List.find (fun item -> item.Name = "UnusedFormalParameter")

        let properties = Map.empty

        Assert.Empty(rule.Check analyzed properties)

    [<Fact>]
    let ``record pattern bindings are values rather than field labels and parameters`` () =
        let analyzed =
            analyzeSource
                """module Sample

type Pair = { First: int; Second: int }

let readFirst () =
    let { First = usedFirst; Second = unusedSecond } = { First = 1; Second = 2 }
    usedFirst
"""

        let declaration name =
            analyzed.Declarations |> List.find (fun item -> item.Name = name)

        let usedFirst = declaration "usedFirst"
        let unusedSecond = declaration "unusedSecond"

        Assert.Equal(Value, usedFirst.Kind)
        Assert.False(usedFirst.IsFunction)
        Assert.Equal(0, usedFirst.ParameterCount)
        Assert.Equal(Some "readFirst", usedFirst.Parent)
        Assert.False(usedFirst.IsModuleLevel)
        Assert.Equal(Value, unusedSecond.Kind)
        Assert.False(unusedSecond.IsFunction)
        Assert.Equal(0, unusedSecond.ParameterCount)
        Assert.Equal(Some "readFirst", unusedSecond.Parent)

        Assert.DoesNotContain(
            analyzed.Declarations,
            fun item -> (item.Kind = Value || item.Kind = Parameter) && item.Name = "First"
        )

        let unusedLocalRule =
            Rules.all |> List.find (fun item -> item.Name = "UnusedLocalVariable")

        let localSelection = Map.empty

        let unusedLocalViolations = unusedLocalRule.Check analyzed localSelection

        Assert.Equal<string list>(
            [ "Local binding 'unusedSecond' is never used." ],
            unusedLocalViolations |> List.map (fun violation -> violation.Description)
        )

        let formalParameterRule =
            Rules.all |> List.find (fun item -> item.Name = "UnusedFormalParameter")

        let parameterSelection = Map.empty

        Assert.Empty(formalParameterRule.Check analyzed parameterSelection)

        let camelCaseRule =
            Rules.all |> List.find (fun item -> item.Name = "CamelCaseVariableName")

        let camelSelection = Map.empty

        Assert.DoesNotContain(
            camelCaseRule.Check analyzed camelSelection,
            fun violation -> violation.Description.Contains("'First'")
        )

    [<Fact>]
    let ``list pattern bindings are values rather than functions and parameters`` () =
        let analyzed =
            analyzeSource
                """module Sample

let readHead () =
    let [ usedHead; unusedTail ] = [ 1; 2 ]
    usedHead
"""

        let declaration name =
            analyzed.Declarations |> List.find (fun item -> item.Name = name)

        let usedHead = declaration "usedHead"
        let unusedTail = declaration "unusedTail"

        Assert.Equal(Value, usedHead.Kind)
        Assert.False(usedHead.IsFunction)
        Assert.Equal(0, usedHead.ParameterCount)
        Assert.Equal(Some "readHead", usedHead.Parent)
        Assert.False(usedHead.IsModuleLevel)
        Assert.Equal(Value, unusedTail.Kind)
        Assert.False(unusedTail.IsFunction)
        Assert.Equal(0, unusedTail.ParameterCount)
        Assert.Equal(Some "readHead", unusedTail.Parent)

        Assert.DoesNotContain(analyzed.Declarations, fun item -> item.Kind = Parameter)

        let unusedLocalRule =
            Rules.all |> List.find (fun item -> item.Name = "UnusedLocalVariable")

        let localSelection = Map.empty

        let unusedLocalViolations = unusedLocalRule.Check analyzed localSelection

        Assert.Equal<string list>(
            [ "Local binding 'unusedTail' is never used." ],
            unusedLocalViolations |> List.map (fun violation -> violation.Description)
        )

        let formalParameterRule =
            Rules.all |> List.find (fun item -> item.Name = "UnusedFormalParameter")

        let parameterSelection = Map.empty

        Assert.Empty(formalParameterRule.Check analyzed parameterSelection)

    [<Fact>]
    let ``parenthesized binding type annotations do not create formal parameters`` () =
        let analyzed =
            analyzeSource
                """module Sample

let config: (string * int) option = None

let lookup (key: string) : (string * int) option = None
"""

        let declaration name =
            analyzed.Declarations |> List.find (fun item -> item.Name = name)

        let config = declaration "config"
        let lookup = declaration "lookup"

        Assert.Equal(Value, config.Kind)
        Assert.False(config.IsFunction)
        Assert.Equal(0, config.ParameterCount)
        Assert.Equal(Function, lookup.Kind)
        Assert.True(lookup.IsFunction)
        Assert.Equal(1, lookup.ParameterCount)
        Assert.Contains(analyzed.Declarations, fun item -> item.Kind = Parameter && item.Name = "key")
        Assert.DoesNotContain(analyzed.Declarations, fun item -> item.Kind = Parameter && item.Name = "option")

    [<Fact>]
    let ``nested generic parameter annotations preserve following parameters`` () =
        let analyzed =
            analyzeSource
                """module Sample

let processItems (items: List<seq<int>>) unused = items.Count
let deeplyNested (items: List<seq<Set<int>>>) unused = 0
"""

        let declaration name =
            analyzed.Declarations |> List.find (fun item -> item.Name = name)

        for name in [ "processItems"; "deeplyNested" ] do
            let functionDeclaration = declaration name
            Assert.Equal(Function, functionDeclaration.Kind)
            Assert.Equal(2, functionDeclaration.ParameterCount)

        Assert.Contains(
            analyzed.Declarations,
            fun item ->
                item.Kind = Parameter
                && item.Parent = Some "processItems"
                && item.Name = "unused"
        )

    [<Fact>]
    let ``active pattern inputs are not reported as unused formal parameters`` () =
        let analyzed =
            analyzeSource
                """module Sample

let (|Even|Odd|) value =
    if value % 2 = 0 then Even else Odd
"""

        let valueParameter =
            analyzed.Declarations
            |> List.find (fun item -> item.Kind = Parameter && item.Name = "value")

        Assert.Equal(Some "|Even|Odd|", valueParameter.Parent)

        let rule = Rules.all |> List.find (fun item -> item.Name = "UnusedFormalParameter")

        let properties = Map.empty

        Assert.Empty(rule.Check analyzed properties)

    [<Fact>]
    let ``let bang bindings are local to computation expressions`` () =
        let analyzed =
            analyzeSource
                """module Sample

let run work = async {
    let! result = work
    return 1
}
"""

        let resultDeclaration =
            analyzed.Declarations
            |> List.find (fun declaration -> declaration.Name = "result")

        let properties = Map.empty

        let rule =
            Rules.all |> List.find (fun candidate -> candidate.Name = "UnusedLocalVariable")

        let violations = rule.Check analyzed properties

        Assert.Contains(violations, fun violation -> violation.Description = "Local binding 'result' is never used.")
        Assert.False(resultDeclaration.IsModuleLevel)

    [<Fact>]
    let ``let bang bindings are local inside module-level computation values`` () =
        let analyzed =
            analyzeSource
                """module Sample

let workflow = async {
    let! result = work
    return ()
}
"""

        let resultDeclaration =
            analyzed.Declarations
            |> List.find (fun declaration -> declaration.Name = "result")

        let properties = Map.empty

        let rule =
            Rules.all |> List.find (fun candidate -> candidate.Name = "UnusedLocalVariable")

        let violations = rule.Check analyzed properties

        Assert.Contains(violations, fun violation -> violation.Description = "Local binding 'result' is never used.")
        Assert.False(resultDeclaration.IsModuleLevel)

    [<Fact>]
    let ``let in bindings used on the same line are not unused`` () =
        let analyzed =
            analyzeSource
                """module Sample

let used () =
    let value = 1 in value

let unused () =
    let value = 1 in 0

let shadowed () =
    let x = 1 in let x = x + 1 in x
"""

        let properties = Map.empty

        let rule =
            Rules.all |> List.find (fun candidate -> candidate.Name = "UnusedLocalVariable")

        Assert.Equal<(int * string) list>(
            [ 7, "Local binding 'value' is never used." ],
            rule.Check analyzed properties
            |> List.map (fun violation -> violation.Location.StartLine, violation.Description)
        )

    [<Fact>]
    let ``used let bang bindings inside module-level computation values are not unused`` () =
        let analyzed =
            analyzeSource
                """module Sample

let workflow = async {
    let! result = work
    return result
}
"""

        let properties = Map.empty

        let rule =
            Rules.all |> List.find (fun candidate -> candidate.Name = "UnusedLocalVariable")

        Assert.Empty(rule.Check analyzed properties)

    [<Fact>]
    let ``type methods count each member definition once`` () =
        let analyzed =
            analyzeSource
                """module TestMethodCounts

type Service() =
    member _.M1() = 1
    member _.M2() = 2
"""

        Assert.Equal(2, (Map.find "Service" analyzed.TypeMethods |> List.length))

    [<Fact>]
    let ``nested local functions are excluded from type method counts`` () =
        let analyzed =
            analyzeSource
                """module TestNestedTypeFunctions

type Service =
    member _.Run() =
        let helper value = value + 1
        helper 1
"""

        let properties = Map.ofList [ "maxmethods", "1" ]

        let rule = Rules.all |> List.find (fun item -> item.Name = "TooManyMethods")

        Assert.Empty(rule.Check analyzed properties)
        Assert.Equal(1, (Map.find "Service" analyzed.TypeMethods |> List.length))

    [<Fact>]
    let ``nested local functions are excluded from module method counts`` () =
        let analyzed =
            analyzeSource
                """module TestNestedModuleFunctions

let outer value =
    let helper x = x + 1
    helper value
"""

        let properties = Map.ofList [ "maxmethods", "1" ]

        let rule = Rules.all |> List.find (fun item -> item.Name = "TooManyMethods")

        Assert.Empty(rule.Check analyzed properties)
        Assert.Equal(1, (Map.find "TestNestedModuleFunctions" analyzed.TypeMethods |> List.length))

    [<Fact>]
    let ``private members called by other members are not flagged unused`` () =
        let analyzed =
            analyzeSource
                """module TestUsedPrivate

type Service() =
    member private this.Helper() = 42
    member this.Run() = this.Helper()
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "UnusedPrivateMethod")
        Assert.Empty(rule.Check analyzed properties)

    [<Fact>]
    let ``genuinely unused private members are still flagged`` () =
        let analyzed =
            analyzeSource
                """module TestUnusedPrivate

type Service() =
    member private this.Helper() = 42
    member this.Run() = 1
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "UnusedPrivateMethod")
        let violations = rule.Check analyzed properties

        Assert.Contains(
            violations,
            fun violation -> violation.Description.Contains("'Helper'", StringComparison.Ordinal)
        )

    [<Fact>]
    let ``recommended ruleset keeps idiomatic F sharp fixture clean`` () =
        let result = Engine.run "0.1.0" (options [ fixture "clean.fs" ] [ "fsharp" ] Text)
        Assert.Empty(result.Report.Errors)
        Assert.Empty(result.Report.Violations)
        Assert.Equal(0, result.ExitCode)

    [<Fact>]
    let ``analyzer reports violations with automation exit code`` () =
        let result = Engine.run "0.1.0" (options [ fixture "bad.fs" ] [ "fsharp" ] Json)
        Assert.Empty(result.Report.Errors)
        Assert.Contains(result.Report.Violations, fun violation -> violation.RuleName = "GlobalVariable")
        Assert.Equal(2, result.ExitCode)

    [<Fact>]
    let ``lack of cohesion ignores field names in comments and strings`` () =
        let result =
            Engine.run
                "0.1.0"
                { Defaults.analysisOptions with
                    Paths = [ fixture "issue-64-lack-of-cohesion-comments.fs" ]
                    Rulesets = [ "design" ]
                    Format = Json
                    Only = [ "LackOfCohesionOfMethods" ] }

        Assert.Empty(result.Report.Errors)
        Assert.Equal(2, result.ExitCode)

        let violations =
            result.Report.Violations
            |> List.filter (fun item -> item.RuleName = "LackOfCohesionOfMethods")

        Assert.Single(violations) |> ignore
        Assert.Equal(Some "Service", violations.Head.Context.Type)
        Assert.Equal("Type methods form 2 cohesion groups.", violations.Head.Description)

    [<Fact>]
    let ``declaration scanning ignores multiline strings and block comments`` () =
        let result =
            Engine.run
                "0.1.0"
                { Defaults.analysisOptions with
                    Paths = [ fixture "issue-65-non-code-text-declarations.fs" ]
                    Rulesets = [ "controversial" ]
                    Format = Json }

        Assert.Empty(result.Report.Errors)
        Assert.Empty(result.Report.Violations)
        Assert.Equal(0, result.ExitCode)

    [<Fact>]
    let ``component rulesets retain stricter checks omitted by fsharp`` () =
        let unwrap loaded =
            match loaded with
            | Ok value -> value
            | Error errors -> failwith (String.concat "; " errors)

        let fsharp: Rulesets.Loaded = Rulesets.load [ "fsharp" ] |> unwrap
        let opinionated: Rulesets.Loaded = Rulesets.load [ "opinionated" ] |> unwrap

        let fsharpNames =
            fsharp.Selections |> List.map (fun (selection: RuleSelection) -> selection.Name)

        let opinionatedNames =
            opinionated.Selections
            |> List.map (fun (selection: RuleSelection) -> selection.Name)

        Assert.DoesNotContain("ShortVariable", fsharpNames)
        Assert.DoesNotContain("UnusedFormalParameter", fsharpNames)
        Assert.Contains("ShortVariable", opinionatedNames)
        Assert.Contains("UnusedFormalParameter", opinionatedNames)

    [<Fact>]
    let ``multiple input paths are deterministic and duplicate free`` () =
        let clean = fixture "clean.fs"

        let discovered, errors =
            Discovery.discover (options [ clean; clean ] [ "fsharp" ] Text)

        Assert.Empty(errors)
        Assert.Equal<string list>([ clean ], discovered)

    [<Fact>]
    let ``symlink aliases of one physical file report one violation`` () =
        let workspace = Directory.CreateTempSubdirectory("messfsharp-symlink-alias-")

        try
            let normal = Path.Combine(workspace.FullName, "Normal.fs")
            let link = Path.Combine(workspace.FullName, "Link.fs")

            File.WriteAllText(normal, "module Normal\nlet mutable counter = 0\nlet bump () = counter <- counter + 1\n")

            File.CreateSymbolicLink(link, normal) |> ignore

            let directoryResult =
                Engine.run
                    "0.1.0"
                    { options [ workspace.FullName ] [ "design" ] Json with
                        Only = [ "GlobalVariable" ] }

            Assert.Empty(directoryResult.Report.Errors)
            Assert.Single(directoryResult.Report.Violations) |> ignore
            Assert.Equal(2, directoryResult.ExitCode)

            let explicitResult =
                Engine.run
                    "0.1.0"
                    { options [ normal; link ] [ "design" ] Json with
                        Only = [ "GlobalVariable" ] }

            Assert.Empty(explicitResult.Report.Errors)
            Assert.Single(explicitResult.Report.Violations) |> ignore
            Assert.Equal(2, explicitResult.ExitCode)
        finally
            workspace.Delete(true)

    [<Fact>]
    let ``broken target reached through a symlink does not double processing errors`` () =
        let workspace = Directory.CreateTempSubdirectory("messfsharp-symlink-broken-")

        try
            let broken = Path.Combine(workspace.FullName, "Broken.fs")
            let link = Path.Combine(workspace.FullName, "BrokenLink.fs")

            File.WriteAllText(broken, "module Invalid\n\nlet thisDoesNotParse =\n    if true then\n")
            File.CreateSymbolicLink(link, broken) |> ignore

            let single =
                Engine.run
                    "0.1.0"
                    { options [ broken ] [ "design" ] Json with
                        Only = [ "GlobalVariable" ] }

            let directoryResult =
                Engine.run
                    "0.1.0"
                    { options [ workspace.FullName ] [ "design" ] Json with
                        Only = [ "GlobalVariable" ] }

            Assert.NotEmpty(single.Report.Errors)
            Assert.Equal(single.Report.Errors.Length, directoryResult.Report.Errors.Length)
            Assert.Equal(single.ExitCode, directoryResult.ExitCode)
        finally
            workspace.Delete(true)

    [<Fact>]
    let ``directory symlink cycle reports one violation for the physical file`` () =
        let workspace = Directory.CreateTempSubdirectory("messfsharp-symlink-cycle-")

        try
            let cycle = Directory.CreateDirectory(Path.Combine(workspace.FullName, "cycle"))
            let normal = Path.Combine(cycle.FullName, "Normal.fs")

            File.WriteAllText(normal, "module Normal\nlet mutable counter = 0\nlet bump () = counter <- counter + 1\n")

            Directory.CreateSymbolicLink(Path.Combine(cycle.FullName, "Loop"), cycle.FullName)
            |> ignore

            let result =
                Engine.run
                    "0.1.0"
                    { options [ cycle.FullName ] [ "design" ] Json with
                        Only = [ "GlobalVariable" ] }

            Assert.Empty(result.Report.Errors)
            Assert.Single(result.Report.Violations) |> ignore
            Assert.Equal(2, result.ExitCode)
        finally
            workspace.Delete(true)

    [<Fact>]
    let ``distinct physical files with identical content report one violation each`` () =
        let workspace = Directory.CreateTempSubdirectory("messfsharp-symlink-distinct-")

        try
            let text =
                "module Same\nlet mutable counter = 0\nlet bump () = counter <- counter + 1\n"

            File.WriteAllText(Path.Combine(workspace.FullName, "A.fs"), text)
            File.WriteAllText(Path.Combine(workspace.FullName, "B.fs"), text)

            let result =
                Engine.run
                    "0.1.0"
                    { options [ workspace.FullName ] [ "design" ] Json with
                        Only = [ "GlobalVariable" ] }

            Assert.Empty(result.Report.Errors)
            Assert.Equal(2, result.Report.Violations.Length)
            Assert.Equal(2, result.ExitCode)
        finally
            workspace.Delete(true)

    [<Fact>]
    let ``ignore-tests does not skip production files when an ancestor directory ends in Tests`` () =
        let workspace = Directory.CreateTempSubdirectory("messfsharp-ancestor-")

        try
            let projectTests =
                Directory.CreateDirectory(Path.Combine(workspace.FullName, "ProjectTests"))

            let src = Directory.CreateDirectory(Path.Combine(projectTests.FullName, "src"))
            let app = Path.Combine(src.FullName, "App.fs")
            File.WriteAllText(app, "module App\nlet value = 1\n")

            let discovered, errors =
                Discovery.discover
                    { options [ src.FullName ] [ "fsharp" ] Text with
                        IgnoreTests = true }

            Assert.Empty(errors)
            Assert.Equal<string list>([ Path.GetFullPath(app) ], discovered)

            let fromNamedRoot, namedRootErrors =
                Discovery.discover
                    { options [ projectTests.FullName ] [ "fsharp" ] Text with
                        IgnoreTests = true }

            Assert.Empty(namedRootErrors)
            Assert.Equal<string list>([ Path.GetFullPath(app) ], fromNamedRoot)
        finally
            workspace.Delete(true)

    [<Fact>]
    let ``ignore-tests skips exact test names without skipping similarly named production paths`` () =
        let workspace = Directory.CreateTempSubdirectory("messfsharp-ignore-tests-")

        try
            let src = Directory.CreateDirectory(Path.Combine(workspace.FullName, "src"))
            let app = Path.Combine(src.FullName, "App.fs")
            File.WriteAllText(app, "module App\nlet value = 1\n")

            let unitTests = Directory.CreateDirectory(Path.Combine(src.FullName, "UnitTests"))

            let unitTestsFile = Path.Combine(unitTests.FullName, "Inside.fs")
            File.WriteAllText(unitTestsFile, "module Inside")

            let contests = Directory.CreateDirectory(Path.Combine(src.FullName, "Contests"))

            let contestsFile = Path.Combine(contests.FullName, "Inside.fs")
            File.WriteAllText(contestsFile, "module Contests")

            let sampleTests =
                Directory.CreateDirectory(Path.Combine(src.FullName, "Sample.Tests"))

            File.WriteAllText(Path.Combine(sampleTests.FullName, "Inside.fs"), "module SampleInside")

            let appTests = Path.Combine(src.FullName, "AppTests.fs")
            let fooTest = Path.Combine(src.FullName, "FooTest.fs")
            let protest = Path.Combine(src.FullName, "Protest.fs")
            let scriptTests = Path.Combine(src.FullName, "ScriptTests.fsx")
            let scriptTest = Path.Combine(src.FullName, "ScriptTest.fsx")

            File.WriteAllText(appTests, "module AppTests")
            File.WriteAllText(fooTest, "module FooTest")
            File.WriteAllText(protest, "module Protest")
            File.WriteAllText(scriptTests, "module ScriptTests")
            File.WriteAllText(scriptTest, "module ScriptTest")

            for name in [ "Test.fs"; "Tests.fs"; "Test.fsx"; "Tests.fsx" ] do
                File.WriteAllText(Path.Combine(src.FullName, name), "module ExactTest")

            let discovered, errors =
                Discovery.discover
                    { options [ src.FullName ] [ "fsharp" ] Text with
                        IgnoreTests = true }

            Assert.Empty(errors)

            Assert.Equal<string list>(
                [ Path.GetFullPath(app)
                  Path.GetFullPath(appTests)
                  Path.GetFullPath(contestsFile)
                  Path.GetFullPath(fooTest)
                  Path.GetFullPath(protest)
                  Path.GetFullPath(scriptTest)
                  Path.GetFullPath(scriptTests)
                  Path.GetFullPath(unitTestsFile) ],
                discovered
            )
        finally
            workspace.Delete(true)

    [<Fact>]
    let ``case-sensitive file names are not collapsed on Unix`` () =
        if OperatingSystem.IsLinux() then
            let directory = Directory.CreateTempSubdirectory("messfsharp-case-")

            try
                let upper = Path.Combine(directory.FullName, "A.fs")
                let lower = Path.Combine(directory.FullName, "a.fs")
                File.WriteAllText(upper, "module A")
                File.WriteAllText(lower, "module B")

                let discovered, errors =
                    Discovery.discover (options [ directory.FullName ] [ "fsharp" ] Text)

                Assert.Empty(errors)
                Assert.Equal<string list>([ upper; lower ], discovered)
            finally
                directory.Delete(true)

    [<Fact>]
    let ``a parse failure is reported without suppressing valid input processing`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "invalid.fs"; fixture "bad.fs" ] [ "fsharp" ] Json)

        Assert.NotEmpty(result.Report.Errors)

        Assert.Contains(
            result.Report.Violations,
            fun violation -> violation.Location.File.EndsWith("bad.fs", StringComparison.Ordinal)
        )

        Assert.Equal(1, result.ExitCode)

    [<Fact>]
    let ``custom rulesets apply overrides and deduplicate rule identities`` () =
        let loaded =
            match Rulesets.load [ fixture "custom-ruleset.xml" ] with
            | Ok value -> value
            | Error errors -> failwith (String.concat "; " errors)

        let longVariable =
            loaded.Selections
            |> List.find (fun selection -> selection.Name = "LongVariable")

        Assert.Equal(1, longVariable.Priority)
        Assert.Equal(Some "35", Map.tryFind "maximum" longVariable.Properties)

        Assert.Equal(
            1,
            loaded.Selections
            |> List.filter (fun selection -> selection.Name = "LongVariable")
            |> List.length
        )

    [<Fact>]
    let ``direct unknown custom rules are operational errors`` () =
        match Rulesets.load [ fixture "unknown-rule.xml" ] with
        | Error errors -> Assert.Contains(errors, fun error -> error.Contains("NoSuchRule", StringComparison.Ordinal))
        | Ok _ -> Assert.True(false, "Expected an unknown direct rule to fail ruleset loading.")

    [<Fact>]
    let ``unknown referenced rules are warnings without substituted rules`` () =
        match Rulesets.load [ fixture "unknown-reference.xml" ] with
        | Ok loaded ->
            Assert.Empty(loaded.Selections)
            Assert.Contains(loaded.Warnings, fun warning -> warning.Contains("NoSuchRule", StringComparison.Ordinal))
        | Error errors -> Assert.True(false, sprintf "Expected a warning-only ruleset, got %A" errors)

    [<Fact>]
    let ``signature files are parsed as public declarations`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "signature.fsi" ] [ "fsharp" ] Json)

        Assert.Empty(result.Report.Errors)
        Assert.Empty(result.Report.Violations)

    [<Fact>]
    let ``unwritten mutable module values remain quiet`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "quiet-mutable.fs" ] [ "design" ] Json)

        Assert.Empty(result.Report.Errors)
        Assert.DoesNotContain(result.Report.Violations, fun violation -> violation.RuleName = "GlobalVariable")

    [<Fact>]
    let ``indexer assignment is observed mutation for GlobalVariable`` () =
        let cases =
            [ (2, "module Mod\nlet table = [| 1; 2; 3 |]\nlet setFirst value = table.[0] <- value\n")
              (2, "module Mod\nlet table = [| 1; 2; 3 |]\nlet setFirst value = table[0] <- value\n")
              (3,
               "module Mod\nopen System.Collections.Generic\nlet store = Dictionary<string, int>()\nlet addValue key value = store.[key] <- value\n") ]

        for expectedLine, source in cases do
            let analyzed = analyzeSource source
            let rule = Rules.all |> List.find (fun r -> r.Name = "GlobalVariable")
            let violations = rule.Check analyzed (Map.empty)

            let violation = Assert.Single violations
            Assert.Equal(expectedLine, violation.Location.StartLine)

    [<Fact>]
    let ``mutating collection methods are observed mutation for GlobalVariable`` () =
        let cases =
            [ "module Mod\nlet store = ResizeArray<int>()\nlet addValue item = store.Add(item)\n"
              "module Mod\nlet store = ResizeArray<int>()\nlet addValue item = store.Add item\n"
              "module Mod\nlet store = ResizeArray<int>()\nlet addFirst item = store.AddFirst(item)\n"
              "module Mod\nlet store = ResizeArray<int>()\nlet addRange items = store.AddRange(items)\n"
              "module Mod\nlet store = ResizeArray<int>()\nlet remove item = store.Remove(item) |> ignore\n"
              "module Mod\nlet store = ResizeArray<int>()\nlet removeAt index = store.RemoveAt(index)\n"
              "module Mod\nlet store = ResizeArray<int>()\nlet removeAll pred = store.RemoveAll(pred) |> ignore\n"
              "module Mod\nlet store = ResizeArray<int>()\nlet clear () = store.Clear()\n"
              "module Mod\nlet store = ResizeArray<int>()\nlet insert index item = store.Insert(index, item)\n"
              "module Mod\nopen System.Collections.Generic\nlet stack = Stack<int>()\nlet push item = stack.Push(item)\n"
              "module Mod\nopen System.Collections.Generic\nlet stack = Stack<int>()\nlet pop () = stack.Pop() |> ignore\n"
              "module Mod\nopen System.Collections.Generic\nlet queue = Queue<int>()\nlet enqueue item = queue.Enqueue(item)\n"
              "module Mod\nopen System.Collections.Generic\nlet queue = Queue<int>()\nlet dequeue () = queue.Dequeue() |> ignore\n"
              "module Mod\nopen System.Collections.Generic\nlet store = Dictionary<string, int>()\nlet tryAdd key value = store.TryAdd(key, value) |> ignore\n"
              "module Mod\nopen System.Collections.Generic\nlet setx = HashSet<int>()\nlet tryRemove item = setx.TryRemove(item) |> ignore\n"
              "module Mod\nopen System.Text\nlet builder = StringBuilder()\nlet append text = builder.Append(text) |> ignore\n"
              "module Mod\nopen System.Text\nlet builder = StringBuilder()\nlet appendLine text = builder.AppendLine(text) |> ignore\n"
              "module Mod\nlet store = ResizeArray<int>()\nlet sort () = store.Sort()\n"
              "module Mod\nlet store = ResizeArray<int>()\nlet reverse () = store.Reverse()\n"
              "module Mod\nopen System.Collections.Generic\nlet setx = HashSet<int>()\nlet addItem item = setx.Add(item) |> ignore\n" ]

        for source in cases do
            let analyzed = analyzeSource source
            let rule = Rules.all |> List.find (fun r -> r.Name = "GlobalVariable")
            let violations = rule.Check analyzed (Map.empty)

            let violation = Assert.Single violations

            let expectedLine =
                if source.Contains("open ", System.StringComparison.Ordinal) then
                    3
                else
                    2

            Assert.Equal(expectedLine, violation.Location.StartLine)

    [<Fact>]
    let ``Array.set is observed mutation for GlobalVariable`` () =
        let cases =
            [ "module Mod\nlet table = [| 1; 2; 3 |]\nlet setFirst () = Array.set table 0 9\n"
              "module Mod\nlet table = [| 1; 2; 3 |]\nlet setFirst () = Array.set 0 9 table\n" ]

        for source in cases do
            let analyzed = analyzeSource source
            let rule = Rules.all |> List.find (fun r -> r.Name = "GlobalVariable")
            let violations = rule.Check analyzed (Map.empty)

            let violation = Assert.Single violations
            Assert.Equal(2, violation.Location.StartLine)

    [<Fact>]
    let ``read-only collection and index uses stay quiet for GlobalVariable`` () =
        let cases =
            [ "module Mod\nlet store = ResizeArray<int>()\nlet count () = store.Count\n"
              "module Mod\nlet table = [| 1; 2; 3 |]\nlet read () = table.[0]\n"
              "module Mod\nlet table = [| 1; 2; 3 |]\nlet read () = table[0]\n"
              "module Mod\nopen System.Collections.Generic\nlet store = Dictionary<string, int>()\nlet read () = store.[\"k\"]\n"
              "module Mod\nopen System.Collections.Generic\nlet store = Dictionary<string, int>()\nlet read () =\n    let mutable value = 0\n    store.TryGetValue(\"k\", &value) |> ignore\n"
              "module Mod\nlet store = ResizeArray<int>()\nlet methodValue () = store.Add\n" ]

        for source in cases do
            let analyzed = analyzeSource source
            let rule = Rules.all |> List.find (fun r -> r.Name = "GlobalVariable")
            let violations = rule.Check analyzed (Map.empty)

            Assert.Empty violations

    [<Fact>]
    let ``shadowed collection mutation does not report the module-level GlobalVariable`` () =
        let sources =
            [ "module Mod\nlet table = [| 1; 2; 3 |]\nlet change () =\n    let table = [| 0 |]\n    table.[0] <- 9\n\nlet read () = 1\n"
              "module Mod\nlet store = ResizeArray<int>()\nlet change () =\n    let store = ResizeArray<int>()\n    store.Add(1)\n" ]

        for source in sources do
            let analyzed = analyzeSource source
            let rule = Rules.all |> List.find (fun r -> r.Name = "GlobalVariable")
            let violations = rule.Check analyzed (Map.empty)

            Assert.Empty violations

    [<Fact>]
    let ``npath measures alternatives rather than exponentiating cyclomatic complexity`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "branching.fs" ] [ fixture "npath-ruleset.xml" ] Json)

        Assert.Contains(
            result.Report.Violations,
            fun violation ->
                violation.RuleName = "NPathComplexity"
                && violation.Description.Contains("NPath complexity 2", StringComparison.Ordinal)
        )

    [<Fact>]
    let ``npath counts nested alternatives`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "nested-branching.fs" ] [ fixture "npath-ruleset.xml" ] Json)

        Assert.Contains(
            result.Report.Violations,
            fun violation ->
                violation.RuleName = "NPathComplexity"
                && violation.Description.Contains("NPath complexity 3", StringComparison.Ordinal)
        )

    [<Fact>]
    let ``npath multiplies independent match alternatives`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "multiple-matches.fs" ] [ fixture "npath-ruleset.xml" ] Json)

        Assert.Contains(
            result.Report.Violations,
            fun violation ->
                violation.RuleName = "NPathComplexity"
                && violation.Description.Contains("NPath complexity 6", StringComparison.Ordinal)
        )

    [<Fact>]
    let ``variable casing checks functions as well as values`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "bad.fs" ] [ "controversial" ] Json)

        Assert.Contains(
            result.Report.Violations,
            fun violation ->
                violation.RuleName = "CamelCaseVariableName"
                && violation.Description.Contains("BadFunction", StringComparison.Ordinal)
        )

    [<Fact>]
    let ``multiline rules and variable property overrides retain actionable findings`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "edge-cases.fs" ] [ fixture "edge-ruleset.xml" ] Json)

        Assert.Empty(result.Report.Errors)

        let hasRuleAtLine rule line =
            result.Report.Violations
            |> List.exists (fun violation -> violation.RuleName = rule && violation.Location.StartLine = line)

        Assert.True(hasRuleAtLine "BooleanArgumentFlag" 5)
        Assert.True(hasRuleAtLine "ElseExpression" 26)
        Assert.True(hasRuleAtLine "ExcessiveParameterList" 5)
        Assert.True(hasRuleAtLine "CountInLoopExpression" 9)
        Assert.True(hasRuleAtLine "DuplicatedArrayKey" 13)
        Assert.True(hasRuleAtLine "EmptyCatchBlock" 20)

        Assert.Equal(
            2,
            result.Report.Violations
            |> List.filter (fun violation -> violation.RuleName = "DuplicatedArrayKey")
            |> List.length
        )

        Assert.Contains(
            result.Report.Violations,
            fun violation ->
                violation.RuleName = "LongVariable"
                && violation.Description.Contains("ordinaryLongNameThatShouldBeReported", StringComparison.Ordinal)
        )

        Assert.DoesNotContain(
            result.Report.Violations,
            fun violation ->
                violation.RuleName = "LongVariable"
                && (violation.Description.Contains("prefixLongName", StringComparison.Ordinal)
                    || violation.Description.Contains("veryLongSuffix", StringComparison.Ordinal)
                    || violation.Description.Contains("exemptLongName", StringComparison.Ordinal))
        )

        Assert.DoesNotContain(
            result.Report.Violations,
            fun violation ->
                violation.RuleName = "ShortVariable"
                && violation.Description.Contains("'n'", StringComparison.Ordinal)
        )

        Assert.Single(
            result.Report.Violations
            |> List.filter (fun violation -> violation.RuleName = "StaticAccess")
        )

    [<Fact>]
    let ``count in loop reports only counts that each iteration evaluates again`` () =
        let analyzed =
            analyzeSource
                """module Repro

let forTo (items: int array) =
    for i = 0 to items.Length - 1 do
        i

let forInRange (items: int array) =
    for i in 0 .. items.Length - 1 do
        ignore i

let whileCondition (items: int array) =
    let mutable i = 0
    while i < items.Length do
        i <- i + 1

let forBody (items: int array) =
    for i = 0 to 9 do
        ignore items.Length

let sameLineBody (items: int array) =
    for x in items do ignore items.Length

let nestedFor (items: int array) =
    for j in items do
        for i = 0 to items.Length - 1 do
            ignore (i, j)
"""

        let rule = Rules.all |> List.find (fun item -> item.Name = "CountInLoopExpression")

        let properties = Map.empty

        let reportedLines =
            rule.Check analyzed properties
            |> List.map (fun violation -> violation.Location.StartLine)
            |> List.sort

        Assert.Equal<int list>([ 13; 18; 21; 25 ], reportedLines)

    [<Fact>]
    let ``count in loop reports collection module length functions`` () =
        let analyzed =
            analyzeSource
                """module Repro

let listLength (items: int list) =
    for x in items do
        ignore (List.length items)

let arrayLength (items: int array) =
    for x in items do
        ignore (Array.length items)

let seqLength (items: int seq) =
    for x in items do
        ignore (Seq.length items)

let qualified (items: int list) =
    for x in items do
        ignore (Microsoft.FSharp.Collections.List.length items)

let functionValue (groups: int list list) =
    for x in groups do
        ignore (List.map List.length groups)

let outsideLoop (items: int list) = List.length items

let length x = x

let userDefined (items: int list) =
    for x in items do
        ignore (length 1)
"""

        let rule = Rules.all |> List.find (fun item -> item.Name = "CountInLoopExpression")

        let properties = Map.empty

        let reportedLines =
            rule.Check analyzed properties
            |> List.map (fun violation -> violation.Location.StartLine)
            |> List.sort

        Assert.Equal<int list>([ 5; 9; 13; 17; 21 ], reportedLines)

    [<Fact>]
    let ``nested custom ruleset exclusions are inherited`` () =
        let loaded =
            match Rulesets.load [ fixture "nested-ruleset.xml" ] with
            | Ok value -> value
            | Error errors -> failwith (String.concat "; " errors)

        let names = loaded.Selections |> List.map (fun selection -> selection.Name)
        Assert.DoesNotContain("ShortClassName", names)
        Assert.DoesNotContain("LongClassName", names)
        Assert.Contains("LongVariable", names)

    [<Fact>]
    let ``access modified types and multiline parameter roles are modeled`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "edge-cases.fs" ] [ "controversial" ] Json)

        Assert.Empty(result.Report.Errors)

        Assert.Contains(
            result.Report.Violations,
            fun violation ->
                violation.RuleName = "CamelCaseClassName"
                && violation.Description.Contains("privateThing", StringComparison.Ordinal)
        )

    [<Fact>]
    let ``strict mode restores declaration suppressions`` () =
        let normal =
            Engine.run "0.1.0" (options [ fixture "suppressed.fs" ] [ "design" ] Json)

        let strict =
            Engine.run
                "0.1.0"
                { options [ fixture "suppressed.fs" ] [ "design" ] Json with
                    Strict = true }

        Assert.Empty(normal.Report.Errors)
        Assert.Empty(normal.Report.Violations)
        Assert.Contains(strict.Report.Violations, fun violation -> violation.RuleName = "GlobalVariable")

    [<Fact>]
    let ``pattern and generic parameter syntax stays out of naming findings`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "pattern-parameters.fs" ] [ "controversial" ] Json)

        Assert.Empty(result.Report.Errors)
        Assert.Empty(result.Report.Violations)

    [<Fact>]
    let ``unused formal parameters respect shadowed lexical bindings`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "shadowed-bindings.fs" ] [ "unusedcode" ] Json)

        Assert.Empty(result.Report.Errors)

        Assert.Contains(
            result.Report.Violations,
            fun violation ->
                violation.RuleName = "UnusedFormalParameter"
                && violation.Location.StartLine = 3
                && violation.Description.Contains("'value'", StringComparison.Ordinal)
        )

        Assert.DoesNotContain(
            result.Report.Violations,
            fun violation -> violation.RuleName = "UnusedFormalParameter" && violation.Location.StartLine = 4
        )

    [<Fact>]
    let ``primary constructors contribute their parameter groups`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "constructor.fs" ] [ fixture "constructor-ruleset.xml" ] Json)

        Assert.Empty(result.Report.Errors)

        Assert.Contains(
            result.Report.Violations,
            fun violation ->
                violation.RuleName = "ExcessiveParameterList"
                && violation.Description.Contains("Parameter count 2", StringComparison.Ordinal)
        )

    [<Fact>]
    let ``multiline primary constructors contribute their parameter groups`` () =
        let workspace = Directory.CreateTempSubdirectory("messfsharp-issue-62-")

        try
            let sourcePath = Path.Combine(workspace.FullName, "issue-62.fs")

            File.WriteAllText(
                sourcePath,
                """module MultilineConstructor

type Service
    (
        first: int,
        second: int
    ) =
    member _.Run() = first + second
"""
            )

            let result =
                Engine.run "0.1.0" (options [ sourcePath ] [ fixture "constructor-ruleset.xml" ] Json)

            Assert.Empty(result.Report.Errors)

            Assert.Contains(
                result.Report.Violations,
                fun violation ->
                    violation.RuleName = "ExcessiveParameterList"
                    && violation.Description = "Parameter count 2 exceeds maximum 1."
            )
        finally
            workspace.Delete(true)

    [<Fact>]
    let ``type extensions do not contribute primary constructors`` () =
        let analyzed =
            analyzeSource
                """module TypeExtensions

type Service = class end

type Service with
    member _.Run() = 42
"""

        Assert.DoesNotContain(analyzed.Declarations, fun declaration -> declaration.Kind = Constructor)

    [<Fact>]
    let ``exit expressions are token based rather than text based`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "exit-cases.fs" ] [ fixture "exit-ruleset.xml" ] Json)

        Assert.Empty(result.Report.Errors)

        Assert.Equal(
            2,
            result.Report.Violations
            |> List.filter (fun violation -> violation.RuleName = "ExitExpression")
            |> List.length
        )

    [<Fact>]
    let ``exit expressions distinguish definitions member calls and idiomatic process exits`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "issue-33-exit-cases.fs" ] [ fixture "exit-ruleset.xml" ] Json)

        Assert.Empty(result.Report.Errors)

        let exitViolations =
            result.Report.Violations
            |> List.filter (fun violation -> violation.RuleName = "ExitExpression")

        Assert.Equal<int list>(
            [ 14; 15; 16; 17 ],
            exitViolations |> List.map (fun violation -> violation.Location.StartLine)
        )

    [<Fact>]
    let ``double-backtick identifiers with spaces are scanned and reference counted`` () =
        let analyzed =
            analyzeSource
                """module TestUnused
let calculate () =
    let ``my count`` = 1
    let result = ``my count`` + 1
    result
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "UnusedLocalVariable")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]
    let ``verbatim string with trailing backslash does not swallow subsequent tokens`` () =
        let analyzed =
            analyzeSource
                """module TestVerbatim
let dir = @"C:\temp\"
let mutable count = 0
count <- 1
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "GlobalVariable")
        let violations = rule.Check analyzed properties
        Assert.NotEmpty(violations)

    [<Fact>]
    let ``pattern match cases returning unit after try are not reported as empty handlers`` () =
        let analyzed =
            analyzeSource
                """module Sample

let run status =
    try
        printfn "working"
    finally
        printfn "cleaning"

    match status
    with
    | None -> ()
    | Some value -> printfn "%A" value
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "EmptyCatchBlock")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]
    let ``pattern match cases returning unit after try with are not reported as empty handlers`` () =
        let analyzed =
            analyzeSource
                """module Sample

let run status =
    try
        printfn "working"
    with
    | _ -> printfn "failed"

    match status
    with
    | None -> ()
    | Some value -> printfn "%A" value
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "EmptyCatchBlock")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]
    let ``unit match clauses nested inside try bodies are not reported as empty handlers`` () =
        let analyzed =
            analyzeSource
                """module Sample

let run status =
    try
        match status
        with
        | None -> ()
        | Some value -> printfn "%A" value
    with
    | _ -> ()
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "EmptyCatchBlock")
        let violations = rule.Check analyzed properties
        Assert.Single(violations) |> ignore
        Assert.Equal(10, violations[0].Location.StartLine)

    [<Fact>]
    let ``unit exception handler clauses inside try with are still reported`` () =
        let analyzed =
            analyzeSource
                """module Sample

let run status =
    try
        printfn "working"
    with
    | _ -> ()
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "EmptyCatchBlock")
        let violations = rule.Check analyzed properties

        Assert.Contains(violations, fun violation -> violation.Location.StartLine = 7)

    [<Fact>]
    let ``empty catch block reports handlers whose body is only unit after a block comment`` () =
        let result =
            Engine.run
                "0.1.0"
                { Defaults.analysisOptions with
                    Paths = [ fixture "issue-70-empty-catch-block-comment.fs" ]
                    Rulesets = [ "design" ]
                    Format = Json
                    Only = [ "EmptyCatchBlock" ] }

        Assert.Empty(result.Report.Errors)
        Assert.Equal(2, result.ExitCode)

        let catchLines =
            result.Report.Violations
            |> List.filter (fun violation -> violation.RuleName = "EmptyCatchBlock")
            |> List.map (fun violation -> violation.Location.StartLine)

        Assert.Equal<int list>([ 6; 15; 22 ], catchLines)

    [<Fact>]
    let ``empty catch block does not report handlers with statements after unit`` () =
        let analyzed =
            analyzeSource
                """module Sample

let run () =
    try
        printfn "attempt"
    with
    | ex ->
        ()
        printfn "Caught exception: %O" ex
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "EmptyCatchBlock")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]
    let ``empty catch block reports empty handlers behind multiline pattern or when guard`` () =
        let analyzed =
            analyzeSource
                """module Sample

let run () =
    try
        printfn "attempt"
    with
    | :? System.IO.IOException
        when true ->
        ()
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "EmptyCatchBlock")
        let violations = rule.Check analyzed properties
        Assert.Single(violations) |> ignore
        Assert.Equal(7, violations[0].Location.StartLine)

    [<Fact>]
    let ``empty catch block does not report non-empty handlers behind multiline pattern or when guard`` () =
        let analyzed =
            analyzeSource
                """module Sample

let run () =
    try
        printfn "attempt"
    with
    | :? System.IO.IOException
        when true ->
        printfn "Failed IO"
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "EmptyCatchBlock")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]
    let ``empty catch block correctly classifies handlers across multiline clauses and statements after unit`` () =
        let result =
            Engine.run
                "0.1.0"
                { Defaults.analysisOptions with
                    Paths = [ fixture "issue-106-empty-catch-block.fs" ]
                    Rulesets = [ "design" ]
                    Format = Json
                    Only = [ "EmptyCatchBlock" ] }

        Assert.Empty(result.Report.Errors)
        Assert.Equal(2, result.ExitCode)

        let catchLines =
            result.Report.Violations
            |> List.filter (fun violation -> violation.RuleName = "EmptyCatchBlock")
            |> List.map (fun violation -> violation.Location.StartLine)

        Assert.Equal<int list>([ 13; 30 ], catchLines)

    [<Fact>]
    let ``interpolated string holes are scanned and referenced bindings are not unused`` () =
        let analyzed =
            analyzeSource
                """module TestInterpolated
let greet (name: string) =
    let prefix = "Hello"
    printfn $"{prefix} {name}"
"""

        let selectionParam = Map.empty

        let ruleParam = Rules.all |> List.find (fun r -> r.Name = "UnusedFormalParameter")
        let violationsParam = ruleParam.Check analyzed selectionParam
        Assert.Empty(violationsParam)

        let selectionLocal = Map.empty

        let ruleLocal = Rules.all |> List.find (fun r -> r.Name = "UnusedLocalVariable")
        let violationsLocal = ruleLocal.Check analyzed selectionLocal
        Assert.Empty(violationsLocal)

    [<Fact>]
    let ``extended interpolated string holes are scanned and referenced bindings are not unused`` () =
        let sourceText =
            "module TestExtendedInterpolated\n"
            + "let greet (name: string) =\n"
            + "    let prefix = \"Hello\"\n"
            + "    printfn $$\"\"\"{{prefix}} {{name}}\"\"\"\n"

        let analyzed = analyzeSource sourceText

        let selectionParam = Map.empty

        let ruleParam = Rules.all |> List.find (fun r -> r.Name = "UnusedFormalParameter")
        let violationsParam = ruleParam.Check analyzed selectionParam
        Assert.Empty(violationsParam)

        let selectionLocal = Map.empty

        let ruleLocal = Rules.all |> List.find (fun r -> r.Name = "UnusedLocalVariable")
        let violationsLocal = ruleLocal.Check analyzed selectionLocal
        Assert.Empty(violationsLocal)

        // Acceptance criteria: Identifiers inside extended interpolation holes are counted as references by referenceCountFor
        Assert.True(analyzed.ReferenceCounts.["prefix"] >= 1)
        Assert.True(analyzed.ReferenceCounts.["name"] >= 1)

    [<Fact>]
    let ``scanner recognizes extended interpolation identifiers in triple-quoted and single-quoted strings`` () =
        let sourceTriple =
            { FullPath = "test.fs"
              Kind = Implementation
              Text = "let _ = $$\"\"\"{{prefix}} {{name}}\"\"\""
              Lines = [| "let _ = $$\"\"\"{{prefix}} {{name}}\"\"\"" |] }

        let tokensTriple = Scanner.scan sourceTriple

        let idTokensTriple =
            tokensTriple
            |> Array.filter (fun t -> t.Kind = Identifier)
            |> Array.map (fun t -> t.Text)

        Assert.Contains("prefix", idTokensTriple)
        Assert.Contains("name", idTokensTriple)

        let sourceSingle =
            { FullPath = "test.fs"
              Kind = Implementation
              Text = "let _ = $$\"{{prefix}} {{name}}\""
              Lines = [| "let _ = $$\"{{prefix}} {{name}}\"" |] }

        let tokensSingle = Scanner.scan sourceSingle

        let idTokensSingle =
            tokensSingle
            |> Array.filter (fun t -> t.Kind = Identifier)
            |> Array.map (fun t -> t.Text)

        Assert.Contains("prefix", idTokensSingle)
        Assert.Contains("name", idTokensSingle)

    [<Fact>]
    let ``scanner preserves single braces in extended interpolation literal text`` () =
        let source =
            { FullPath = "test.fs"
              Kind = Implementation
              Text = "let json = $$\"\"\"{ \"title\": {{title}}, \"count\": 42 }\"\"\""
              Lines = [| "let json = $$\"\"\"{ \"title\": {{title}}, \"count\": 42 }\"\"\"" |] }

        let tokens = Scanner.scan source

        let idTokens =
            tokens
            |> Array.filter (fun t -> t.Kind = Identifier)
            |> Array.map (fun t -> t.Text)

        Assert.Contains("title", idTokens)
        Assert.DoesNotContain("count", idTokens)

    [<Fact>]
    let ``scanner handles triple dollar extended interpolation and verbatim prefixes`` () =
        let sourceReal3 =
            { FullPath = "test.fs"
              Kind = Implementation
              Text = "let _ = $$$ \"\"\"".Replace(" ", "") + "{{{payload}}}\"\"\""
              Lines = [| "let _ = $$$ \"\"\"".Replace(" ", "") + "{{{payload}}}\"\"\"" |] }

        let tokens3 = Scanner.scan sourceReal3

        let idTokens3 =
            tokens3
            |> Array.filter (fun t -> t.Kind = Identifier)
            |> Array.map (fun t -> t.Text)

        Assert.Contains("payload", idTokens3)

        let sourceVerbatimDollar =
            { FullPath = "test.fs"
              Kind = Implementation
              Text = "let _ = @$$\"{{path}}\""
              Lines = [| "let _ = @$$\"{{path}}\"" |] }

        let tokensV = Scanner.scan sourceVerbatimDollar

        let idTokensV =
            tokensV
            |> Array.filter (fun t -> t.Kind = Identifier)
            |> Array.map (fun t -> t.Text)

        Assert.Contains("path", idTokensV)

        let sourceDollarVerbatim =
            { FullPath = "test.fs"
              Kind = Implementation
              Text = "let _ = $$@\"{{dir}}\""
              Lines = [| "let _ = $$@\"{{dir}}\"" |] }

        let tokensDV = Scanner.scan sourceDollarVerbatim

        let idTokensDV =
            tokensDV
            |> Array.filter (fun t -> t.Kind = Identifier)
            |> Array.map (fun t -> t.Text)

        Assert.Contains("dir", idTokensDV)

    [<Fact>]
    let ``scanner keeps doubled quotes inside verbatim extended strings`` () =
        for line in [| "let _ = $$@\"a\"\"b\" + y"; "let _ = @$$\"a\"\"b\" + y" |] do
            let source =
                { FullPath = "test.fs"
                  Kind = Implementation
                  Text = line
                  Lines = [| line |] }

            let tokens = Scanner.scan source

            let identifiers =
                tokens
                |> Array.filter (fun token -> token.Kind = Identifier)
                |> Array.map (fun token -> token.Text)

            Assert.Contains("y", identifiers)

            Assert.True(
                tokens
                |> Array.pairwise
                |> Array.forall (fun (left, right) -> left.Line <> right.Line || left.EndColumn <= right.Column)
            )

    [<Fact>]
    let ``scanner ignores braces inside interpolation expression literals`` () =
        let line = "let _ = $$\"{{ \"{\" + value }}\""

        let source =
            { FullPath = "test.fs"
              Kind = Implementation
              Text = line
              Lines = [| line |] }

        let identifiers =
            Scanner.scan source
            |> Array.filter (fun token -> token.Kind = Identifier)
            |> Array.map (fun token -> token.Text)

        Assert.Contains("value", identifiers)

    [<Fact>]
    let ``scanner scans unicode hex and decimal character literals as CharacterLiteral`` () =
        let source =
            { FullPath = "test.fs"
              Kind = Implementation
              Text =
                "let a = '\\u0041'\nlet b = '\\U00000041'\nlet c = '\\xFF'\nlet d = '\\123'\nlet e = '\\n'\nlet f = 'z'\nlet g = '\\\''\nlet h = '\\\\'"
              Lines =
                [| "let a = '\\u0041'"
                   "let b = '\\U00000041'"
                   "let c = '\\xFF'"
                   "let d = '\\123'"
                   "let e = '\\n'"
                   "let f = 'z'"
                   "let g = '\\\''"
                   "let h = '\\\\'" |] }

        let tokens = Scanner.scan source

        let charTokens =
            tokens
            |> Array.filter (fun t -> t.Kind = CharacterLiteral)
            |> Array.map (fun t -> t.Text)

        Assert.Equal<string[]>(
            [| "'\\u0041'"
               "'\\U00000041'"
               "'\\xFF'"
               "'\\123'"
               "'\\n'"
               "'z'"
               "'\\\''"
               "'\\\\'" |],
            charTokens
        )

        let bogusTokens =
            tokens
            |> Array.filter (fun t -> t.Text = "\\" || (t.Text.Contains("'") && t.Kind <> CharacterLiteral))
            |> Array.map (fun t -> sprintf "%A:%s" t.Kind t.Text)

        Assert.Empty(bogusTokens)

    [<Fact>]
    let ``scanner continues to distinguish generic type parameters from character literals`` () =
        let source =
            { FullPath = "test.fs"
              Kind = Implementation
              Text = "type Container<'T, 'Item> = { Value: 'T; Other: 'Item }"
              Lines = [| "type Container<'T, 'Item> = { Value: 'T; Other: 'Item }" |] }

        let tokens = Scanner.scan source

        let idTokens =
            tokens
            |> Array.filter (fun t -> t.Kind = Identifier)
            |> Array.map (fun t -> t.Text)

        Assert.Contains("'T", idTokens)
        Assert.Contains("'Item", idTokens)

        let charTokens = tokens |> Array.filter (fun t -> t.Kind = CharacterLiteral)

        Assert.Empty(charTokens)

    [<Fact>]
    let ``scanner maps compiler keywords with source ranges`` () =
        let source =
            { FullPath = "test.fs"
              Kind = Signature
              Text = "sig global fixed mod"
              Lines = [| "sig global fixed mod" |] }

        let tokens = Scanner.scan source

        Assert.Equal<(SyntaxTokenKind * string * int * int * int * int)[]>(
            [| (Keyword, "sig", 1, 1, 1, 4)
               (Keyword, "global", 1, 5, 1, 11)
               (Keyword, "fixed", 1, 12, 1, 17)
               (Keyword, "mod", 1, 18, 1, 21) |],
            tokens
            |> Array.map (fun token -> token.Kind, token.Text, token.Line, token.Column, token.EndLine, token.EndColumn)
        )

    [<Fact>]
    let ``duplicated array key ignores commas in map entry values`` () =
        let analyzed =
            analyzeSource
                """module TestMap
let myMap =
    Map.ofList
        [ "first", (1, "shared")
          "second", (1, "different") ]
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "DuplicatedArrayKey")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]
    let ``duplicated array key ignores multiline tuple values in single entry map`` () =
        let analyzed =
            analyzeSource
                """module TestMap
let myMap =
    Map.ofList
        [ 1,
          (1, 2) ]
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "DuplicatedArrayKey")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]
    let ``duplicated array key ignores semicolons in string literals`` () =
        let analyzed =
            analyzeSource
                """module TestMap
let myMap =
    Map.ofList
        [ 1, "item; 1, other" ]
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "DuplicatedArrayKey")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]
    let ``duplicated array key detects genuine duplicate keys in list literal`` () =
        let analyzed =
            analyzeSource
                """module TestMap
let myMap = Map.ofList [ "a", 1; "a", 2 ]
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "DuplicatedArrayKey")
        let violations = rule.Check analyzed properties
        Assert.Single(violations) |> ignore

    [<Fact>]
    let ``duplicated array key detects genuine duplicate keys across lines`` () =
        let analyzed =
            analyzeSource
                """module TestMap
let myMap =
    Map.ofList
        [ "a", 1
          "a", 2 ]
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "DuplicatedArrayKey")
        let violations = rule.Check analyzed properties
        Assert.Single(violations) |> ignore

    [<Fact>]
    let ``duplicated array key keeps entries after nested brackets`` () =
        let analyzed =
            analyzeSource
                """module TestMap
let nestedList =
    Map.ofList
        [ "dup", [ 1 ]
          "dup", [ 2 ] ]

let nestedArray =
    Map.ofArray
        [| "dup", [| 1 |]
           "dup", [| 2 |] |]

let indexedValue =
    let values = [| 1; 2 |]
    Map.ofList
        [ "dup", values.[0]
          "dup", values.[1] ]

let dictionary =
    dict
        [ "dup", [| 1 |]
          "dup", [| 2 |] ]
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "DuplicatedArrayKey")
        let violations = rule.Check analyzed properties

        Assert.Equal(4, violations.Length)

        Assert.Equal<int list>(
            [ 3; 8; 14; 19 ],
            violations
            |> List.map (fun violation -> violation.Location.StartLine)
            |> List.sort
        )

    [<Fact>]
    let ``duplicated array key ignores nested collections containing semicolons`` () =
        let analyzed =
            analyzeSource
                """module TestMap
let myMap =
    Map.ofList
        [ 1, [ "first; nested"; "second" ]
          2, [ "third; item" ] ]
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "DuplicatedArrayKey")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]
    let ``duplicated array key detects duplicate KeyValuePair entries in Dictionary constructor`` () =
        let analyzed =
            analyzeSource
                """module TestDictionary
open System.Collections.Generic

let duplicates =
    Dictionary<string, int>(
        [ KeyValuePair<string, int>("same", 1)
          KeyValuePair<string, int>("same", 2) ])
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "DuplicatedArrayKey")
        let violations = rule.Check analyzed properties
        Assert.Single(violations) |> ignore

    [<Fact>]
    let ``duplicated array key detects duplicate KeyValuePair entries in qualified Dictionary constructor`` () =
        let analyzed =
            analyzeSource
                """module TestDictionary
open System.Collections.Generic

let duplicates =
    System.Collections.Generic.Dictionary<string, int>(
        [ System.Collections.Generic.KeyValuePair<string, int>("same", 1)
          System.Collections.Generic.KeyValuePair<string, int>("same", 2) ])
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "DuplicatedArrayKey")
        let violations = rule.Check analyzed properties
        Assert.Single(violations) |> ignore

    [<Fact>]
    let ``duplicated array key ignores distinct KeyValuePair entries in Dictionary constructor`` () =
        let analyzed =
            analyzeSource
                """module TestDictionary
open System.Collections.Generic

let distinct =
    Dictionary<string, int>(
        [ KeyValuePair<string, int>("first", 1)
          KeyValuePair<string, int>("second", 2) ])
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "DuplicatedArrayKey")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]
    let ``duplicated array key detects duplicate KeyValuePair.Create and new KeyValuePair entries`` () =
        let analyzed =
            analyzeSource
                """module Repro

open System.Collections.Generic

let d1 = dict [ KeyValuePair.Create("a", 1); KeyValuePair.Create("a", 2) ]
let d2 = dict [ new KeyValuePair<string, int>("b", 1); new KeyValuePair<string, int>("b", 2) ]
let d3 = Dictionary [ KeyValuePair.Create("c", 1); KeyValuePair.Create("c", 2) ]
let d4 = Dictionary [ new KeyValuePair<string, int>("d", 1); new KeyValuePair<string, int>("d", 2) ]
let d5 = dict [ System.Collections.Generic.KeyValuePair.Create<string, int>("e", 1); KeyValuePair.Create("e", 2) ]
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "DuplicatedArrayKey")
        let violations = rule.Check analyzed properties
        Assert.Equal<int list>([ 5; 6; 7; 8; 9 ], violations |> List.map (fun v -> v.Location.StartLine) |> List.sort)

    [<Fact>]
    let ``duplicated array key ignores distinct KeyValuePair.Create and new KeyValuePair entries`` () =
        let analyzed =
            analyzeSource
                """module Repro

open System.Collections.Generic

let d1 = dict [ KeyValuePair.Create("a", 1); KeyValuePair.Create("b", 2) ]
let d2 = Dictionary [ new KeyValuePair<string, int>("a", 1); new KeyValuePair<string, int>("b", 2) ]
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "DuplicatedArrayKey")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]
    let ``duplicated array key detects duplicate keys in direct Map constructor invocations`` () =
        let analyzed =
            analyzeSource
                """module Repro

let m1 = Map [ ("a", 1); ("a", 2) ]
let m2 = Map [ "b", 1; "b", 2 ]
let m3 = Map([ ("c", 1); ("c", 2) ])
let m4 = new Map<string, int>([ ("d", 1); ("d", 2) ])
let m5 = Map [| ("e", 1); ("e", 2) |]
let m6 = Microsoft.FSharp.Collections.Map [ ("f", 1); ("f", 2) ]
let m7 = [ ("g", 1); ("g", 2) ] |> Map
let m8 = Map <| [ ("h", 1); ("h", 2) ]
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "DuplicatedArrayKey")
        let violations = rule.Check analyzed properties

        Assert.Equal<int list>(
            [ 3; 4; 5; 6; 7; 8; 9; 10 ],
            violations
            |> List.map (fun violation -> violation.Location.StartLine)
            |> List.sort
        )

    [<Fact>]
    let ``duplicated array key ignores distinct keys and Map type annotations`` () =
        let analyzed =
            analyzeSource
                """module Repro

let m1 = Map [ ("a", 1); ("b", 2) ]
let m2: Map<string, int> = Map.empty
let m3 = Map.ofList [ ("c", 1); ("d", 2) ]
let f (m: Map<string, int>) = [ ("e", 1); ("e", 2) ]
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "DuplicatedArrayKey")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]
    let ``duplicated array key detects duplicate keys in piped and backward-applied constructions`` () =
        let analyzed =
            analyzeSource
                """module TestMap
let forwardMap = [ ("a", 1); ("a", 2) ] |> Map.ofList
let forwardDict = [ ("a", 1); ("a", 2) ] |> dict
let forwardSeq = [ ("a", 1); ("a", 2) ] |> Map.ofSeq
let backwardMap = Map.ofList <| [ ("a", 1); ("a", 2) ]
let backwardDict = dict <| [ ("a", 1); ("a", 2) ]
let forwardArray = [| ("a", 1); ("a", 2) |] |> Map.ofArray
let multiline =
    [ "a", 1
      "a", 2 ]
    |> Map.ofList
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "DuplicatedArrayKey")
        let violations = rule.Check analyzed properties

        Assert.Equal<int list>(
            [ 2; 3; 4; 5; 6; 7; 9 ],
            violations
            |> List.map (fun violation -> violation.Location.StartLine)
            |> List.sort
        )

    [<Fact>]
    let ``duplicated array key detects duplicate keys in readOnlyDict constructions`` () =
        let analyzed =
            analyzeSource
                """module TestMap
let unqualified = readOnlyDict [ ("a", 1); ("a", 2) ]
let qualified = Microsoft.FSharp.Core.ExtraTopLevelOperators.readOnlyDict [ ("a", 1); ("a", 2) ]
let partlyQualified = ExtraTopLevelOperators.readOnlyDict [ ("a", 1); ("a", 2) ]
let qualifiedDict = ExtraTopLevelOperators.dict [ ("a", 1); ("a", 2) ]
let piped = [ ("a", 1); ("a", 2) ] |> ExtraTopLevelOperators.readOnlyDict
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "DuplicatedArrayKey")
        let violations = rule.Check analyzed properties

        Assert.Equal<int list>(
            [ 2; 3; 4; 5; 6 ],
            violations
            |> List.map (fun violation -> violation.Location.StartLine)
            |> List.sort
        )

    [<Fact>]
    let ``duplicated array key ignores readOnlyDict with distinct keys and member access`` () =
        let analyzed =
            analyzeSource
                """module TestMap
let distinct = readOnlyDict [ ("a", 1); ("b", 2) ]
let memberAccess = x.readOnlyDict [ ("a", 1); ("a", 2) ]
let otherModule = Other.readOnlyDict [ ("a", 1); ("a", 2) ]
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "DuplicatedArrayKey")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]
    let ``duplicated array key ignores piped lists that are not the constructor input`` () =
        let analyzed =
            analyzeSource
                """module TestMap
let distinct = [ ("a", 1); ("b", 2) ] |> Map.ofList
let transformed = [ ("a", 1); ("a", 2) ] |> List.map id |> Map.ofList
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "DuplicatedArrayKey")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]


    let ``static access ignores open directives`` () =
        let analyzed =
            analyzeSource
                """module TestStatic
open System.Collections.Generic
open System.Text.Json

let run () = 42
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "StaticAccess")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]
    let ``static access does not flag namespace declarations`` () =
        let analyzed =
            analyzeSource
                """namespace System.Collections.Specialized

module Helpers =
    let run () = 42
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "StaticAccess")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]
    let ``static access does not flag module declarations`` () =
        let analyzed =
            analyzeSource
                """module Microsoft.FSharp.Utilities

let run () = 42
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "StaticAccess")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]
    let ``static access does not flag type annotations on parameters return types and bindings`` () =
        let analyzed =
            analyzeSource
                """module TestAnnotations
let processItems (items: System.Collections.Generic.List<int>) = items.Count
let loadReader () : System.IO.StreamReader = failwith "no"
let cache: System.Collections.Concurrent.ConcurrentDictionary<string, int> = failwith "no"
let nested: System.Collections.Generic.List<System.Collections.Generic.Queue<int>> = failwith "no"
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "StaticAccess")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]
    let ``static access does not flag attribute applications`` () =
        let analyzed =
            analyzeSource
                """module TestAttributes
[<System.Diagnostics.CodeAnalysis.SuppressMessage("Category", "CheckId")>]
let suppressed () = 42

[<System.Diagnostics.CodeAnalysis.SuppressMessage("Category", "CheckId")>]
[<System.Diagnostics.CodeAnalysis.SuppressMessage("Category", "OtherCheckId")>]
let alsoSuppressed () = 43
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "StaticAccess")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]
    let ``static access suppression attributes do not leave unsuppressable violations`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "static-access-suppressed.fs" ] [ "cleancode" ] Json)

        Assert.Empty(result.Report.Errors)

        Assert.DoesNotContain(result.Report.Violations, fun violation -> violation.RuleName = "StaticAccess")

    [<Fact>]
    let ``static access does not flag type abbreviations interface implementations and inheritance`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "issue-107-static-access-type-positions.fs" ] [ "cleancode" ] Json)

        Assert.Empty(result.Report.Errors)

        let sourceLines =
            File.ReadAllLines(fixture "issue-107-static-access-type-positions.fs")

        let flagged =
            result.Report.Violations
            |> List.filter (fun violation -> violation.RuleName = "StaticAccess")
            |> List.map (fun violation -> sourceLines[violation.Location.StartLine - 1].Trim())
            |> List.sort

        Assert.Equal<string list>(
            [ "let now () = System.DateTime.UtcNow"
              "let read () = System.IO.File.ReadAllText(\"input.txt\")" ],
            flagged
        )

    [<Fact>]
    let ``static access does not flag upcasts type constraints union payloads and object expressions`` () =
        let result =
            Engine.run
                "0.1.0"
                (options [ fixture "issue-189-static-access-upcasts-constraints-payloads.fs" ] [ "cleancode" ] Json)

        Assert.Empty(result.Report.Errors)

        let sourceLines =
            File.ReadAllLines(fixture "issue-189-static-access-upcasts-constraints-payloads.fs")

        let flagged =
            result.Report.Violations
            |> List.filter (fun violation -> violation.RuleName = "StaticAccess")
            |> List.map (fun violation -> sourceLines[violation.Location.StartLine - 1].Trim())
            |> List.sort

        Assert.Equal<string list>(
            [ "let builder () = new System.Text.StringBuilder()"
              "let now () = System.DateTime.UtcNow" ],
            flagged
        )

    [<Fact>]
    let ``static access still flags static member and property invocations`` () =
        let analyzed =
            analyzeSource
                """module TestStaticAccess
let now () = System.DateTime.UtcNow
let read () = System.IO.File.ReadAllText("input.txt")
let annotated (value: int) = value
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "StaticAccess")
        let violations = rule.Check analyzed properties
        Assert.Equal(2, violations |> List.length)

        Assert.Equal(
            2,
            violations
            |> List.map (fun violation -> violation.Location.StartLine)
            |> List.distinct
            |> List.length
        )

    [<Fact>]
    let ``boolean argument flag does not treat if text in comments and strings as control flow`` () =
        let result =
            Engine.run
                "0.1.0"
                { Defaults.analysisOptions with
                    Paths = [ fixture "issue-63-boolean-if-text.fs" ]
                    Rulesets = [ "cleancode" ]
                    Format = Json
                    Only = [ "BooleanArgumentFlag" ] }

        Assert.Empty(result.Report.Errors)

        let flagLines =
            result.Report.Violations
            |> List.filter (fun violation -> violation.RuleName = "BooleanArgumentFlag")
            |> List.map (fun violation -> violation.Location.StartLine)

        Assert.Equal<int list>([ 15 ], flagLines)

    [<Fact>]
    let ``boolean argument flag requires the parameter in a branching condition`` () =
        let result =
            Engine.run
                "0.1.0"
                { Defaults.analysisOptions with
                    Paths = [ fixture "issue-109-boolean-argument-flag.fs" ]
                    Rulesets = [ "cleancode" ]
                    Format = Json
                    Only = [ "BooleanArgumentFlag" ] }

        Assert.Empty(result.Report.Errors)

        let sourceLines = File.ReadAllLines(fixture "issue-109-boolean-argument-flag.fs")

        let flagged =
            result.Report.Violations
            |> List.filter (fun violation -> violation.RuleName = "BooleanArgumentFlag")
            |> List.map (fun violation -> sourceLines[violation.Location.StartLine - 1].Trim())
            |> List.sort

        Assert.Equal<string list>(
            [ "let elifCondition (count: int) (item: bool) ="
              "let ifCondition (item: bool) = if item then 1 else 0"
              "let matchTarget (item: bool) =" ],
            flagged
        )

    [<Fact>]
    let ``boolean argument flag does not match unanchored substring use in words like isUser or paused`` () =
        let analyzed =
            analyzeSource
                """module TestFlags
type Account =
    member this.Update(isUser: bool, isPaused: bool) = ()
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "BooleanArgumentFlag")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]
    let ``else expression treats exit as unconditional termination`` () =
        let analyzed =
            analyzeSource
                """module TestElseExit
let f x =
    if x < 0 then
        exit 1
    else
        x

let g x =
    if x < 0 then
        exit(1)
    else
        x

let h (runner: Runner) x =
    if x < 0 then
        runner.exit 1
    else
        x
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "ElseExpression")

        let elseLines =
            rule.Check analyzed properties
            |> List.map (fun violation -> violation.Location.StartLine)

        Assert.Equal<int list>([ 5; 11 ], elseLines)

    [<Fact>]
    let ``else expression does not flag outer else when only nested branch terminates`` () =
        let analyzed =
            analyzeSource
                """module TestElse
let check (a: bool) (b: bool) =
    if a then
        if b then
            failwith "nested termination"
        printfn "continuing outer then branch"
    else
        printfn "outer else branch"
"""

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "ElseExpression")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]
    let ``else expression does not treat string literals or comments as terminating`` () =
        let result =
            Engine.run
                "0.1.0"
                { Defaults.analysisOptions with
                    Paths = [ fixture "issue-34-else-string.fs" ]
                    Rulesets = [ "cleancode" ]
                    Format = Json
                    Only = [ "ElseExpression" ] }

        Assert.Empty(result.Report.Errors)

        let elseLines =
            result.Report.Violations
            |> List.filter (fun violation -> violation.RuleName = "ElseExpression")
            |> List.map (fun violation -> violation.Location.StartLine)

        Assert.Equal<int list>([ 39; 46; 53; 56 ], elseLines)

    [<Fact>]
    let ``attributes on the declaration line itself are collected`` () =
        // F# only allows same-line attributes on module-level let bindings when
        // nothing follows them in the module body, so each case is a minimal source.
        let literalDeclaration =
            analyzeSource
                """module TestSameLineLiteral
[<Literal>] let MAX_SIZE = 10
"""

        Assert.True(
            (literalDeclaration.Declarations
             |> List.find (fun declaration -> declaration.Name = "MAX_SIZE"))
                .IsLiteral
        )

        let compilerGeneratedDeclaration =
            analyzeSource
                """module TestSameLineCompilerGenerated
[<CompilerGenerated>] let generated = 2
"""

        Assert.True(
            (compilerGeneratedDeclaration.Declarations
             |> List.find (fun declaration -> declaration.Name = "generated"))
                .IsCompilerGenerated
        )

        let suppressedDeclaration =
            analyzeSource
                """module TestSameLineSuppression
open System.Diagnostics.CodeAnalysis

type Handler() =
    [<SuppressMessage("messfsharp", "LongMethod")>] member this.SuppressedMethod() = 1
    member this.PlainMethod() = 2
"""

        Assert.Equal<string>(
            Set.ofList [ "LongMethod" ],
            (suppressedDeclaration.Declarations
             |> List.find (fun declaration -> declaration.Name = "SuppressedMethod"))
                .SuppressedRules
        )

        let multilineDeclaration =
            analyzeSource
                """module TestMultilineAttributes
open System.Diagnostics.CodeAnalysis

[<SuppressMessage("messfsharp", "ShortVariable")>]
[<Literal>]
let bothLines = 3
"""

        let bothLines =
            multilineDeclaration.Declarations
            |> List.find (fun declaration -> declaration.Name = "bothLines")

        Assert.Equal<string>(Set.ofList [ "ShortVariable" ], bothLines.SuppressedRules)
        Assert.True(bothLines.IsLiteral)

    [<Fact>]
    let ``suppress message with arguments spanning multiple lines suppresses rule violation`` () =
        let analyzed =
            analyzeSource
                """module TestMultilineAttributeApplication
open System.Diagnostics.CodeAnalysis

[<SuppressMessage(
    "messfsharp",
    "ShortVariable")>]
let ab = 1
"""

        let ab =
            analyzed.Declarations |> List.find (fun declaration -> declaration.Name = "ab")

        Assert.Equal<string>(Set.ofList [ "ShortVariable" ], ab.SuppressedRules)

    [<Fact>]
    let ``literal attribute spanning multiple lines is detected`` () =
        let analyzed =
            analyzeSource
                """module TestMultilineLiteralAttribute
[<System.Diagnostics.CodeAnalysis.SuppressMessage(
    "messfsharp",
    "ShortVariable")>]
[<Literal>]
let ab = 1
"""

        let ab =
            analyzed.Declarations |> List.find (fun declaration -> declaration.Name = "ab")

        Assert.True(ab.IsLiteral)

    [<Fact>]
    let ``suppress message on let binding with preceding attribute suppresses rule violation`` () =
        let source =
            SourceFile.ofText
                "in-memory.fs"
                Implementation
                """module TestSuppression
open System.Diagnostics.CodeAnalysis

[<SuppressMessage("messfsharp", "ShortVariable")>]
let v = 1
"""

        match Engine.analyzeSource false namingSelections source with
        | Error errors -> failwithf "Expected analysis to succeed, got %A" errors
        | Ok violations -> Assert.Empty(violations)

    [<Fact>]
    let ``suppress message on the declaration line itself suppresses rule violation`` () =
        let source =
            SourceFile.ofText
                "in-memory.fs"
                Implementation
                """module TestSameLineSuppression
open System.Diagnostics.CodeAnalysis

[<SuppressMessage("messfsharp", "ShortVariable")>] let v = 1
"""

        match Engine.analyzeSource false namingSelections source with
        | Error errors -> failwithf "Expected analysis to succeed, got %A" errors
        | Ok violations -> Assert.Empty(violations)

    [<Fact>]
    let ``suppress message with intervening comment or doc comment suppresses rule violation`` () =
        let source =
            SourceFile.ofText
                "in-memory.fs"
                Implementation
                """module TestCommentSuppression
open System.Diagnostics.CodeAnalysis

[<SuppressMessage("messfsharp", "ShortVariable")>]
// explanatory comment
let v = 1

[<SuppressMessage("messfsharp", "ShortVariable")>]
/// XML doc comment
let w = 2
"""

        match Engine.analyzeSource false namingSelections source with
        | Error errors -> failwithf "Expected analysis to succeed, got %A" errors
        | Ok violations -> Assert.Empty(violations)

    [<Fact>]
    let ``strict analysis retains a suppressed finding and non-strict analysis drops it`` () =
        let source =
            SourceFile.ofText
                "in-memory.fs"
                Implementation
                """module TestStrictSuppression
open System.Diagnostics.CodeAnalysis

[<SuppressMessage("messfsharp", "ShortVariable")>]
let v = 1
"""

        let shortVariable violations =
            violations
            |> List.filter (fun violation ->
                violation.RuleName = "ShortVariable"
                && violation.Description.Contains("'v'", StringComparison.Ordinal))

        match Engine.analyzeSource false namingSelections source with
        | Error errors -> failwithf "Expected analysis to succeed, got %A" errors
        | Ok violations -> Assert.Empty(shortVariable violations)

        match Engine.analyzeSource true namingSelections source with
        | Error errors -> failwithf "Expected analysis to succeed, got %A" errors
        | Ok violations -> Assert.Single(shortVariable violations) |> ignore

    [<Fact>]
    let ``non-attribute non-comment source lines terminate attribute scan and prevent attribute leakage`` () =
        let source =
            """module TestAttributeLeakage
open System.Diagnostics.CodeAnalysis

[<SuppressMessage("messfsharp", "ShortVariable")>]
let allowed = 1

// comment before unsuppressed variable
let u = 2
"""

        let tempFile =
            Path.Combine(Path.GetTempPath(), $"messfsharp-suppress-{Guid.NewGuid()}.fs")

        try
            File.WriteAllText(tempFile, source)
            let result = Engine.run "0.1.0" (options [ tempFile ] [ "naming" ] Json)
            Assert.Empty(result.Report.Errors)
            let violation = Assert.Single(result.Report.Violations)
            Assert.Equal("ShortVariable", violation.RuleName)
            Assert.Contains("'u'", violation.Description)
        finally
            File.Delete(tempFile)

    [<Fact>]
    let ``preceding attributes with intervening comments are correctly parsed on declarations`` () =
        let analyzed =
            analyzeSource
                """module TestModelAttributesWithComments
open System.Diagnostics.CodeAnalysis

[<SuppressMessage("messfsharp", "ShortVariable")>]
// intervening comment
[<Literal>]
/// doc comment
let v = 1
"""

        let v = analyzed.Declarations |> List.find (fun d -> d.Name = "v")

        Assert.Equal<string>(Set.ofList [ "ShortVariable" ], v.SuppressedRules)
        Assert.True(v.IsLiteral)

    [<Fact>]
    let ``comments containing attribute syntax do not produce false positive attributes or suppressions`` () =
        let analyzed =
            analyzeSource
                """module TestCommentSyntaxNotAttributes
// [<Literal>]
// [<SuppressMessage("messfsharp", "ShortVariable")>]
let v = 1
"""

        let v = analyzed.Declarations |> List.find (fun d -> d.Name = "v")

        Assert.Empty(v.SuppressedRules)
        Assert.False(v.IsLiteral)

    [<Fact>]
    let ``attributed interface declarations resolve InterfaceType and IsInterface true`` () =
        let source =
            """module TestInterface
open System

[<Interface>]
type IGreeter =
    abstract member Greet: string -> string
"""

        let analyzed = analyzeSource source

        let typeDecl =
            analyzed.Declarations
            |> List.find (fun d -> d.Kind = Type && d.Name = "IGreeter")

        Assert.Equal(InterfaceType, typeDecl.TypeShape)
        Assert.True(typeDecl.IsInterface)
        Assert.False(typeDecl.IsClassLike)

    [<Fact>]
    let ``coupling between objects excludes comments string literals and own members`` () =
        let source =
            """module TestCoupling

type SimpleService() =
    // Note: Alpha Bravo Charlie Delta Echo Foxtrot Golf Hotel India Juliet Kilo Lima Mike
    (* MultiLine Doc: One Two Three Four Five Six Seven Eight Nine Ten Eleven Twelve *)
    let message = "November Oscar Papa Quebec Romeo Sierra Tango Uniform Victor Whiskey Xray Yankee Zulu"
    member this.FirstMethod() = message
    member this.SecondMethod() = ()
    member val FirstProperty = 1 with get, set
"""

        let analyzed = analyzeSource source

        let properties = Map.ofList [ "maximum", "13" ]

        let rule = Rules.all |> List.find (fun r -> r.Name = "CouplingBetweenObjects")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]
    let ``coupling between objects counts genuine external types and triggers when exceeding threshold`` () =
        let source =
            """module TestExternalCoupling

type ComplexService(
    dep1: IAlpha,
    dep2: IBravo,
    dep3: ICharlie,
    dep4: IDelta,
    dep5: IEcho,
    dep6: IFoxtrot,
    dep7: IGolf,
    dep8: IHotel,
    dep9: IIndia,
    dep10: IJuliet,
    dep11: IKilo,
    dep12: ILima,
    dep13: IMike,
    dep14: INovember) =

    member this.DoWork() = ()
"""

        let analyzed = analyzeSource source

        let properties = Map.ofList [ "maximum", "13" ]

        let rule = Rules.all |> List.find (fun r -> r.Name = "CouplingBetweenObjects")
        let violations = rule.Check analyzed properties
        Assert.Single(violations) |> ignore
        let v = violations.Head
        Assert.Equal("Coupling count 14 exceeds maximum 13.", v.Description)

    [<Fact>]
    let ``coupling between objects excludes built in primitives and fsharp core types`` () =
        let source =
            """module TestBuiltins

type BuiltinConsumer(
    a: int,
    b: string,
    c: bool,
    d: obj,
    e: char,
    f: byte,
    g: int16,
    h: int64,
    i: float,
    j: decimal,
    k: System.DateTime,
    l: System.Guid,
    m: System.TimeSpan,
    n: System.Exception,
    o: Option<int>,
    p: Result<int, string>,
    q: int list) =

    member this.Process() =
        let opt = Some 42
        let none = None
        let res = Ok "success"
        let err = Error "failure"
        let list = [ 1; 2; 3 ]
        let arr = [| 1; 2 |]
        let m = Map.empty<string, int>
        let s = Set.empty<int>
        ()
"""

        let analyzed = analyzeSource source

        let properties = Map.ofList [ "maximum", "0" ]

        let rule = Rules.all |> List.find (fun r -> r.Name = "CouplingBetweenObjects")
        let violations = rule.Check analyzed properties
        Assert.Empty(violations)

    [<Fact>]
    let ``boolean get method name does not flag non-boolean methods containing boolean literals or comments`` () =
        let analyzed =
            analyzeSource
                """module TestBooleanMethods
type Service =
    // Returns timeout in ms. Default is true in legacy config.
    member this.GetTimeout() : int =
        let useDefault = true
        if useDefault then 5000 else 1000

    member this.GetMessage() : string =
        "true"

    member this.GetTimeoutWithParam(flag: bool) : int =
        if flag then 5000 else 1000

    // Genuine boolean methods should still be flagged
    member this.GetIsValid() : bool =
        true

    member this.GetHasPermission() : Boolean =
        true

    abstract member GetEnabled: unit -> bool
"""

        let timeoutDecl =
            analyzed.Declarations |> List.find (fun d -> d.Name = "GetTimeout")

        let messageDecl =
            analyzed.Declarations |> List.find (fun d -> d.Name = "GetMessage")

        let paramDecl =
            analyzed.Declarations |> List.find (fun d -> d.Name = "GetTimeoutWithParam")

        let validDecl = analyzed.Declarations |> List.find (fun d -> d.Name = "GetIsValid")

        let permissionDecl =
            analyzed.Declarations |> List.find (fun d -> d.Name = "GetHasPermission")

        let enabledDecl =
            analyzed.Declarations |> List.find (fun d -> d.Name = "GetEnabled")

        Assert.False(timeoutDecl.IsBoolean)
        Assert.False(messageDecl.IsBoolean)
        Assert.False(paramDecl.IsBoolean)
        Assert.True(validDecl.IsBoolean)
        Assert.True(permissionDecl.IsBoolean)
        Assert.True(enabledDecl.IsBoolean)

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "BooleanGetMethodName")
        let violations = rule.Check analyzed properties

        let violationNames =
            violations
            |> List.choose (fun v ->
                // extract member name from "Boolean member '...' should use..."
                let m = System.Text.RegularExpressions.Regex.Match(v.Description, "'([^']+)'")
                if m.Success then Some m.Groups[1].Value else None)

        Assert.DoesNotContain("GetTimeout", violationNames)
        Assert.DoesNotContain("GetMessage", violationNames)
        Assert.DoesNotContain("GetTimeoutWithParam", violationNames)
        Assert.Contains("GetIsValid", violationNames)
        Assert.Contains("GetHasPermission", violationNames)
        Assert.Contains("GetEnabled", violationNames)

    [<Fact>]
    let ``boolean get method name does not count property getter accessors as parameters`` () =
        let analyzed =
            analyzeSource
                """module Sample

type Service() =
    member _.GetReady with get() = true
    member _.Item with get(index: int) = index
    member _.GetValue(``get``: int) = true
"""

        let declaration name =
            analyzed.Declarations |> List.find (fun item -> item.Name = name)

        let getReady = declaration "GetReady"
        let item = declaration "Item"
        let getValue = declaration "GetValue"

        Assert.Equal(Property, getReady.Kind)
        Assert.Equal(0, getReady.ParameterCount)
        Assert.Equal(Property, item.Kind)
        Assert.Equal(1, item.ParameterCount)
        Assert.Equal(Member, getValue.Kind)
        Assert.Equal(1, getValue.ParameterCount)

        let rule =
            Rules.all
            |> List.find (fun candidate -> candidate.Name = "BooleanGetMethodName")

        let violationNames properties =
            rule.Check analyzed properties
            |> List.map (fun violation ->
                let matchResult =
                    System.Text.RegularExpressions.Regex.Match(violation.Description, "'([^']+)'")

                matchResult.Groups[1].Value)

        let defaultNames = violationNames Map.empty

        let disabledNames =
            violationNames (Map.ofList [ "checkParameterizedMethods", "false" ])

        Assert.Contains("GetReady", defaultNames)
        Assert.Contains("GetValue", defaultNames)
        Assert.DoesNotContain("Item", defaultNames)
        Assert.Contains("GetReady", disabledNames)
        Assert.DoesNotContain("GetValue", disabledNames)
        Assert.DoesNotContain("Item", disabledNames)

    [<Fact>]
    let ``mutually recursive and let-bindings are distinct declarations with independent metrics`` () =
        let analyzed =
            analyzeSource
                """module Sample

let rec f x =
    if x > 0 then
        g (x - 1)
    else
        0
and g y =
    if y <= 0 then
        0
    else
        f y
"""

        let functions =
            analyzed.Declarations
            |> List.filter (fun declaration -> declaration.Kind = Function)

        let f = functions |> List.find (fun declaration -> declaration.Name = "f")
        let g = functions |> List.find (fun declaration -> declaration.Name = "g")

        Assert.Equal(3, f.Location.StartLine)
        Assert.Equal(7, f.Location.EndLine)
        Assert.Equal(8, g.Location.StartLine)
        Assert.Equal(13, g.Location.EndLine)
        Assert.True(f.Location.EndLine < g.Location.StartLine)
        Assert.Contains("g (x - 1)", f.Text)
        Assert.DoesNotContain("and g y", f.Text)
        Assert.Contains("if y <= 0 then", g.Text)
        Assert.Contains("f y", g.Text)
        Assert.Equal(1, f.ParameterCount)
        Assert.Equal(1, g.ParameterCount)

        let metric (map: Map<string * int, int>) (declaration: Declaration) =
            Map.tryFind (declaration.Name, declaration.Location.StartLine) map
            |> Option.defaultValue 0

        Assert.Equal(2, metric analyzed.ComplexityByDeclaration f)
        Assert.Equal(2, metric analyzed.ComplexityByDeclaration g)
        Assert.Equal(2, metric analyzed.NPathByDeclaration f)
        Assert.Equal(2, metric analyzed.NPathByDeclaration g)
        Assert.Equal(5, metric analyzed.LineCountByDeclaration f)
        Assert.Equal(6, metric analyzed.LineCountByDeclaration g)

        let check ruleName properties =
            let rule = Rules.all |> List.find (fun rule -> rule.Name = ruleName)

            rule.Check analyzed properties

        let startLines violations =
            violations
            |> List.map (fun violation -> violation.Location.StartLine)
            |> List.sort

        Assert.Equal<int list>([ 3; 8 ], startLines (check "CyclomaticComplexity" (Map.ofList [ "maximum", "1" ])))
        Assert.Equal<int list>([ 3; 8 ], startLines (check "NPathComplexity" (Map.ofList [ "maximum", "1" ])))
        Assert.Equal<int list>([ 3; 8 ], startLines (check "ExcessiveMethodLength" (Map.ofList [ "minimum", "4" ])))

    [<Fact>]
    let ``cyclomatic complexity ignores literal delimiters but counts pattern cases`` () =
        let analyzed =
            analyzeSource
                """module Literals

let arrays () =
    [| 1; 2 |]

let anonymousRecord () =
    {| Value = 1 |}

let matching value =
    match value with
    | Some result -> result
    | None -> 0

let matchingFunction value =
    let convert =
        function
        | Some result -> result
        | None -> 0

    convert value
"""

        let complexity name =
            let declaration =
                analyzed.Declarations
                |> List.find (fun declaration -> declaration.Kind = Function && declaration.Name = name)

            Map.tryFind (declaration.Name, declaration.Location.StartLine) analyzed.ComplexityByDeclaration
            |> Option.defaultValue 0

        let actual =
            [ complexity "arrays"
              complexity "anonymousRecord"
              complexity "matching"
              complexity "matchingFunction" ]

        Assert.Equal<int list>([ 1; 1; 3; 3 ], actual)

    [<Fact>]
    let ``elif branches count toward cyclomatic and NPath complexity`` () =
        let analyzed =
            analyzeSource
                """module ElifChains

let chain x =
    if x = 0 then 0
    elif x = 1 then 1
    elif x = 2 then 2
    elif x = 3 then 3
    elif x = 4 then 4
    elif x = 5 then 5
    elif x = 6 then 6
    elif x = 7 then 7
    elif x = 8 then 8
    elif x = 9 then 9
    elif x = 10 then 10
    elif x = 11 then 11
    elif x = 12 then 12
    else 13

let nested x =
    if x = 0 then 0
    else
        if x = 1 then 1
        else
            if x = 2 then 2
            else 3
"""

        let metric (map: Map<string * int, int>) name =
            let declaration =
                analyzed.Declarations
                |> List.find (fun declaration -> declaration.Kind = Function && declaration.Name = name)

            Map.tryFind (declaration.Name, declaration.Location.StartLine) map
            |> Option.defaultValue 0

        Assert.Equal(14, metric analyzed.ComplexityByDeclaration "chain")
        Assert.Equal(4, metric analyzed.ComplexityByDeclaration "nested")
        Assert.Equal(14, metric analyzed.NPathByDeclaration "chain")

    [<Fact>]
    let ``declarations in inactive conditional compilation branches are excluded`` () =
        let analyzed =
            analyzeSource
                """module TestInactiveBranch

#if NEVER_DEFINED
let BadName = 1
#else
let goodName = 2
#endif

let alsoGood = 3
"""

        let named name =
            analyzed.Declarations |> List.filter (fun d -> d.Name = name) |> List.length

        Assert.Equal(0, named "BadName")
        Assert.Equal(1, named "goodName")
        Assert.Equal(1, named "alsoGood")

    [<Theory>]
    [<InlineData(".fs", "COMPILED", 3)>]
    [<InlineData(".fsi", "COMPILED", 3)>]
    [<InlineData(".fsx", "INTERACTIVE", 3)>]
    [<InlineData(".fs", "EDITING", 5)>]
    [<InlineData(".fsi", "EDITING", 5)>]
    [<InlineData(".fsx", "EDITING", 5)>]
    [<InlineData(".fsx", "EDITING'", 5)>]
    [<InlineData(".fsx", "EDITING_", 5)>]
    [<InlineData(".fsx", "áEDITING", 5)>]
    [<InlineData(".fsx", "EDITINGé", 5)>]
    let ``built-in conditional symbols select the active declaration`` extension symbol expectedLine =
        let path = Path.Combine(Path.GetTempPath(), "messfsharp-conditional" + extension)
        let kind = SourceKind.ofPath path

        let declaration name =
            if kind = Signature then
                sprintf "val %s: int" name
            else
                sprintf "let %s = 1" name

        let text =
            String.concat
                "\n"
                [ (if kind = Script then "" else "module Conditional")
                  "#if " + symbol
                  declaration "BadThen"
                  "#else"
                  declaration "BadElse"
                  "#endif" ]

        let source = SourceFile.ofText path kind text
        let rule = Rules.byName.["camelcasevariablename"]

        let selection =
            { Name = rule.Name
              RulesetName = "controversial"
              Priority = rule.DefaultPriority
              Properties = rule.DefaultProperties }

        match Engine.analyzeSource false [ selection ] source with
        | Ok violations ->
            Assert.Equal<int list>(
                [ expectedLine ],
                violations |> List.map (fun violation -> violation.Location.StartLine)
            )
        | Error errors -> failwithf "Expected valid F# source, got %A" errors

    [<Theory>]
    [<InlineData("\n")>]
    [<InlineData("\r\n")>]
    let ``conditional symbols ignore directive text in strings and comments`` newline =
        let text =
            String.concat
                newline
                [ ""
                  "let text = \"\"\""
                  "#if EDITING"
                  "let BadLiteral = 1"
                  "#endif"
                  "\"\"\""
                  "(*"
                  "#if EDITING"
                  "let BadComment = 1"
                  "#endif"
                  "*)"
                  "#if\t!EDITING && INTERACTIVE"
                  "let BadThen = 1"
                  "#else"
                  "let BadElse = 2"
                  "#endif" ]

        let source = SourceFile.ofText "conditional.fsx" Script text
        let rule = Rules.byName.["camelcasevariablename"]

        let selection =
            { Name = rule.Name
              RulesetName = "controversial"
              Priority = rule.DefaultPriority
              Properties = rule.DefaultProperties }

        match Engine.analyzeSource false [ selection ] source with
        | Ok violations ->
            Assert.Equal<int list>([ 13 ], violations |> List.map (fun violation -> violation.Location.StartLine))
        | Error errors -> failwithf "Expected valid F# source, got %A" errors

    [<Fact>]
    let ``unterminated conditional directives report a parser error`` () =
        let source =
            SourceFile.ofText "conditional.fsx" Script "#if EDITING\nlet goodName = 1\n"

        match Parsing.parse source with
        | Error _ -> ()
        | Ok _ -> failwith "Expected an error for a missing #endif"

    [<Theory>]
    [<InlineData("EDITING EDITING", 13)>]
    [<InlineData("!EDITING EDITING", 14)>]
    [<InlineData("(EDITING) EDITING", 15)>]
    let ``malformed conditional symbols report the original error range`` condition startColumn =
        let source =
            SourceFile.ofText "conditional.fsx" Script (sprintf "#if %s\nlet goodName = 1\n#endif\n" condition)

        match Parsing.parse source with
        | Error [ error ] ->
            Assert.Equal("Incomplete preprocessor expression", error.Message)

            let range =
                error.Location
                |> Option.map (fun location ->
                    location.StartLine, location.StartColumn, location.EndLine, location.EndColumn)

            Assert.Equal(Some(1, startColumn, 1, startColumn + 7), range)
        | Error errors -> failwithf "Expected one parser error, got %A" errors
        | Ok _ -> failwith "Expected an error for an invalid conditional expression"

    [<Fact>]
    let ``child declarations track enclosing parent start line`` () =
        let analyzed =
            analyzeSource
                """namespace Alpha
type Config =
    val mutable A: int

type Service() =
    member _.Run(flag: bool) = flag

namespace Beta
type Config =
    val mutable B: int
"""

        let alphaConfig =
            analyzed.Declarations
            |> List.find (fun d -> d.Kind = Type && d.Name = "Config" && d.Location.StartLine = 2)

        let betaConfig =
            analyzed.Declarations
            |> List.find (fun d -> d.Kind = Type && d.Name = "Config" && d.Location.StartLine = 9)

        let fieldA =
            analyzed.Declarations |> List.find (fun d -> d.Kind = Field && d.Name = "A")

        let fieldB =
            analyzed.Declarations |> List.find (fun d -> d.Kind = Field && d.Name = "B")

        Assert.Equal(Some 2, fieldA.ParentStartLine)
        Assert.Equal(Some 9, fieldB.ParentStartLine)
        Assert.True(isChildOf alphaConfig fieldA)
        Assert.False(isChildOf alphaConfig fieldB)
        Assert.True(isChildOf betaConfig fieldB)
        Assert.False(isChildOf betaConfig fieldA)

    [<Fact>]
    let ``identically named types in different scopes do not cross-inflate fields or methods`` () =
        let analyzed =
            analyzeSource
                """namespace Alpha
type Config =
    val mutable A: int
    val mutable B: int

type Service() =
    member _.One() = 1
    member _.Two() = 2

namespace Beta
type Config =
    val mutable C: int
    val mutable D: int

type Service() =
    member _.Three() = 3
    member _.Four() = 4
"""

        let check ruleName props =
            let properties = props

            let rule = Rules.all |> List.find (fun item -> item.Name = ruleName)
            rule.Check analyzed properties

        Assert.Empty(check "TooManyFields" (Map.ofList [ "maxfields", "2" ]))
        Assert.Empty(check "TooManyMethods" (Map.ofList [ "maxmethods", "3" ]))
        Assert.Empty(check "TooManyPublicMethods" (Map.ofList [ "maxmethods", "3" ]))
        Assert.Empty(check "ExcessiveClassComplexity" (Map.ofList [ "maximum", "2" ]))

    [<Fact>]
    let ``lack of cohesion of methods evaluates cohesion groups strictly within declaration scope`` () =
        let analyzed =
            analyzeSource
                """namespace Alpha

type Service() =
    let sharedAlpha = 0
    member _.First() = sharedAlpha
    member _.Second() = sharedAlpha

namespace Beta

type Service() =
    let sharedBeta = 0
    member _.Third() = sharedBeta
    member _.Fourth() = sharedBeta
"""

        let properties = Map.ofList [ "minimum", "1" ]

        let rule =
            Rules.all |> List.find (fun item -> item.Name = "LackOfCohesionOfMethods")

        Assert.Empty(rule.Check analyzed properties)

    [<Fact>]
    let ``lack of cohesion of methods counts field mutation targets as references`` () =
        let analyzed =
            analyzeSource
                """namespace Sample

type StatefulCounter() =
    let mutable count = 0
    member _.Reset() = count <- 0
    member _.Set(value) = count <- value

type StatefulWithThis() =
    [<DefaultValue>]
    val mutable count: int
    member this.Reset() = this.count <- 0
    member this.Set(value) = this.count <- value

type StatefulDotSet() as this =
    let mutable count = 0
    member this.Reset() = (this).count <- 0
    member this.Set(value) = (this).count <- value

type StatefulParen() =
    let mutable count = 0
    member _.Reset() = (count) <- 0
    member _.Set(value) = (count) <- value
"""

        let properties = Map.ofList [ "minimum", "1" ]

        let rule =
            Rules.all |> List.find (fun item -> item.Name = "LackOfCohesionOfMethods")

        Assert.Empty(rule.Check analyzed properties)

    [<Fact>]
    let ``lack of cohesion connects reader and writer methods of the same field`` () =
        let analyzed =
            analyzeSource
                """namespace Sample

type ReadWriteCounter() =
    let mutable count = 0
    member _.Get() = count
    member _.Reset() = count <- 0
"""

        let properties = Map.ofList [ "minimum", "1" ]

        let rule =
            Rules.all |> List.find (fun item -> item.Name = "LackOfCohesionOfMethods")

        Assert.Empty(rule.Check analyzed properties)

    [<Fact>]
    let ``lack of cohesion reports methods that mutate disjoint fields`` () =
        let analyzed =
            analyzeSource
                """namespace Sample

type DisconnectedMutations() =
    let mutable first = 0
    let mutable second = 0
    member _.ResetFirst() = first <- 0
    member _.ResetSecond() = second <- 0

type DisconnectedReadAndWrite() =
    let mutable first = 0
    let mutable second = 0
    member _.GetFirst() = first
    member _.ResetSecond() = second <- 0
"""

        let properties = Map.ofList [ "minimum", "1" ]

        let rule =
            Rules.all |> List.find (fun item -> item.Name = "LackOfCohesionOfMethods")

        let violations = rule.Check analyzed properties
        Assert.Equal(2, violations.Length)
        Assert.All(violations, fun v -> Assert.Equal("Type methods form 2 cohesion groups.", v.Description))

    [<Fact>]
    let ``coupling between objects calculates own names strictly within target declaration scope`` () =
        let analyzed =
            analyzeSource
                """namespace Alpha
type Service() =
    member _.Target() = 1

namespace Beta
type Service() =
    member _.Run() = Target.Execute()
"""

        let betaService =
            analyzed.Declarations
            |> List.find (fun d -> d.Kind = Type && d.Name = "Service" && d.Location.StartLine = 6)

        let targetMember =
            analyzed.Declarations
            |> List.find (fun d -> d.Kind = Member && d.Name = "Target")

        Assert.False(isChildOf betaService targetMember)

    [<Fact>]
    let ``reference resolution scales to hundreds of declarations sharing one name`` () =
        let functionCount = 400

        let text =
            [ for index in 1..functionCount do
                  $"let use{index} () =\n    let value = {index}\n    value + 1" ]
            |> String.concat "\n"
            |> (+) "module Generated\n"

        let stopwatch = Diagnostics.Stopwatch.StartNew()
        let analyzed = analyzeSource text
        stopwatch.Stop()

        let localValues =
            analyzed.Declarations
            |> List.filter (fun d -> d.Kind = Value && d.Name = "value")

        Assert.Equal(functionCount, localValues.Length)

        for local in localValues do
            Assert.Equal(2, analyzed.ReferenceCountsByDeclaration.[(local.Name, local.Location.StartLine)])

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds 2.0, $"Analysis took {stopwatch.Elapsed}.")

    [<Fact>]
    let ``range expression upper bound parameter and local are not reported as unused`` () =
        let sourceText =
            """module RangeSample

let iterate n =
    for i in 1..n do
        printfn "%d" i

let compute () =
    let len = 10
    for i in 0..len do
        printfn "%d" i
"""

        let analyzed = analyzeSource sourceText

        let formalParamRule =
            Rules.all |> List.find (fun r -> r.Name = "UnusedFormalParameter")

        let paramSelection = Map.empty

        let paramViolations = formalParamRule.Check analyzed paramSelection

        Assert.Empty(paramViolations)

        let unusedLocalRule =
            Rules.all |> List.find (fun r -> r.Name = "UnusedLocalVariable")

        let localSelection = Map.empty

        let localViolations = unusedLocalRule.Check analyzed localSelection

        Assert.Empty(localViolations)

    [<Fact>]
    let ``scanner ends number token before range operator and member access`` () =
        let source =
            { FullPath = "test.fs"
              Kind = Implementation
              Text = "1..n 0.CompareTo 1.5 1.0.ToString() 1.0..2.0 1_000 1..2 0.``CustomMember`` 0._internalField"
              Lines =
                [| "1..n 0.CompareTo 1.5 1.0.ToString() 1.0..2.0 1_000 1..2 0.``CustomMember`` 0._internalField" |] }

        let tokens = Scanner.scan source
        let tokenStrings = tokens |> Array.map (fun t -> sprintf "%A:%s" t.Kind t.Text)

        Assert.Equal<string[]>(
            [| "Number:1"
               "Operator:.."
               "Identifier:n"
               "Number:0"
               "Operator:."
               "Identifier:CompareTo"
               "Number:1.5"
               "Number:1.0"
               "Operator:."
               "Identifier:ToString"
               "Punctuation:("
               "Punctuation:)"
               "Number:1.0"
               "Operator:.."
               "Number:2.0"
               "Number:1_000"
               "Number:1"
               "Operator:.."
               "Number:2"
               "Number:0"
               "Operator:."
               "Identifier:CustomMember"
               "Number:0"
               "Operator:."
               "Identifier:_internalField" |],
            tokenStrings
        )

    [<Fact>]
    let ``point-free function binding is measured like its explicit-parameter equivalent`` () =
        let analyzed =
            analyzeSource (File.ReadAllText(fixture "issue-111-point-free-function-binding.fs"))

        let declaration name =
            analyzed.Declarations |> List.find (fun declaration -> declaration.Name = name)

        let pointFree = declaration "pointFreeDispatcher"
        let explicitParameter = declaration "explicitDispatcher"

        Assert.Equal(Function, pointFree.Kind)
        Assert.True(pointFree.IsFunction)
        Assert.Equal(1, pointFree.ParameterCount)
        Assert.Equal(Function, explicitParameter.Kind)
        Assert.Equal(Value, (declaration "plainValue").Kind)

        let complexityOf (declaration: Declaration) =
            Map.find (declaration.Name, declaration.Location.StartLine) analyzed.ComplexityByDeclaration

        Assert.Equal(complexityOf explicitParameter, complexityOf pointFree)

    [<Fact>]
    let ``point-free function binding reports method rules instead of variable rules`` () =
        let result =
            Engine.run
                "0.1.0"
                { Defaults.analysisOptions with
                    Paths = [ fixture "issue-111-point-free-function-binding.fs" ]
                    Rulesets = [ "codesize"; "naming" ]
                    Format = Json }

        Assert.Empty(result.Report.Errors)

        let sourceLines =
            File.ReadAllLines(fixture "issue-111-point-free-function-binding.fs")

        let reported ruleName =
            result.Report.Violations
            |> List.filter (fun violation -> violation.RuleName = ruleName)
            |> List.map (fun violation -> sourceLines[violation.Location.StartLine - 1].Trim())
            |> List.sort

        Assert.Equal<string list>(
            [ "let explicitDispatcher command ="; "let pointFreeDispatcher =" ],
            reported "CyclomaticComplexity"
        )

        Assert.Equal<string list>([ "let pf =" ], reported "ShortMethodName")
        Assert.Empty(reported "ShortVariable")

    [<Fact>]
    let ``double backtick function binding is classified and measured like its plain equivalent`` () =
        let analyzed =
            analyzeSource (File.ReadAllText(fixture "issue-125-double-backtick-function-binding.fs"))

        let declaration name =
            analyzed.Declarations |> List.find (fun declaration -> declaration.Name = name)

        let backtick = declaration "calculate something complex"
        let plain = declaration "calculateSomethingComplex2"

        Assert.Equal(Function, backtick.Kind)
        Assert.True(backtick.IsFunction)
        Assert.Equal(1, backtick.ParameterCount)
        Assert.Equal(Function, plain.Kind)

        let backtickParameters =
            analyzed.Declarations
            |> List.filter (fun declaration ->
                declaration.Kind = Parameter
                && declaration.Parent = Some "calculate something complex")
            |> List.map (fun declaration -> declaration.Name)

        Assert.Equal<string list>([ "x" ], backtickParameters)

        let complexityOf (declaration: Declaration) =
            Map.find (declaration.Name, declaration.Location.StartLine) analyzed.ComplexityByDeclaration

        Assert.Equal(complexityOf plain, complexityOf backtick)

    [<Fact>]
    let ``double backtick function binding reports function rules instead of bypassing them`` () =
        let result =
            Engine.run
                "0.1.0"
                { Defaults.analysisOptions with
                    Paths = [ fixture "issue-125-double-backtick-function-binding.fs" ]
                    Rulesets = [ "codesize"; "cleancode" ]
                    Format = Json }

        Assert.Empty(result.Report.Errors)

        let sourceLines =
            File.ReadAllLines(fixture "issue-125-double-backtick-function-binding.fs")

        let reported ruleName =
            result.Report.Violations
            |> List.filter (fun violation -> violation.RuleName = ruleName)
            |> List.map (fun violation -> sourceLines[violation.Location.StartLine - 1].Trim())
            |> List.sort

        Assert.Equal<string list>(
            [ "let ``calculate something complex`` x ="
              "let calculateSomethingComplex2 x =" ],
            reported "CyclomaticComplexity"
        )

        Assert.Equal<string list>(
            [ "let ``too many params function`` a b c d e f g h i j k l m n o = a + b"
              "let tooManyParams2 a b c d e f g h i j k l m n o = a + b" ],
            reported "ExcessiveParameterList"
        )

        Assert.Equal<string list>(
            [ "let ``validate user login`` (isEnabled: bool) = if isEnabled then 1 else 0" ],
            reported "BooleanArgumentFlag"
        )

    [<Fact>]
    let ``mutually recursive and type declaration is classified as a record type, not a function`` () =
        let analyzed =
            analyzeSource (File.ReadAllText(fixture "issue-130-mutually-recursive-and-types.fs"))

        let declaration name =
            analyzed.Declarations |> List.find (fun declaration -> declaration.Name = name)

        let node = declaration "Node"
        let andType = declaration "T"

        Assert.Equal(Type, node.Kind)
        Assert.Equal(Type, andType.Kind)
        Assert.False(andType.IsFunction)
        Assert.True(andType.IsRecord)

        let fieldNames =
            analyzed.Declarations
            |> List.filter (fun declaration -> declaration.Kind = Field && declaration.Parent = Some "T")
            |> List.map (fun declaration -> declaration.Name)
            |> List.sort

        Assert.Equal<string list>([ "Left"; "Right"; "Root" ], fieldNames)

    [<Fact>]
    let ``mutually recursive and type declaration reports type rules instead of method rules`` () =
        let result =
            Engine.run
                "0.1.0"
                { Defaults.analysisOptions with
                    Paths = [ fixture "issue-130-mutually-recursive-and-types.fs" ]
                    Rulesets = [ "naming" ]
                    Format = Json }

        Assert.Empty(result.Report.Errors)

        let names =
            result.Report.Violations |> List.map (fun violation -> violation.RuleName)

        Assert.Contains("ShortClassName", names)
        Assert.DoesNotContain("ShortMethodName", names)

    [<Fact>]
    let ``class let-bound fields are not duplicated as value declarations and do not trigger UnusedLocalVariable`` () =
        let analyzed = analyzeSource (File.ReadAllText(fixture "issue-134-class-fields.fs"))

        let declarationsForField =
            analyzed.Declarations |> List.filter (fun d -> d.Name = "unusedField")

        Assert.Equal(1, declarationsForField.Length)
        let decl = declarationsForField.Head
        Assert.Equal(Field, decl.Kind)
        Assert.Equal(Some "Service", decl.Parent)

        let selectionLocal = Map.empty

        let ruleLocal = Rules.all |> List.find (fun r -> r.Name = "UnusedLocalVariable")
        let violationsLocal = ruleLocal.Check analyzed selectionLocal
        Assert.Empty(violationsLocal)

        let selectionField = Map.empty

        let ruleField = Rules.all |> List.find (fun r -> r.Name = "UnusedPrivateField")
        let violationsField = ruleField.Check analyzed selectionField
        Assert.Single(violationsField) |> ignore

        let result =
            Engine.run
                "0.1.0"
                { Defaults.analysisOptions with
                    Paths = [ fixture "issue-134-class-fields.fs" ]
                    Rulesets = [ "unusedcode" ]
                    Format = Json }

        let ruleNames = result.Report.Violations |> List.map (fun v -> v.RuleName)
        Assert.Contains("UnusedPrivateField", ruleNames)
        Assert.DoesNotContain("UnusedLocalVariable", ruleNames)

    [<Fact>]
    let ``type-local let-bound function called from a member is not unused`` () =
        let analyzed =
            analyzeSource (File.ReadAllText(fixture "issue-245-type-local-function.fs"))

        let rule = Rules.all |> List.find (fun r -> r.Name = "UnusedLocalVariable")
        let violations = rule.Check analyzed Map.empty

        let flaggedNames = violations |> List.map (fun violation -> violation.Description)
        // Only the genuinely unused helper in ServiceUnused is flagged, once.
        Assert.Equal<string list>([ "Local binding 'helper' is never used." ], flaggedNames)

    [<Fact>]
    let ``engine reports only the genuinely unused type-local helper for the issue 245 fixture`` () =
        // End-to-end guard through the engine: the unusedcode ruleset is clean aside
        // from the genuinely unused helper, which keeps its existing finding.
        let result =
            Engine.run
                "0.1.0"
                { Defaults.analysisOptions with
                    Paths = [ fixture "issue-245-type-local-function.fs" ]
                    Rulesets = [ "unusedcode" ]
                    Format = Json }

        let localNames =
            result.Report.Violations
            |> List.filter (fun v -> v.RuleName = "UnusedLocalVariable")
            |> List.map (fun v -> v.Description)

        Assert.Equal<string list>([ "Local binding 'helper' is never used." ], localNames)

    [<Fact>]
    let ``XML doc comments above a class do not hide its field references`` () =
        let analyzed =
            analyzeSource
                """module M

/// Returns true once a value is set.
type Node() =
    let mutable hasValue = false
    let unusedField = 0
    member _.HasValue = hasValue

/// Attributed.
[<AllowNullLiteral>]
type Leaf() =
    let count = 1
    member _.Count = count
"""

        let typeLines =
            analyzed.Declarations
            |> List.filter (fun declaration -> declaration.Kind = Type)
            |> List.map (fun declaration -> declaration.Name, declaration.Location.StartLine)

        Assert.Equal<(string * int) list>([ "Node", 4; "Leaf", 10 ], typeLines)

        let properties = Map.empty

        let rule = Rules.all |> List.find (fun r -> r.Name = "UnusedPrivateField")

        Assert.Equal<string list>(
            [ "Private field 'unusedField' is never used." ],
            rule.Check analyzed properties
            |> List.map (fun violation -> violation.Description)
        )

    [<Fact>]
    let ``static let-bound class fields are not duplicated as value declarations`` () =
        let analyzed = analyzeSource (File.ReadAllText(fixture "static-field.fs"))

        let declarationsForCount =
            analyzed.Declarations |> List.filter (fun d -> d.Name = "count")

        Assert.Equal(1, declarationsForCount.Length)
        let decl = declarationsForCount.Head
        Assert.Equal(Field, decl.Kind)
        Assert.True(decl.IsStatic)
        Assert.True(decl.IsMutable)
        Assert.Equal(Some "Counter", decl.Parent)

    [<Fact>]
    let ``sequential uppercase parameters are all modeled`` () =
        let analyzed =
            analyzeSource (File.ReadAllText(fixture "issue-131-uppercase-parameters.fs"))

        let parameterNames parent =
            analyzed.Declarations
            |> List.filter (fun d -> d.Kind = Parameter && d.Parent = Some parent)
            |> List.map (fun d -> d.Name)
            |> List.distinct
            |> List.sort

        Assert.Equal<string list>([ "Arg1"; "Arg2" ], parameterNames "add")
        Assert.Equal<string list>([ "X"; "Y"; "Z" ], parameterNames "f")
        Assert.Equal<string list>([ "value" ], parameterNames "unwrap")
        Assert.Equal<string list>([ "Left"; "Right" ], parameterNames "Add")

        let f =
            analyzed.Declarations |> List.find (fun d -> d.Name = "f" && d.Kind = Function)

        Assert.Equal(3, f.ParameterCount)

    [<Fact>]
    let ``sequential uppercase parameters are reported by parameter rules`` () =
        let run ruleset rule =
            let result =
                Engine.run
                    "0.1.0"
                    { Defaults.analysisOptions with
                        Paths = [ fixture "issue-131-uppercase-parameters.fs" ]
                        Rulesets = [ ruleset ]
                        Only = [ rule ]
                        Format = Json }

            Assert.Empty(result.Report.Errors)
            result.Report.Violations |> List.map (fun violation -> violation.Description)

        let unused = run "unusedcode" "UnusedFormalParameter"
        Assert.Contains("Formal parameter 'Arg1' is never used.", unused)
        Assert.Contains("Formal parameter 'Y' is never used.", unused)
        Assert.Contains("Formal parameter 'Left' is never used.", unused)

        let camelCase = run "controversial" "CamelCaseParameterName"

        for name in [ "X"; "Y"; "Z" ] do
            Assert.Contains($"Parameter name '{name}' should use camelCase.", camelCase)

    [<Fact>]
    let ``explicitness rulesets report implicit inputs and outputs`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "explicitness.fs" ] [ "explicitness"; "strictexplicitness" ] Json)

        Assert.Empty(result.Report.Errors)

        let actual =
            result.Report.Violations
            |> List.map (fun violation -> violation.RuleName, violation.Location.StartLine, violation.Description)
            |> List.sort

        let input = "ImplicitInput"
        let output = "ImplicitOutput"
        let classInput = "ImplicitClassInput"
        let classOutput = "ImplicitClassOutput"

        let expected =
            [ input, 9, "'<module>' reads ambient input 'DateTime.Now' instead of taking it as an argument."
              input, 12, "'addToTotal' reads mutable shared value 'total' instead of taking it as an argument."
              output, 12, "'addToTotal' writes shared value 'total' instead of returning the new value."
              output, 13, "'addToTotal' performs ambient output 'printfn' instead of returning data."
              input, 17, "'stamp' reads ambient input 'DateTime.Now' instead of taking it as an argument."
              input, 19, "'bump' reads mutable shared value 'counter' instead of taking it as an argument."
              output, 19, "'bump' writes shared value 'counter' instead of returning the new value."
              output, 21, "'remember' writes shared value 'cache' instead of returning the new value."
              output, 23, "'append' mutates argument 'items' instead of returning a new value."
              "UnknownEffect",
              30,
              "'sum' has unknown effect from 'deferred value' because the target is outside the analyzed subset."
              output, 38, "'Increment' mutates argument 'count' instead of returning a new value."
              output, 40, "'Rename' mutates argument 'Label' instead of returning a new value."
              classInput, 38, "'Increment' reads type data 'count' instead of taking it as an argument."
              classOutput, 38, "'Increment' writes type data 'count' instead of returning the new value."
              classInput, 39, "'Current' reads type data 'count' instead of taking it as an argument."
              classOutput, 40, "'Rename' writes type data 'Label' instead of returning the new value."
              classInput, 41, "'Log' reads type data 'Label' instead of taking it as an argument."
              output, 41, "'Log' performs ambient output 'printfn' instead of returning data."
              input, 42, "'Snapshot' reads mutable shared value 'total' instead of taking it as an argument." ]
            |> List.sort

        Assert.Equal<(string * int * string) list>(expected, actual)

        let increment =
            result.Report.Violations
            |> List.find (fun violation -> violation.RuleName = classOutput && violation.Location.StartLine = 38)

        Assert.Equal(Some "Counter", increment.Context.Type)
        Assert.Equal(Some "Increment", increment.Context.Member)
        Assert.Equal(31, increment.Location.StartColumn)

    [<Fact>]
    let ``explicitness rulesets respect scope, self calls, and ambient members`` () =
        let result =
            Engine.run
                "0.1.0"
                (options [ fixture "explicitness-edges.fs" ] [ "explicitness"; "strictexplicitness" ] Json)

        Assert.Empty(result.Report.Errors)

        let actual =
            result.Report.Violations
            |> List.map (fun violation -> violation.RuleName, violation.Location.StartLine, violation.Description)
            |> List.sort

        let input = "ImplicitInput"
        let output = "ImplicitOutput"
        let classInput = "ImplicitClassInput"
        let classOutput = "ImplicitClassOutput"

        let expected =
            [ "UnknownEffect",
              8,
              "'<module>' has unknown effect from 'makeCache' because the target is outside the analyzed subset."
              "UnknownEffect",
              36,
              "'check' has unknown effect from 'config.File.Exists' because the target is outside the analyzed subset."
              output, 47, "'Label' mutates argument 'Items' instead of returning a new value."
              output, 53, "'Put' mutates argument 'Items' instead of returning a new value."
              input, 11, "'readName' reads ambient input 'stdin' instead of taking it as an argument."
              output, 13, "'writeName' performs ambient output 'stdout' instead of returning data."
              input, 24, "'snapshot' reads mutable shared value 'total' instead of taking it as an argument."
              output, 28, "'publish' writes shared value 'total' instead of returning the new value."
              input, 30, "'lookup' reads mutable shared value 'cache' instead of taking it as an argument."
              input, 32, "'tick' reads mutable shared value 'counter' instead of taking it as an argument."
              output, 32, "'tick' writes shared value 'counter' instead of returning the new value."
              output,
              38,
              "'moveTo' writes shared value 'Environment.CurrentDirectory' instead of returning the new value."
              classInput, 46, "'Label' reads type data 'Items' instead of taking it as an argument."
              classOutput, 47, "'Label' writes type data 'Items' instead of returning the new value."
              input, 50, "'Next' reads mutable shared value 'count' instead of taking it as an argument."
              output, 50, "'Next' writes shared value 'count' instead of returning the new value."
              classOutput, 53, "'Put' writes type data 'Items' instead of returning the new value."
              classInput, 58, "'Both' reads type data 'Size' instead of taking it as an argument."
              input, 58, "'Both' reads mutable shared value 'total' instead of taking it as an argument." ]
            |> List.sort

        Assert.Equal<(string * int * string) list>(expected, actual)

        let accessors =
            result.Report.Violations
            |> List.filter (fun violation -> violation.Location.StartLine = 46 || violation.Location.StartLine = 47)

        Assert.All(accessors, fun violation -> Assert.Equal(Some "Label", violation.Context.Member))

    [<Fact>]
    let ``explicitness resolves module data by module path and local function names`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "explicitness-modules.fs" ] [ "explicitness" ] Json)

        Assert.Empty(result.Report.Errors)

        let actual =
            result.Report.Violations
            |> List.map (fun violation -> violation.RuleName, violation.Location.StartLine, violation.Description)
            |> List.sort

        let expected =
            [ "ImplicitInput",
              7,
              "'readQualified' reads mutable shared value 'State.count' instead of taking it as an argument."
              "ImplicitOutput",
              9,
              "'addQualified' writes shared value 'State.items' instead of returning the new value."
              "ImplicitInput",
              21,
              "'readOpened' reads mutable shared value 'items' instead of taking it as an argument."
              "ImplicitInput", 38, "'afterLocal' reads mutable shared value 'log' instead of taking it as an argument." ]
            |> List.sort

        Assert.Equal<(string * int * string) list>(expected, actual)

    [<Fact>]
    let ``explicitness resolves module value shadowed by later open`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "OpenShadow.fs" ] [ "explicitness" ] Json)

        Assert.Empty(result.Report.Errors)

        let actual =
            result.Report.Violations
            |> List.map (fun violation -> violation.RuleName, violation.Location.StartLine, violation.Description)
            |> List.sort

        let expected =
            [ "ImplicitInput", 10, "'get' reads mutable shared value 'count' instead of taking it as an argument." ]
            |> List.sort

        Assert.Equal<(string * int * string) list>(expected, actual)

    [<Fact>]
    let ``shadowed ambient identifiers are not reported as ambient IO violations`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "issue-155-shadowed-ambient.fs" ] [ "explicitness" ] Json)

        Assert.Empty(result.Report.Errors)

        let actual =
            result.Report.Violations
            |> List.map (fun violation -> violation.RuleName, violation.Location.StartLine, violation.Description)
            |> List.sort

        let expected =
            [ "UnknownEffect",
              3,
              "'log' has unknown effect from 'printfn' because the target is outside the analyzed subset." ]
            |> List.sort

        Assert.Equal<(string * int * string) list>(expected, actual)

    [<Fact>]
    let ``explicitness transfers lazy output through Force and Value`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "normand-lazy-transfer.fs" ] [ "explicitness" ] Json)

        Assert.Empty(result.Report.Errors)

        let actual =
            result.Report.Violations
            |> List.map (fun violation -> violation.Context.Member, violation.RuleName, violation.Location.StartLine)
            |> List.sort

        let expected =
            [ Some "<lazy>", "ImplicitOutput", 5
              Some "forceBinding", "ImplicitOutput", 10
              Some "forceReturn", "ImplicitOutput", 12
              Some "forceValue", "ImplicitOutput", 16 ]
            |> List.sort

        Assert.Equal<(string option * string * int) list>(expected, actual)

    [<Fact>]
    let ``explicitness distinguishes lazy Value from reference and record Value`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "normand-value-boundary.fs" ] [ "explicitness" ] Json)

        Assert.Empty(result.Report.Errors)

        let actual =
            result.Report.Violations
            |> List.map (fun violation -> violation.Context.Member, violation.RuleName, violation.Location.StartLine)
            |> List.sort

        let expected =
            [ Some "<lazy>", "ImplicitOutput", 8
              Some "<lazy>", "ImplicitOutput", 22
              Some "<lazy>", "ImplicitOutput", 29
              Some "moduleRefRead", "ImplicitInput", 17
              Some "knownLazy", "ImplicitOutput", 25
              Some "returnedLazy", "ImplicitOutput", 28
              Some "moduleLazyRead", "ImplicitOutput", 33
              Some "unknownLazy", "UnknownEffect", 34
              Some "unknownLazyForce", "UnknownEffect", 35
              Some "unknownFromCallback", "UnknownEffect", 38
              Some "unknownFromCallback", "UnknownEffect", 39
              Some "<lazy>", "ImplicitOutput", 44
              Some "qualifiedLazyRead", "ImplicitOutput", 47
              Some "<lazy>", "ImplicitOutput", 51
              Some "forceFactory", "ImplicitOutput", 55
              Some "forceQualifiedAlias", "ImplicitOutput", 61
              Some "unknownLazyAlias", "UnknownEffect", 73
              Some "moduleBoxRead", "ImplicitInput", 76
              Some "moduleBoxWrite", "ImplicitOutput", 77
              Some "<module>", "ImplicitInput", 80
              Some "moduleRefAliasRead", "ImplicitInput", 81
              Some "moduleBoxAliasRead", "ImplicitInput", 82
              Some "derefReturnedRef", "ImplicitInput", 85
              Some "readImmutableBoxAlias", "ImplicitInput", 90
              Some "writeImmutableBox", "ImplicitOutput", 91
              Some "readImmutableBox", "ImplicitInput", 92 ]
            |> List.sort

        Assert.Equal<(string option * string * int) list>(expected, actual)

    [<Fact>]
    let ``explicitness reads private storage only after an observed write`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "normand-private-storage.fs" ] [ "explicitness" ] Json)

        Assert.Empty(result.Report.Errors)

        let actual =
            result.Report.Violations
            |> List.map (fun violation -> violation.Context.Member, violation.RuleName, violation.Location.StartLine)
            |> List.sort

        let expected =
            [ Some "writtenRefRead", "ImplicitInput", 13
              Some "writtenRefAliasRead", "ImplicitInput", 14
              Some "writtenRefWrite", "ImplicitOutput", 15
              Some "writtenCounterRead", "ImplicitInput", 19
              Some "writtenCounterAliasRead", "ImplicitInput", 20
              Some "writtenCounterWrite", "ImplicitOutput", 21
              Some "sharedCounterRead", "ImplicitInput", 26
              Some "sharedCounterAliasRead", "ImplicitInput", 27
              Some "sharedCounterWrite", "ImplicitOutput", 28 ]
            |> List.sort

        Assert.Equal<(string option * string * int) list>(expected, actual)

    [<Fact>]
    let ``explicitness tracks alias storage and deferred execution owners`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "normand-ownership.fs" ] [ "explicitness" ] Json)

        Assert.Empty(result.Report.Errors)

        let actual =
            result.Report.Violations
            |> List.map (fun violation -> violation.RuleName, violation.Location.StartLine, violation.Description)
            |> List.sort

        let expected =
            [ "ImplicitOutput", 4, "'change' writes shared value 'items' instead of returning the new value."
              "ImplicitInput", 5, "'read' reads mutable shared value 'items' instead of taking it as an argument."
              "ImplicitOutput", 9, "'aliasChange' mutates argument 'values' instead of returning a new value."
              "ImplicitOutput", 13, "'rebindChange' mutates argument 'values' instead of returning a new value."
              "ImplicitOutput", 22, "'<lambda>' performs ambient output 'printfn' instead of returning data."
              "UnknownEffect",
              23,
              "'invokeNow' has unknown effect from 'callback' because the target is outside the analyzed subset."
              "UnknownEffect",
              24,
              "'<lambda>' has unknown effect from 'callback' because the target is outside the analyzed subset."
              "ImplicitInput", 26, "'lookup' reads mutable shared value 'table' instead of taking it as an argument."
              "ImplicitOutput", 27, "'effectLeaf' performs ambient output 'printfn' instead of returning data."
              "ImplicitOutput", 28, "'effectMiddle' performs ambient output 'printfn' instead of returning data."
              "ImplicitOutput", 29, "'effectTop' performs ambient output 'printfn' instead of returning data."
              "UnknownEffect",
              30,
              "'unknownLeaf' has unknown effect from 'callback' because the target is outside the analyzed subset."
              "UnknownEffect",
              31,
              "'unknownTop' has unknown effect from 'callback' because the target is outside the analyzed subset."
              "ImplicitOutput", 34, "'actionAndUnknown' performs ambient output 'printfn' instead of returning data."
              "UnknownEffect",
              35,
              "'actionAndUnknown' has unknown effect from 'callback' because the target is outside the analyzed subset."
              "ImplicitOutput", 39, "'shallowShared' mutates argument 'cells' instead of returning a new value."
              "ImplicitOutput", 43, "'conditionalCopy' mutates argument 'values' instead of returning a new value."
              "UnknownEffect",
              53,
              "'shadowedParameter' has unknown effect from 'helper' because the target is outside the analyzed subset." ]
            |> List.sort

        Assert.Equal<(string * int * string) list>(expected, actual)

        Assert.DoesNotContain(actual, fun (_, _, description) -> description.Contains("'copyChange'"))
        Assert.DoesNotContain(actual, fun (_, _, description) -> description.Contains("'capturedPure'"))
        Assert.DoesNotContain(actual, fun (_, _, description) -> description.Contains("'shadowedCallable'"))
        Assert.DoesNotContain(actual, fun (_, _, description) -> description.Contains("'factory'"))

    [<Fact>]
    let ``explicitness preserves callable contexts through convergent aliases`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "issue-226-callable-context.fs" ] [ "explicitness" ] Json)

        Assert.Empty(result.Report.Errors)

        let actual =
            result.Report.Violations
            |> List.map (fun violation -> violation.RuleName, violation.Location.StartLine)
            |> List.sort

        let expected =
            [ "ImplicitOutput", 3
              "UnknownEffect", 6
              "ImplicitOutput", 11
              "ImplicitOutput", 15
              "ImplicitOutput", 27
              "ImplicitOutput", 31
              "UnknownEffect", 31
              "ImplicitOutput", 32
              "ImplicitOutput", 40
              "UnknownEffect", 54 ]
            |> List.sort

        Assert.Equal<(string * int) list>(expected, actual)

    [<Fact>]
    let ``depth limited alias resolution does not poison a later shallow resolution`` () =
        let directory = Directory.CreateTempSubdirectory("messfsharp-issue-226-")

        try
            let path = Path.Combine(directory.FullName, "depth.fs")
            let aliases = [ for i in 1..139 -> sprintf "    let f%d = f%d" i (i - 1) ]

            let source =
                [ "module DepthLimit"
                  "let noisy x = printfn \"%d\" x"
                  "let probe () ="
                  "    let f0 = noisy" ]
                @ aliases
                @ [ "    f139 1"; "    f2 1" ]
                |> String.concat "\n"

            File.WriteAllText(path, source)
            let result = Engine.run "0.1.0" (options [ path ] [ "explicitness" ] Json)
            Assert.Empty(result.Report.Errors)

            let actual =
                result.Report.Violations
                |> List.map (fun violation -> violation.RuleName, violation.Location.StartLine)
                |> List.sort

            Assert.Equal<(string * int) list>(
                [ "ImplicitOutput", 2; "ImplicitOutput", 145; "UnknownEffect", 144 ],
                actual
            )
        finally
            directory.Delete(true)

    [<Fact>]
    let ``explicitness instantiates callback argument mutation through helper calls`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "normand-callback-transfer.fs" ] [ "explicitness" ] Json)

        Assert.Empty(result.Report.Errors)

        let actual =
            result.Report.Violations
            |> List.map (fun violation -> violation.RuleName, violation.Location.StartLine, violation.Description)
            |> List.sort

        let expected =
            [ "UnknownEffect",
              3,
              "'apply' has unknown effect from 'mutate' because the target is outside the analyzed subset."
              "ImplicitOutput", 5, "'mutator' mutates argument 'payload' instead of returning a new value."
              "ImplicitOutput", 12, "'callerOwned' mutates argument 'items' instead of returning a new value."
              "UnknownEffect",
              14,
              "'applyShadow' has unknown effect from 'mutate' because the target is outside the analyzed subset."
              "ImplicitOutput", 16, "'shadowMutator' mutates argument 'payload' instead of returning a new value."
              "UnknownEffect",
              23,
              "'forward' has unknown effect from 'callback' because the target is outside the analyzed subset."
              "ImplicitOutput", 25, "'forwardCaller' mutates argument 'items' instead of returning a new value." ]
            |> List.sort

        Assert.Equal<(string * int * string) list>(expected, actual)

        Assert.DoesNotContain(actual, fun (_, _, description) -> description.Contains("'privateWrapper'"))
        Assert.DoesNotContain(actual, fun (_, _, description) -> description.Contains("'shadowPrivate'"))

    [<Fact>]
    let ``explicitness ignores effects in literal false branches`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "normand-reachability.fs" ] [ "explicitness" ] Json)

        Assert.Empty(result.Report.Errors)

        let actual =
            result.Report.Violations
            |> List.map (fun violation -> violation.RuleName, violation.Location.StartLine, violation.Description)
            |> List.sort

        let expected =
            [ "ImplicitOutput", 11, "'liveAction' performs ambient output 'printfn' instead of returning data."
              "UnknownEffect",
              23,
              "'liveUnknown' has unknown effect from 'callback' because the target is outside the analyzed subset."
              "ImplicitOutput", 34, "'literalTrueShared' mutates argument 'values' instead of returning a new value." ]
            |> List.sort

        Assert.Equal<(string * int * string) list>(expected, actual)

        Assert.DoesNotContain(actual, fun (_, _, description) -> description.Contains("'deadAction'"))
        Assert.DoesNotContain(actual, fun (_, _, description) -> description.Contains("'deadUnknown'"))
        Assert.DoesNotContain(actual, fun (_, _, description) -> description.Contains("'literalFalseCopy'"))

    [<Fact>]
    let ``element writes to a module-level array are implicit outputs`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "issue-169-module-array-writes.fs" ] [ "explicitness" ] Json)

        Assert.Empty(result.Report.Errors)

        let actual =
            result.Report.Violations
            |> List.map (fun violation -> violation.RuleName, violation.Location.StartLine, violation.Description)
            |> List.sort

        let expected =
            [ "ImplicitOutput", 5, "'setIndexer' writes shared value 'items' instead of returning the new value."
              "ImplicitOutput", 7, "'setDotIndexer' writes shared value 'items' instead of returning the new value."
              "ImplicitOutput", 9, "'setWithArraySet' writes shared value 'items' instead of returning the new value."
              "ImplicitOutput", 11, "'setArgument' mutates argument 'values' instead of returning a new value."
              "ImplicitInput", 13, "'readOnly' reads mutable shared value 'items' instead of taking it as an argument." ]
            |> List.sort

        Assert.Equal<(string * int * string) list>(expected, actual)

    [<Fact>]
    let ``pattern matching a same-file union case is not an unknown effect`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "issue-246-pattern-union-case.fs" ] [ "explicitness" ] Json)

        Assert.Empty(result.Report.Errors)

        let actual =
            result.Report.Violations
            |> List.map (fun violation -> violation.RuleName, violation.Location.StartLine, violation.Description)
            |> List.sort

        let expected =
            [ "UnknownEffect",
              39,
              "'unknownPattern' has unknown effect from 'UnknownCase' because the target is outside the analyzed subset." ]
            |> List.sort

        Assert.Equal<(string * int * string) list>(expected, actual)

    [<Fact>]
    let ``inline object expression and interface members are not modeled as local bindings`` () =
        let analyzed =
            analyzeSource
                """module Issue192

open System

let createWorker () =
    let disposable = { new IDisposable with member _.Dispose() = () }
    disposable

let describe () =
    let formatter = { new Object() with override _.ToString() = "formatter" }
    formatter.ToString()

type Worker() =
    interface IDisposable with member _.Dispose() = ()

let unusedLocal () =
    let unused = 1
    0
"""

        let inlineMembers =
            analyzed.Declarations
            |> List.filter (fun item -> item.Name = "Dispose" || item.Name = "ToString")
            |> List.map (fun item -> item.Name, item.Kind, item.Location.StartLine)

        Assert.Equal<(string * DeclarationKind * int) list>(
            [ "Dispose", Member, 6; "ToString", Member, 10; "Dispose", Member, 14 ],
            inlineMembers
        )

        let violations ruleName rulesetName =
            let rule = Rules.all |> List.find (fun item -> item.Name = ruleName)

            let properties = Map.empty

            rule.Check analyzed properties
            |> List.map (fun violation -> violation.Location.StartLine, violation.Description)

        Assert.Equal<(int * string) list>(
            [ 17, "Local binding 'unused' is never used." ],
            violations "UnusedLocalVariable" "unusedcode"
        )

        Assert.Empty(violations "CamelCaseVariableName" "controversial")

    let private selectionFor (ruleName: string) =
        match Rules.byName |> Map.tryFind (ruleName.ToLowerInvariant()) with
        | Some rule ->
            { Name = rule.Name
              RulesetName = "test"
              Priority = rule.DefaultPriority
              Properties = rule.DefaultProperties }
        | None -> failwithf "Unknown rule '%s'." ruleName

    let private engineViolations strict ruleName text =
        let source =
            SourceFile.ofText (Path.Combine(Path.GetTempPath(), "messfsharp-context.fs")) Implementation text

        match Engine.analyzeSource strict [ selectionFor ruleName ] source with
        | Ok violations -> violations
        | Error errors -> failwithf "Expected valid F# source, got %A" errors

    let private nestedContextSource body =
        "namespace Outer\n\nmodule First =\n    let a = 1\n\nmodule Second =\n    type Widget() =\n        member _.Run(items: int list) =\n"
        + body

    [<Theory>]
    [<InlineData("EmptyCatchBlock",
                 "            try\n                failwith \"x\"\n            with _ ->\n                ()\n")>]
    [<InlineData("CountInLoopExpression",
                 "            for item in items do\n                printfn \"%d\" (List.length items)\n")>]
    [<InlineData("DevelopmentCodeFragment", "            // TODO remove\n            items\n")>]
    let ``expression-level violations report the enclosing namespace, module, type, and member``
        (ruleName: string, body: string)
        =
        let violations = engineViolations false ruleName (nestedContextSource body)

        Assert.NotEmpty(violations)

        Assert.All(
            violations,
            fun violation ->
                Assert.Equal(
                    { Namespace = Some "Outer"
                      Module = Some "Second"
                      Type = Some "Widget"
                      Member = Some "Run" },
                    violation.Context
                )
        )

    [<Fact>]
    let ``expression-level violations inside a suppressed member are suppressed in memory`` () =
        let text =
            "module Sample\n\ntype Widget() =\n    [<System.Diagnostics.CodeAnalysis.SuppressMessage(\"messfsharp\", \"emptycatchblock\")>]\n    member _.Run() =\n        try\n            failwith \"x\"\n        with _ ->\n            ()\n\n    member _.Other() =\n        try\n            failwith \"y\"\n        with _ ->\n            ()\n"

        let lines (violations: Violation list) =
            violations |> List.map (fun violation -> violation.Location.StartLine)

        Assert.Equal<int list>([ 14 ], engineViolations false "EmptyCatchBlock" text |> lines)
        Assert.Equal<int list>([ 8; 14 ], engineViolations true "EmptyCatchBlock" text |> lines |> List.sort)

    [<Fact>]
    let ``a primary constructor is the member only for violations at its own location`` () =
        let text =
            "module Sample\n\ntype W(a: int, b: int, c: int, d: int, e: int, f: int, g: int, h: int, i: int, j: int, k: int) =\n    member _.Total = a + b + c + d + e + f + g + h + i + j + k\n"

        let memberOf ruleName =
            engineViolations false ruleName text
            |> List.map (fun violation -> violation.Context.Type, violation.Context.Member)

        Assert.Equal<(string option * string option) list>([ Some "W", None ], memberOf "ShortClassName")
        Assert.Equal<(string option * string option) list>([ Some "W", Some "W" ], memberOf "ExcessiveParameterList")

    [<Fact>]
    let ``explicitness follows heap cells through aliases helpers and callbacks`` () =
        let result =
            Engine.run "0.1.0" (options [ fixture "normand-heap.fs" ] [ "explicitness" ] Json)

        Assert.Empty(result.Report.Errors)

        let expected =
            [ "insertThroughAlias", [ "ImplicitOutput" ]
              "insertThroughHelper", [ "ImplicitOutput" ]
              "uncalledSetter", []
              "replaceWithPrivate", []
              "privateListInsert", [ "ImplicitOutput" ]
              "privateListPure", []
              "separateFactories", []
              "returnedHolder", [ "ImplicitOutput" ]
              "oldMemberAliasPrivate", []
              "oldMemberAliasCaller", [ "ImplicitOutput" ]
              "fieldReplacementIndependent", [ "ImplicitOutput" ]
              "conditionalReplacement", [ "ImplicitOutput" ]
              "helperReplacement", []
              "recordCopyCaller", [ "ImplicitOutput" ]
              "eagerLambdaInsert", [ "ImplicitOutput" ]
              "directLambdaInsert", [ "ImplicitOutput" ]
              "callbackHelperInsert", [ "ImplicitOutput" ]
              "capturedAliasWrite", [ "ImplicitInput" ]
              "recordCopyReplaced", []
              "conditionalCallbackReplacement", [ "ImplicitOutput" ]
              "capturedAliasReplaced", [] ]

        for owner, rules in expected do
            let actual =
                result.Report.Violations
                |> List.filter (fun violation -> violation.Context.Member = Some owner)
                |> List.map _.RuleName
                |> List.sort

            Assert.True((rules = actual), $"{owner}: expected {rules}, got {actual}")
