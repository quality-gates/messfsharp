namespace MessFSharp

open System
open System.Collections.Generic
open System.Text.RegularExpressions
open FSharp.Compiler.Syntax
open Domain

[<System.Diagnostics.CodeAnalysis.SuppressMessage("messfsharp", "ExcessivePublicCount")>]
[<System.Diagnostics.CodeAnalysis.SuppressMessage("messfsharp", "TooManyMethods")>]
[<System.Diagnostics.CodeAnalysis.SuppressMessage("messfsharp", "TooManyPublicMethods")>]
[<System.Diagnostics.CodeAnalysis.SuppressMessage("messfsharp", "CyclomaticComplexity")>]
[<System.Diagnostics.CodeAnalysis.SuppressMessage("messfsharp", "NPathComplexity")>]
[<System.Diagnostics.CodeAnalysis.SuppressMessage("messfsharp", "ExcessiveMethodLength")>]
[<System.Diagnostics.CodeAnalysis.SuppressMessage("messfsharp", "CountInLoopExpression")>]
[<System.Diagnostics.CodeAnalysis.SuppressMessage("messfsharp", "ExcessiveParameterList")>]
[<System.Diagnostics.CodeAnalysis.SuppressMessage("messfsharp", "ExcessiveClassComplexity")>]
[<System.Diagnostics.CodeAnalysis.SuppressMessage("messfsharp", "ExcessiveClassLength")>]
module Model =
    type private ParameterInfo =
        { Name: string
          Line: int
          Column: int
          IsBoolean: bool }

    let private leadingCount (text: string) (character: char) =
        let mutable count = 0

        while count < text.Length && text[count] = character do
            count <- count + 1

        count

    let private declarationRegex pattern =
        Regex(pattern, RegexOptions.Compiled ||| RegexOptions.CultureInvariant)

    let private modulePattern =
        declarationRegex
            "^\\s*(?:(?<accessibility>private|internal|public)\\s+)?(?<kind>module|namespace)\\s+(?:(?:rec\\s+)|(?<accessibility>private|internal|public)\\s+)*(?<name>[^\\s=]+)"

    let private typePattern =
        declarationRegex
            "^\\s*type\\s+(?:(?<accessibility>private|internal|public)\\s+|(?:abstract|sealed|rec)\\s+|\\[<[^>]+>\\]\\s+)*(?:(?:'[A-Za-z_][\\w']*|\\([^)]*\\))\\s+)?(?<name>``[^`]+``|[A-Za-z_][\\w'.]*)"

    let private signatureValuePattern =
        declarationRegex "^\\s*val\\s+(``[^`]+``|[A-Za-z_][\\w']*)\\s*:"

    let private memberPattern =
        declarationRegex
            "^\\s*(?:(public|private|internal|protected)\\s+)?(?:(static)\\s+)?(?:(abstract\\s+member|abstract|override|default\\s+member|member)\\s+)(.+?)(?:\\s*=|\\s+with|\\s*:|$)"

    let private propertyKeywordPattern =
        declarationRegex "\\bmember\\s+val\\s|\\bwith\\s+(?:get|set)\\b"

    let private letPattern =
        declarationRegex
            "^\\s*let!?\\s+(?:(?:(?<accessibility>public|private|internal)|(?<modifier>inline|rec)|(?<mutable>mutable))\\s+)*(?<binding>.+?)\\s*="

    let private andPattern = declarationRegex "^\\s*and\\s+(?:(mutable)\\s+)?(.+?)\\s*="

    let private recordFieldPattern =
        declarationRegex "(?:^|[;{])\\s*(?:\\[<[^>]+>\\]\\s*)?(``[^`]+``|[A-Za-z_][\\w']*)\\s*:"

    let private classFieldPattern =
        declarationRegex
            "^\\s*(?:(static)\\s+)?(?:let|val)\\s+(?:(mutable)\\s+)?(``[^`]+``|[A-Za-z_][\\w']*)\\s*(?::|=)"

    let private unionCasePattern =
        declarationRegex "\\|\\s*(``[^`]+``|[A-Za-z_][\\w']*)"

    let private firstUnionCasePattern =
        declarationRegex "=\\s*(``[^`]+``|[A-Za-z_][\\w']*)"

    let private suppressionPattern =
        declarationRegex
            "SuppressMessage(?:Attribute)?\\s*\\(\\s*(?:\"[^\"]*\"\\s*,\\s*\"(?<positional>[^\"]+)\"|(?:[A-Za-z_]\\w*\\s*=\\s*\"[^\"]*\"\\s*,\\s*)*checkId\\s*=\\s*\"(?<named>[^\"]+)\")"

    let private namePattern =
        declarationRegex "(?:``[^`]+``|[A-Za-z_][\\w']*|[!%&*+\\-./<=>?@^|~:]+)"

    let private indentation (line: string) =
        line
        |> Seq.takeWhile (fun character -> character = ' ' || character = '\t')
        |> Seq.length

    let private isMeaningfulLine (line: string) =
        let trimmed = line.Trim()

        not (String.IsNullOrWhiteSpace trimmed)
        && not (trimmed.StartsWith("//", StringComparison.Ordinal))

    let private lineAt (lines: string array) lineNumber =
        if lineNumber >= 1 && lineNumber <= lines.Length then
            lines[lineNumber - 1]
        else
            ""

    let private sourceLocation (source: SourceFile) startLine endLine startColumn =
        let endText = lineAt source.Lines endLine

        { File = source.FullPath
          StartLine = startLine
          StartColumn = max 1 startColumn
          EndLine = endLine
          EndColumn = max 1 (endText.Length + 1) }

    let private sourceText (source: SourceFile) startLine endLine =
        source.Lines
        |> Array.skip (max 0 (startLine - 1))
        |> Array.take (max 0 (min source.Lines.Length endLine - max 0 (startLine - 1)))
        |> String.concat Environment.NewLine

    let private matchGroup (matchResult: Match) (groupName: string) =
        if matchResult.Success && matchResult.Groups[groupName].Success then
            Some(matchResult.Groups[groupName].Value)
        else
            None

    let private attributePrefixPattern =
        declarationRegex "^\\s*(?:\\[<[^[\\]]*>\\]\\s*)+"

    let private countOccurrences (haystack: string) (needle: string) =
        let mutable count = 0
        let mutable searchFrom = 0

        let mutable position =
            haystack.IndexOf(needle, searchFrom, StringComparison.Ordinal)

        while position >= 0 do
            count <- count + 1
            searchFrom <- position + needle.Length
            position <- haystack.IndexOf(needle, searchFrom, StringComparison.Ordinal)

        count

    let private precedingAttributes (lines: string array) lineNumber =
        let collected = ResizeArray<string>()
        let mutable index = lineNumber - 2
        let mutable keepGoing = true
        // Number of `>]` closers seen so far, scanning upward, that have not yet
        // been matched by a `[<` opener: while positive, we're inside the body
        // of a multiline attribute application and must keep consuming lines.
        let mutable unmatchedClosers = 0

        while index >= 0 && keepGoing do
            let line = lines[index]
            let text = line.Trim()
            let opens = countOccurrences line "[<"
            let closes = countOccurrences line ">]"

            if unmatchedClosers > 0 then
                collected.Add(line)
                unmatchedClosers <- max 0 (unmatchedClosers + closes - opens)
                index <- index - 1
            elif text.StartsWith("[<", StringComparison.Ordinal) then
                collected.Add(line)
                unmatchedClosers <- max 0 (closes - opens)
                index <- index - 1
            elif
                String.IsNullOrWhiteSpace text
                || text.StartsWith("//", StringComparison.Ordinal)
            then
                index <- index - 1
            elif closes > opens then
                collected.Add(line)
                unmatchedClosers <- closes - opens
                index <- index - 1
            else
                keepGoing <- false

        // Attribute brackets may share the declaration line, e.g. `[<Literal>] let x = 1`.
        let prefix = attributePrefixPattern.Match(lineAt lines lineNumber)

        if prefix.Success then
            collected.Add(prefix.Value)

        collected |> Seq.rev |> String.concat "\n"

    let private suppressedRules (lines: string array) lineNumber =
        let attributes = precedingAttributes lines lineNumber

        suppressionPattern.Matches(attributes)
        |> Seq.cast<Match>
        |> Seq.choose (fun item ->
            match matchGroup item "positional" with
            | Some checkId -> Some checkId
            | None -> matchGroup item "named")
        |> Set.ofSeq

    let private removeDecorations (value: string) =
        value.Trim()
        |> fun text ->
            if text.StartsWith("inline ", StringComparison.Ordinal) then
                text.Substring(7)
            else
                text
        |> fun text ->
            if text.StartsWith("rec ", StringComparison.Ordinal) then
                text.Substring(4)
            else
                text
        |> fun text ->
            if text.StartsWith("mutable ", StringComparison.Ordinal) then
                text.Substring(8)
            else
                text

    let private firstName (value: string) =
        let matchResult = namePattern.Match(removeDecorations value)

        if matchResult.Success then
            let name = matchResult.Value

            if Set.contains name (set [ "inline"; "rec"; "mutable"; "fun"; "function"; "this"; "self" ]) then
                None
            else
                Some name
        else
            None

    let private memberName (value: string) =
        let cleaned =
            value.Trim()
            |> fun text -> Regex.Replace(text, "^(public|private|internal|protected)\\s+", "")
            |> fun text ->
                if text.StartsWith("val ", StringComparison.Ordinal) then
                    text.Substring(4)
                else
                    text

        let dotted =
            Regex.Match(
                cleaned,
                "(?:this|self|base|[A-Za-z_][\\w']*)\\s*\\.\\s*(``[^`]+``|[A-Za-z_][\\w']*|[!%&*+\\-./<=>?@^|~:]+)"
            )

        if dotted.Success then
            Some dotted.Groups[1].Value
        else
            firstName cleaned

    let private scopeEnd (source: SourceFile) startLine startIndent kind =
        let mutable result = source.Lines.Length
        let mutable index = startLine
        let mutable found = false

        while index < source.Lines.Length && not found do
            let candidate = source.Lines[index]
            let trimmed = candidate.Trim()

            if isMeaningfulLine candidate then
                let candidateIndent = indentation candidate

                let unionContinuation =
                    kind = Type && trimmed.StartsWith("|", StringComparison.Ordinal)

                if candidateIndent <= startIndent && not unionContinuation then
                    result <- index
                    found <- true

            index <- index + 1

        result

    let private moduleScopeEnd (source: SourceFile) startLine startIndent =
        let mutable result = source.Lines.Length
        let mutable index = startLine
        let mutable found = false

        while index < source.Lines.Length && not found do
            let candidate = source.Lines[index]

            if isMeaningfulLine candidate && indentation candidate <= startIndent then
                let trimmed = candidate.TrimStart()

                if
                    Regex.IsMatch(
                        trimmed,
                        "^(?:(?:private|internal|public)\\s+)?(?:module|namespace)(?:\\s+(?:rec|private|internal|public))*\\b"
                    )
                then
                    result <- index
                    found <- true

            index <- index + 1

        result

    let private namespaceScopeEnd (source: SourceFile) startLine startIndent =
        let mutable result = source.Lines.Length
        let mutable index = startLine
        let mutable found = false

        while index < source.Lines.Length && not found do
            let candidate = source.Lines[index]

            if isMeaningfulLine candidate && indentation candidate <= startIndent then
                let trimmed = candidate.TrimStart()

                if
                    Regex.IsMatch(
                        trimmed,
                        "^(?:(?:private|internal|public)\\s+)?namespace(?:\\s+rec|\\s+private|\\s+internal|\\s+public)*\\b"
                    )
                then
                    result <- index
                    found <- true

            index <- index + 1

        result

    let private isLiteralDeclaration (lines: string array) lineNumber =
        let attributes = precedingAttributes lines lineNumber
        attributes.IndexOf("Literal", StringComparison.OrdinalIgnoreCase) >= 0

    let private isCompilerGeneratedDeclaration (lines: string array) lineNumber =
        let attributes = precedingAttributes lines lineNumber
        attributes.IndexOf("CompilerGenerated", StringComparison.OrdinalIgnoreCase) >= 0

    let private isBooleanText (text: string) =
        let sourceForText = SourceFile.ofText "<declaration>" Implementation text

        let tokens = Scanner.scan sourceForText

        let isBoolName (name: string) =
            name.Equals("bool", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Boolean", StringComparison.OrdinalIgnoreCase)

        let isBoolTypeTokens (toks: SyntaxToken array) =
            let unparenthesized = toks |> Array.filter (fun t -> t.Text <> "(" && t.Text <> ")")

            match unparenthesized with
            | [| t |] when isBoolName t.Text -> true
            | [| sys; dot; b |] when sys.Text = "System" && dot.Text = "." && isBoolName b.Text -> true
            | _ -> false

        // Look for top-level '=' outside parentheses, brackets, and braces
        let mutable parenDepth = 0
        let mutable bracketDepth = 0
        let mutable braceDepth = 0
        let mutable equalsIndex = -1

        let mutable i = 0

        while i < tokens.Length && equalsIndex < 0 do
            match tokens[i].Text with
            | "(" -> parenDepth <- parenDepth + 1
            | ")" ->
                if parenDepth > 0 then
                    parenDepth <- parenDepth - 1
            | "[" -> bracketDepth <- bracketDepth + 1
            | "]" ->
                if bracketDepth > 0 then
                    bracketDepth <- bracketDepth - 1
            | "{" -> braceDepth <- braceDepth + 1
            | "}" ->
                if braceDepth > 0 then
                    braceDepth <- braceDepth - 1
            | "=" when parenDepth = 0 && bracketDepth = 0 && braceDepth = 0 -> equalsIndex <- i
            | _ -> ()

            i <- i + 1

        if equalsIndex >= 0 then
            // Look for top-level ':' before '='
            let mutable colonIndex = -1
            parenDepth <- 0
            bracketDepth <- 0
            braceDepth <- 0

            for j in 0 .. equalsIndex - 1 do
                match tokens[j].Text with
                | "(" -> parenDepth <- parenDepth + 1
                | ")" ->
                    if parenDepth > 0 then
                        parenDepth <- parenDepth - 1
                | "[" -> bracketDepth <- bracketDepth + 1
                | "]" ->
                    if bracketDepth > 0 then
                        bracketDepth <- bracketDepth - 1
                | "{" -> braceDepth <- braceDepth + 1
                | "}" ->
                    if braceDepth > 0 then
                        braceDepth <- braceDepth - 1
                | ":" when parenDepth = 0 && bracketDepth = 0 && braceDepth = 0 -> colonIndex <- j
                | _ -> ()

            if colonIndex >= 0 then
                let returnTypeTokens = tokens[colonIndex + 1 .. equalsIndex - 1]

                if isBoolTypeTokens returnTypeTokens then
                    true
                else
                    let lastArrow = returnTypeTokens |> Array.tryFindIndexBack (fun t -> t.Text = "->")

                    match lastArrow with
                    | Some idx when idx + 1 < returnTypeTokens.Length -> isBoolTypeTokens returnTypeTokens[idx + 1 ..]
                    | _ -> false
            else
                // No return type annotation before '='.
                // Check if the body immediately returns true or false
                let bodyTokens = tokens[equalsIndex + 1 ..]

                if
                    bodyTokens.Length > 0
                    && bodyTokens[0].Kind = Keyword
                    && (bodyTokens[0].Text = "true" || bodyTokens[0].Text = "false")
                then
                    if bodyTokens.Length > 1 && bodyTokens[1].Text = "." then
                        false
                    else
                        true
                else
                    false
        else
            // No '=': abstract member, signature line, or parameter annotation
            let lastArrow = tokens |> Array.tryFindIndexBack (fun t -> t.Text = "->")

            match lastArrow with
            | Some idx when idx + 1 < tokens.Length -> isBoolTypeTokens tokens[idx + 1 ..]
            | _ ->
                let mutable colonIndex = -1
                parenDepth <- 0
                bracketDepth <- 0
                braceDepth <- 0

                for j in 0 .. tokens.Length - 1 do
                    match tokens[j].Text with
                    | "(" -> parenDepth <- parenDepth + 1
                    | ")" ->
                        if parenDepth > 0 then
                            parenDepth <- parenDepth - 1
                    | "[" -> bracketDepth <- bracketDepth + 1
                    | "]" ->
                        if bracketDepth > 0 then
                            bracketDepth <- bracketDepth - 1
                    | "{" -> braceDepth <- braceDepth + 1
                    | "}" ->
                        if braceDepth > 0 then
                            braceDepth <- braceDepth - 1
                    | ":" when parenDepth = 0 && bracketDepth = 0 && braceDepth = 0 -> colonIndex <- j
                    | _ -> ()

                if colonIndex >= 0 && colonIndex + 1 < tokens.Length then
                    isBoolTypeTokens tokens[colonIndex + 1 ..]
                else
                    false

    let private signatureParameterCount (line: string) =
        let arrowCount = Regex.Matches(line, "->").Count

        if arrowCount = 0 then
            0
        else
            let firstArrow = line.IndexOf("->", StringComparison.Ordinal)
            let firstParameterGroup = line.Substring(0, firstArrow)
            let tupleParameters = firstParameterGroup.Split('*').Length
            max arrowCount tupleParameters

    let private parseParameterInfos (text: string) (rawDeclarationName: string) =
        let declarationName = rawDeclarationName.Trim('`')

        let sourceForDeclaration = SourceFile.ofText "<declaration>" Implementation text

        let tokens = Scanner.scan sourceForDeclaration

        let nameIndex =
            tokens |> Array.tryFindIndex (fun token -> token.Text = declarationName)

        let isOperatorSyntaxName =
            declarationName
            |> Seq.exists (fun character -> "!%&*+-./<=>?@^|~:".IndexOf(character) >= 0)

        match nameIndex with
        | None -> []
        | Some _ when isOperatorSyntaxName -> []
        | Some index ->
            let parameters = ResizeArray<ParameterInfo>()
            let mutable currentName: (string * int * int) option = None
            let mutable currentIsBoolean = false
            let mutable inType = false
            let mutable parenthesisDepth = 0
            let mutable bracketDepth = 0
            let mutable braceDepth = 0
            let mutable angleDepth = 0
            let mutable parameterTypeDepth: (int * int * int) option = None
            let mutable doneWithParameters = false
            let mutable afterAccessorMarker = false

            let flush () =
                match currentName with
                | Some(name, line, column) ->
                    parameters.Add(
                        { Name = name
                          Line = line
                          Column = column
                          IsBoolean = currentIsBoolean }
                    )
                | None -> ()

                currentName <- None
                currentIsBoolean <- false

            let isTopLevel () =
                parenthesisDepth = 0 && bracketDepth = 0 && braceDepth = 0

            let startTypeAnnotation () =
                if not inType then
                    inType <- true

                    if isTopLevel () then
                        parameterTypeDepth <- None
                    else
                        parameterTypeDepth <- Some(parenthesisDepth, bracketDepth, braceDepth)

            let finishTypeAnnotation () =
                inType <- false
                parameterTypeDepth <- None

            let typeAnnotationEndsAtCurrentDepth () =
                match parameterTypeDepth with
                | Some(typeParenthesisDepth, typeBracketDepth, typeBraceDepth) ->
                    parenthesisDepth < typeParenthesisDepth
                    || bracketDepth < typeBracketDepth
                    || braceDepth < typeBraceDepth
                | None -> false

            let ignoredIdentifier value =
                Set.contains
                    value
                    (set
                        [ "as"
                          "base"
                          "do"
                          "done"
                          "else"
                          "for"
                          "function"
                          "if"
                          "in"
                          "let"
                          "match"
                          "member"
                          "new"
                          "of"
                          "or"
                          "override"
                          "rec"
                          "self"
                          "static"
                          "then"
                          "this"
                          "try"
                          "type"
                          "use"
                          "when"
                          "with" ])

            if index + 1 < tokens.Length then
                for tokenIndex in index + 1 .. tokens.Length - 1 do
                    let token = tokens[tokenIndex]

                    if not doneWithParameters then
                        match token.Text with
                        | "=" when isTopLevel () ->
                            flush ()
                            doneWithParameters <- true
                        | "->" when isTopLevel () && not inType ->
                            flush ()
                            doneWithParameters <- true
                        | "with" when isTopLevel () -> afterAccessorMarker <- true
                        | ":" when not (parenthesisDepth = 0 && bracketDepth = 0 && braceDepth = 0) ->
                            startTypeAnnotation ()
                        | ":" ->
                            if not inType then
                                flush ()

                            startTypeAnnotation ()
                        | "," when inType && angleDepth = 0 ->
                            finishTypeAnnotation ()
                            flush ()
                        | ("," | ";") when not inType -> flush ()
                        | ")" ->
                            if parenthesisDepth > 0 then
                                parenthesisDepth <- parenthesisDepth - 1

                            if inType && typeAnnotationEndsAtCurrentDepth () then
                                finishTypeAnnotation ()

                            flush ()
                        | "]" ->
                            if bracketDepth > 0 then
                                bracketDepth <- bracketDepth - 1

                            if inType && typeAnnotationEndsAtCurrentDepth () then
                                finishTypeAnnotation ()

                            flush ()
                        | "}" ->
                            if braceDepth > 0 then
                                braceDepth <- braceDepth - 1

                            if inType && typeAnnotationEndsAtCurrentDepth () then
                                finishTypeAnnotation ()

                            flush ()
                        | "(" ->
                            if not inType && isTopLevel () then
                                flush ()

                            parenthesisDepth <- parenthesisDepth + 1
                        | "[" ->
                            if not inType && isTopLevel () then
                                flush ()

                            bracketDepth <- bracketDepth + 1
                        | "{" ->
                            if not inType && isTopLevel () then
                                flush ()

                            braceDepth <- braceDepth + 1
                        | "<" -> angleDepth <- angleDepth + 1
                        | _ when
                            token.Kind = Operator
                            && token.Text.StartsWith(">", StringComparison.Ordinal)
                            && angleDepth > 0
                            ->
                            angleDepth <- max 0 (angleDepth - leadingCount token.Text '>')
                        | _ when angleDepth > 0 -> ()
                        | _ when inType ->
                            if
                                token.Text.Equals("bool", StringComparison.OrdinalIgnoreCase)
                                || token.Text.Equals("Boolean", StringComparison.OrdinalIgnoreCase)
                            then
                                currentIsBoolean <- true
                        | _ when token.Kind = Identifier ->
                            let value = token.Text.Trim('`')

                            if
                                afterAccessorMarker
                                && (value.Equals("get", StringComparison.OrdinalIgnoreCase)
                                    || value.Equals("set", StringComparison.OrdinalIgnoreCase))
                            then
                                afterAccessorMarker <- false
                            elif not (ignoredIdentifier value) && value <> "_" then
                                // Inside a pattern such as `(Some value)` an uppercase identifier is a union
                                // case, so the following identifier replaces it. At top level, juxtaposed
                                // identifiers are always separate parameters.
                                match currentName with
                                | Some(prev, _, _) when not (isTopLevel ()) && prev.Length > 0 && Char.IsUpper(prev[0]) ->
                                    ()
                                | Some _ -> flush ()
                                | None -> ()

                                currentName <- Some(value, token.Line, token.Column)
                        | _ -> ()

                flush ()

            parameters |> Seq.toList

    let private makeDeclaration
        (source: SourceFile)
        (name: string)
        kind
        line
        startColumn
        parent
        parentKind
        parentStartLine
        (accessibility: string)
        isMutable
        isStatic
        isLiteral
        isRecord
        isUnion
        isClassLike
        isFunction
        isModuleLevel
        parameterCount
        scopeStart
        scopeEnd
        bodyStart
        bodyEnd
        (text: string)
        =
        let normalizedName = name.Trim('`')

        { Name = normalizedName
          Kind = kind
          Location = sourceLocation source line bodyEnd startColumn
          Parent = parent
          ParentKind = parentKind
          ParentStartLine = parentStartLine
          Accessibility = accessibility
          IsMutable = isMutable
          IsStatic = isStatic
          IsPrivate = accessibility = "private"
          IsPublic =
            accessibility = "public"
            || (accessibility = ""
                && (isModuleLevel
                    || kind = Member
                    || kind = Property
                    || kind = Constructor
                    || kind = Type))
          IsCompilerGenerated = isCompilerGeneratedDeclaration source.Lines line
          IsIgnored = normalizedName = "_" || normalizedName.StartsWith("_", StringComparison.Ordinal)
          IsLiteral = isLiteral
          IsRecord = isRecord
          IsUnion = isUnion
          IsClassLike = isClassLike
          IsInterface = false
          TypeShape =
            if isRecord then RecordType
            elif isUnion then UnionType
            elif isClassLike then ClassType
            else NotAType
          IsFunction = isFunction
          IsModuleLevel = isModuleLevel
          IsBoolean = isBooleanText text
          SuppressedRules = suppressedRules source.Lines line
          ParameterCount = parameterCount
          ScopeStartLine = scopeStart
          ScopeEndLine = scopeEnd
          BodyStartLine = bodyStart
          BodyEndLine = bodyEnd
          VisibleFrom = bodyEnd + 1, 1
          Text = text }

    let private nearestParent (declarations: Declaration list) line =
        declarations
        |> List.filter (fun declaration ->
            (declaration.Kind = Module
             || declaration.Kind = Namespace
             || declaration.Kind = Type)
            && declaration.Location.StartLine < line
            && declaration.ScopeStartLine <= line
            && declaration.ScopeEndLine >= line)
        |> List.sortByDescending (fun declaration -> declaration.Location.StartLine)
        |> List.tryHead

    let private enclosingBody (declarations: Declaration list) line =
        declarations
        |> List.filter (fun declaration ->
            (declaration.Kind = Function
             || declaration.Kind = Member
             || declaration.Kind = Property
             || declaration.Kind = Value)
            && declaration.Location.StartLine < line
            && declaration.ScopeStartLine <= line
            && declaration.ScopeEndLine >= line)
        |> List.sortByDescending (fun declaration -> declaration.Location.StartLine)
        |> List.tryHead

    let private nearestDeclarationParent (declarations: Declaration list) line =
        match enclosingBody declarations line with
        | Some body -> Some body
        | None -> nearestParent declarations line

    let private referenceScope (declarations: Declaration list) (declaration: Declaration) sourceLineCount =
        // A field or a let-bound binding directly in a type body is visible in the whole type body.
        // Members can call a type-local helper from any member, before or after its declaration.
        if
            declaration.Kind = Field
            || ((declaration.Kind = Value || declaration.Kind = Function)
                && declaration.ParentKind = Some Type)
        then
            declarations
            |> List.filter (fun candidate ->
                candidate.Kind = Type
                && candidate.Name = defaultArg declaration.Parent ""
                && (match declaration.ParentStartLine with
                    | Some line -> candidate.Location.StartLine = line
                    | None -> true)
                && candidate.ScopeStartLine <= declaration.Location.StartLine
                && candidate.ScopeEndLine >= declaration.Location.StartLine)
            |> List.sortByDescending (fun candidate -> candidate.ScopeStartLine)
            |> List.tryHead
            |> Option.map (fun owner -> owner.ScopeStartLine, owner.ScopeEndLine)
            |> Option.defaultValue (declaration.ScopeStartLine, declaration.ScopeEndLine)
        elif
            declaration.Kind = Parameter
            || ((declaration.Kind = Value || declaration.Kind = Function)
                && not declaration.IsModuleLevel)
        then
            declarations
            |> List.filter (fun candidate ->
                (candidate.Kind = Function
                 || candidate.Kind = Member
                 || candidate.Kind = Property
                 || candidate.Kind = Value)
                && candidate.Location.StartLine < declaration.Location.StartLine
                && candidate.ScopeStartLine <= declaration.Location.StartLine
                && candidate.ScopeEndLine >= declaration.Location.StartLine)
            |> List.sortByDescending (fun candidate -> candidate.Location.StartLine)
            |> List.tryHead
            |> Option.map (fun enclosing -> enclosing.ScopeStartLine, enclosing.ScopeEndLine)
            |> Option.defaultValue (declaration.ScopeStartLine, declaration.ScopeEndLine)
        else
            1, sourceLineCount

    // Calculate each reference scope one time and resolve each token one time.
    // Recalculation for each token makes analysis time grow with the cube of the declaration count.
    let private referenceCountsByDeclaration
        (tokens: SyntaxToken array)
        (declarations: Declaration list)
        sourceLineCount
        =
        let identity (declaration: Declaration) =
            declaration.Name, declaration.Kind, declaration.Location.StartLine

        let candidatesByName =
            declarations
            |> List.map (fun declaration -> declaration, referenceScope declarations declaration sourceLineCount)
            |> List.groupBy (fun (declaration, _) -> declaration.Name)
            |> Map.ofList

        // A value is not visible in its own right-hand side. This keeps `let x = x + 1` a use of the outer `x`.
        let insideValueBody (token: SyntaxToken) (candidate: Declaration) =
            candidate.Kind = Value
            && not candidate.IsFunction
            && (token.Line, token.Column) < candidate.VisibleFrom

        // A type-local binding is visible in the whole type body, so a member before
        // the declaration can still use it. Other bindings are visible only from their line.
        let isTypeLocal (candidate: Declaration) =
            (candidate.Kind = Value || candidate.Kind = Function)
            && candidate.ParentKind = Some Type

        let visibleAt (token: SyntaxToken) (candidate: Declaration, (startLine, endLine)) =
            (candidate.Location.StartLine <= token.Line || isTypeLocal candidate)
            && not (insideValueBody token candidate)
            && token.Line >= startLine
            && token.Line <= endLine

        let innermostFirst (left: Declaration, (leftStart, _)) (right: Declaration, (rightStart, _)) =
            if leftStart <> rightStart then
                compare rightStart leftStart
            else
                compare right.Location.StartLine left.Location.StartLine

        let resolve (token: SyntaxToken) =
            Map.tryFind token.Text candidatesByName
            |> Option.bind (fun candidates ->
                candidates
                |> List.filter (visibleAt token)
                |> List.sortWith innermostFirst
                |> List.tryHead
                |> Option.map (fst >> identity))

        let resolvedCounts =
            tokens |> Array.choose resolve |> Array.countBy id |> Map.ofArray

        let declarationReference (declaration: Declaration) =
            if declaration.Kind = Value && not declaration.IsFunction then
                1
            else
                0

        declarations
        |> List.map (fun declaration ->
            (declaration.Name, declaration.Location.StartLine),
            declarationReference declaration
            + (Map.tryFind (identity declaration) resolvedCounts |> Option.defaultValue 0))
        |> Map.ofList

    let private complexity (tokens: SyntaxToken array) startLine endLine =
        let within (token: SyntaxToken) =
            token.Line >= startLine && token.Line <= endLine

        let branchWords = set [ "if"; "elif"; "for"; "while"; "try"; "when" ]

        let wordBranches =
            tokens
            |> Array.filter within
            |> Array.sumBy (fun token -> if branchWords.Contains(token.Text) then 1 else 0)

        let matchBranches =
            tokens
            |> Array.filter within
            |> Array.sumBy (fun token -> if token.Text = "match" then 1 else 0)

        let isLiteralDelimiter index =
            (index > 0 && (tokens[index - 1].Text = "[" || tokens[index - 1].Text = "{"))
            || (index + 1 < tokens.Length
                && (tokens[index + 1].Text = "]" || tokens[index + 1].Text = "}"))

        let caseBranches =
            tokens
            |> Array.mapi (fun index token -> index, token)
            |> Array.sumBy (fun (index, token) ->
                if within token && token.Text = "|" && not (isLiteralDelimiter index) then
                    1
                else
                    0)

        let shortCircuitBranches =
            tokens
            |> Array.filter within
            |> Array.sumBy (fun token -> if token.Text = "&&" || token.Text = "||" then 1 else 0)

        max
            1
            (1
             + wordBranches
             + matchBranches
             + max 0 (caseBranches - matchBranches)
             + shortCircuitBranches)

    let private nPath (tokens: SyntaxToken array) startLine endLine =
        let within (token: SyntaxToken) =
            token.Line >= startLine && token.Line <= endLine

        let scopedTokens = tokens |> Array.filter within

        let count tokenText =
            scopedTokens
            |> Array.sumBy (fun token -> if token.Text = tokenText then 1 else 0)

        let multiply left right =
            if right > 0 && left > Int32.MaxValue / right then
                Int32.MaxValue
            else
                left * right

        let add left right =
            if right > Int32.MaxValue - left then
                Int32.MaxValue
            else
                left + right

        let powerOfTwo exponent =
            [ 1..exponent ] |> List.fold (fun value _ -> multiply value 2) 1

        let ifStarts = ResizeArray<int>()
        let ifThens = ResizeArray<int option>()
        let ifElses = ResizeArray<int option>()
        let stack = ResizeArray<int>()

        let findTopmost predicate =
            let mutable position = stack.Count - 1
            let mutable found = None

            while position >= 0 && found.IsNone do
                let candidate = stack[position]

                if predicate candidate then
                    found <- Some(position, candidate)
                else
                    position <- position - 1

            found

        for index in 0 .. scopedTokens.Length - 1 do
            match scopedTokens[index].Text with
            | "if" ->
                ifStarts.Add(index)
                ifThens.Add(None)
                ifElses.Add(None)
                stack.Add(ifStarts.Count - 1)
            | "elif" ->
                match
                    findTopmost (fun candidate ->
                        ifThens[candidate].IsSome
                        && ifElses[candidate].IsNone
                        && scopedTokens[ifStarts[candidate]].Column <= scopedTokens[index].Column)
                with
                | Some(stackPosition, candidate) ->
                    ifElses[candidate] <- Some index
                    stack.RemoveAt(stackPosition)
                | None -> ()

                ifStarts.Add(index)
                ifThens.Add(None)
                ifElses.Add(None)
                stack.Add(ifStarts.Count - 1)
            | "then" ->
                match findTopmost (fun candidate -> ifThens[candidate].IsNone) with
                | Some(_, candidate) -> ifThens[candidate] <- Some index
                | None -> ()
            | "else" ->
                match
                    findTopmost (fun candidate ->
                        ifThens[candidate].IsSome
                        && ifElses[candidate].IsNone
                        && scopedTokens[ifStarts[candidate]].Column <= scopedTokens[index].Column)
                with
                | Some(stackPosition, candidate) ->
                    ifElses[candidate] <- Some index
                    stack.RemoveAt(stackPosition)
                | None -> ()
            | _ -> ()

        let findEnd startIndex anchorIndex =
            let startColumn = scopedTokens[startIndex].Column
            let anchorLine = scopedTokens[anchorIndex].Line
            let mutable index = anchorIndex + 1
            let mutable result = scopedTokens.Length

            while index < scopedTokens.Length && result = scopedTokens.Length do
                let token = scopedTokens[index]

                if token.Text = ";" || (token.Line > anchorLine && token.Column <= startColumn) then
                    result <- index
                else
                    index <- index + 1

            result

        let decisions =
            [ 0 .. ifStarts.Count - 1 ]
            |> List.choose (fun index ->
                match ifThens[index] with
                | Some thenIndex ->
                    let anchorIndex = defaultArg ifElses[index] thenIndex

                    Some(ifStarts[index], thenIndex, ifElses[index], findEnd ifStarts[index] anchorIndex)
                | None -> None)

        let rec paths startIndex endExclusive =
            let topLevelDecisions =
                decisions
                |> List.filter (fun decision ->
                    let decisionStartIndex, _, _, _ = decision

                    decisionStartIndex >= startIndex
                    && decisionStartIndex < endExclusive
                    && not (
                        decisions
                        |> List.exists (fun parent ->
                            let parentStartIndex, _, _, parentEndExclusive = parent

                            parentStartIndex >= startIndex
                            && parentStartIndex < decisionStartIndex
                            && parentEndExclusive > decisionStartIndex
                            && parentEndExclusive <= endExclusive)
                    ))

            topLevelDecisions
            |> List.fold
                (fun result decision ->
                    let _decisionStartIndex, thenIndex, elseIndex, decisionEndExclusive = decision
                    let thenEnd = defaultArg elseIndex decisionEndExclusive
                    let thenPaths = paths (thenIndex + 1) thenEnd

                    let elsePaths =
                        elseIndex
                        |> Option.map (fun elseIndex -> paths elseIndex decisionEndExclusive)
                        |> Option.defaultValue 1

                    multiply result (add thenPaths elsePaths))
                1

        let binaryDecisions =
            count "for" + count "while" + count "try" + count "&&" + count "||"

        let ifPaths =
            if List.isEmpty decisions then
                1
            else
                paths 0 scopedTokens.Length

        let matchStarts =
            scopedTokens
            |> Array.mapi (fun index token -> index, token)
            |> Array.choose (fun (index, token) ->
                if token.Text = "match" || token.Text = "function" then
                    Some(index, token)
                else
                    None)

        let matchPathFactors =
            matchStarts
            |> Array.mapi (fun matchIndex (matchTokenIndex, matchToken) ->
                let owned tokenText =
                    scopedTokens
                    |> Array.mapi (fun tokenIndex token -> tokenIndex, token)
                    |> Array.choose (fun (tokenIndex, token) ->
                        if
                            token.Text = tokenText
                            && tokenIndex > matchTokenIndex
                            && token.Column >= matchToken.Column
                        then
                            Some(tokenIndex, token)
                        else
                            None)
                    |> Array.filter (fun (tokenIndex, token) ->
                        matchStarts
                        |> Array.mapi (fun candidateIndex (candidateTokenIndex, candidateToken) ->
                            candidateIndex, candidateTokenIndex, candidateToken)
                        |> Array.filter (fun (_, candidateTokenIndex, candidateToken) ->
                            candidateTokenIndex < tokenIndex && candidateToken.Column <= token.Column)
                        |> Array.tryLast
                        |> Option.map (fun (candidateIndex, _, _) -> candidateIndex = matchIndex)
                        |> Option.defaultValue false)
                    |> Array.length

                max 1 (owned "|" + owned "when"))

        let matchPaths = matchPathFactors |> Array.fold multiply 1

        multiply (multiply ifPaths (powerOfTwo binaryDecisions)) matchPaths

    let private lineCount startLine endLine = max 1 (endLine - startLine + 1)

    let private buildBaseDeclarations source (facts: SyntaxModel.Facts) =
        let declarations = ResizeArray<Declaration>()

        let destructuredBindingLines =
            facts.Declarations
            |> List.choose (fun fact ->
                match fact.Kind with
                | SyntaxModel.DestructuredBindingFact -> Some fact.Location.StartLine
                | _ -> None)
            |> Set.ofList

        let activePatternBindingLines =
            facts.Declarations
            |> List.choose (fun fact ->
                match fact.Kind with
                | SyntaxModel.BindingFact when fact.Name.StartsWith("|", StringComparison.Ordinal) ->
                    Some fact.Location.StartLine
                | _ -> None)
            |> Set.ofList

        let implicitInputBindings =
            facts.Declarations
            |> List.choose (fun fact ->
                match fact.Kind with
                | SyntaxModel.BindingFact when fact.HasImplicitInput -> Some(fact.Location.StartLine, fact.Name)
                | _ -> None)
            |> Set.ofList

        // The first member binding on a line gives the member kind of the declaration on that line.
        let memberBindingKinds =
            facts.Declarations
            |> List.filter (fun fact -> fact.Kind = SyntaxModel.BindingFact && fact.IsMember)
            |> List.sortBy (fun fact -> fact.Location.StartLine, fact.Location.StartColumn)
            |> List.distinctBy (fun fact -> fact.Location.StartLine)
            |> List.map (fun fact -> fact.Location.StartLine, fact.IsProperty)
            |> Map.ofList

        for lineNumber in 1 .. source.Lines.Length do
            let line = source.Lines[lineNumber - 1]
            let indent = indentation line

            let add
                name
                kind
                accessibility
                isMutable
                isStatic
                isRecord
                isUnion
                isClassLike
                isFunction
                isModuleLevel
                parameterCount
                scopeEndLine
                =
                let declarationText = sourceText source lineNumber scopeEndLine

                declarations.Add(
                    makeDeclaration
                        source
                        name
                        kind
                        lineNumber
                        (indent + 1)
                        None
                        None
                        None
                        accessibility
                        isMutable
                        isStatic
                        (isLiteralDeclaration source.Lines lineNumber)
                        isRecord
                        isUnion
                        isClassLike
                        isFunction
                        isModuleLevel
                        parameterCount
                        lineNumber
                        scopeEndLine
                        lineNumber
                        scopeEndLine
                        declarationText
                )

            let moduleMatch = modulePattern.Match(line)

            if moduleMatch.Success then
                let kind =
                    if moduleMatch.Groups["kind"].Value = "module" then
                        Module
                    else
                        Namespace

                let endLine =
                    if kind = Module then
                        moduleScopeEnd source lineNumber indent
                    else
                        namespaceScopeEnd source lineNumber indent

                add
                    moduleMatch.Groups["name"].Value
                    kind
                    (defaultArg (matchGroup moduleMatch "accessibility") "")
                    false
                    false
                    false
                    false
                    false
                    false
                    true
                    0
                    endLine
            else
                let typeMatch = typePattern.Match(line)

                if typeMatch.Success then
                    let endLine = scopeEnd source lineNumber indent Type
                    let body = sourceText source lineNumber endLine
                    let bodyLines = source.Lines[(lineNumber - 1) .. (endLine - 1)]

                    let isRecord =
                        Regex.IsMatch(line, "=\\s*(?:struct\\s+)?\\{")
                        || (bodyLines
                            |> Array.exists (fun bodyLine ->
                                bodyLine.TrimStart().StartsWith("{", StringComparison.Ordinal)))

                    let isUnion =
                        bodyLines
                        |> Array.mapi (fun offset bodyLine -> lineNumber + offset, bodyLine)
                        |> Array.exists (fun (bodyLineNumber, bodyLine) ->
                            (bodyLineNumber = lineNumber
                             && Regex.IsMatch(bodyLine, "=.+\\|\\s*(``[^`]+``|[A-Za-z_][\\w']*)"))
                            || (bodyLineNumber > lineNumber
                                && indentation bodyLine <= indent + 4
                                && unionCasePattern.IsMatch(bodyLine)))

                    let isClassLike =
                        not isRecord
                        && not isUnion
                        && (Regex.IsMatch(line, "^\\s*type\\s+.*\\([^)]*\\)\\s*=")
                            || body.IndexOf("member", StringComparison.Ordinal) >= 0
                            || body.IndexOf("class", StringComparison.Ordinal) >= 0
                            || body.IndexOf("let ", StringComparison.Ordinal) >= 0
                            || body.IndexOf("abstract", StringComparison.Ordinal) >= 0)

                    add
                        typeMatch.Groups["name"].Value
                        Type
                        (defaultArg (matchGroup typeMatch "accessibility") "")
                        false
                        false
                        isRecord
                        isUnion
                        isClassLike
                        false
                        true
                        0
                        endLine
                else
                    let signatureMatch =
                        if source.Kind = Signature then
                            signatureValuePattern.Match(line)
                        else
                            Match.Empty

                    if signatureMatch.Success then
                        let name = signatureMatch.Groups[1].Value
                        let endLine = scopeEnd source lineNumber indent Function
                        let parent = nearestDeclarationParent (declarations |> Seq.toList) lineNumber

                        let moduleLevel =
                            match parent with
                            | Some parent when parent.Kind = Type -> false
                            | _ -> enclosingBody (declarations |> Seq.toList) lineNumber |> Option.isNone

                        let declarationText = sourceText source lineNumber endLine

                        declarations.Add(
                            makeDeclaration
                                source
                                name
                                Function
                                lineNumber
                                (indent + 1)
                                (parent |> Option.map (fun item -> item.Name))
                                (parent |> Option.map (fun item -> item.Kind))
                                (parent |> Option.map (fun item -> item.Location.StartLine))
                                ""
                                false
                                false
                                (isLiteralDeclaration source.Lines lineNumber)
                                false
                                false
                                false
                                true
                                moduleLevel
                                (signatureParameterCount line)
                                lineNumber
                                endLine
                                lineNumber
                                endLine
                                declarationText
                        )
                    else
                        let memberMatch = memberPattern.Match(line)

                        if memberMatch.Success then
                            let memberText = memberMatch.Groups[4].Value

                            let memberAccess =
                                Regex.Match(memberText, "^(public|private|internal|protected)\\s+")

                            match memberName memberText with
                            | Some name ->
                                let endLine = scopeEnd source lineNumber indent Member
                                let declarationText = sourceText source lineNumber endLine

                                let accessibility =
                                    defaultArg
                                        (matchGroup memberMatch "1")
                                        (if memberAccess.Success then
                                             memberAccess.Groups[1].Value
                                         else
                                             "")

                                let isStatic = (matchGroup memberMatch "2").IsSome
                                let parsedParameterCount = parseParameterInfos declarationText name |> List.length

                                let parameterCount =
                                    if parsedParameterCount = 0 && line.Contains("->", StringComparison.Ordinal) then
                                        max parsedParameterCount (signatureParameterCount line)
                                    else
                                        parsedParameterCount

                                let kind =
                                    match Map.tryFind lineNumber memberBindingKinds with
                                    | Some true -> Property
                                    | Some false -> Member
                                    | None ->
                                        // Auto-properties and abstract members have no binding.
                                        let propertyLike =
                                            propertyKeywordPattern.IsMatch line
                                            || (parameterCount = 0
                                                && memberText.IndexOf('(') < 0
                                                && (line.Contains("=", StringComparison.Ordinal)
                                                    || line.Contains(":", StringComparison.Ordinal)))

                                        if propertyLike then Property else Member

                                add
                                    name
                                    kind
                                    accessibility
                                    false
                                    isStatic
                                    false
                                    false
                                    true
                                    (parameterCount > 0)
                                    false
                                    parameterCount
                                    endLine
                            | None -> ()
                        else
                            let letMatch = letPattern.Match(line)

                            if
                                letMatch.Success
                                && not (
                                    destructuredBindingLines.Contains lineNumber
                                    || activePatternBindingLines.Contains lineNumber
                                )
                            then
                                match firstName letMatch.Groups["binding"].Value with
                                | Some name ->
                                    let endLine = scopeEnd source lineNumber indent Function
                                    let declarationText = sourceText source lineNumber endLine
                                    let namedParameterCount = parseParameterInfos declarationText name |> List.length
                                    let bindingText = letMatch.Groups["binding"].Value.Trim()

                                    let hasImplicitInput = Set.contains (lineNumber, name) implicitInputBindings

                                    // A `function` body takes one input that the binding pattern does not name.
                                    let parameterCount =
                                        if hasImplicitInput then
                                            max namedParameterCount 1
                                        else
                                            namedParameterCount

                                    let hasExplicitParameterGroup =
                                        bindingText.Length > name.Length
                                        && bindingText
                                            .Substring(name.Length)
                                            .TrimStart()
                                            .StartsWith("(", StringComparison.Ordinal)

                                    let isFunction =
                                        parameterCount > 0
                                        || hasExplicitParameterGroup
                                        || bindingText.IndexOf("fun ", StringComparison.Ordinal) >= 0
                                        || bindingText.IndexOf("function", StringComparison.Ordinal) >= 0

                                    let accessibility = defaultArg (matchGroup letMatch "accessibility") ""
                                    let isMutable = (matchGroup letMatch "mutable").IsSome
                                    let parent = nearestDeclarationParent (declarations |> Seq.toList) lineNumber

                                    let moduleLevel =
                                        match parent with
                                        | Some parent when parent.Kind = Type -> false
                                        | _ -> enclosingBody (declarations |> Seq.toList) lineNumber |> Option.isNone

                                    let kind = if isFunction then Function else Value

                                    declarations.Add(
                                        makeDeclaration
                                            source
                                            name
                                            kind
                                            lineNumber
                                            (indent + 1)
                                            (parent |> Option.map (fun item -> item.Name))
                                            (parent |> Option.map (fun item -> item.Kind))
                                            (parent |> Option.map (fun item -> item.Location.StartLine))
                                            accessibility
                                            isMutable
                                            false
                                            (isLiteralDeclaration source.Lines lineNumber)
                                            false
                                            false
                                            false
                                            isFunction
                                            moduleLevel
                                            parameterCount
                                            lineNumber
                                            endLine
                                            lineNumber
                                            endLine
                                            declarationText
                                    )
                                | None -> ()
                            else
                                let andMatch = andPattern.Match(line)

                                if andMatch.Success && not (activePatternBindingLines.Contains lineNumber) then
                                    match firstName andMatch.Groups[2].Value with
                                    | Some name ->
                                        let isAndType =
                                            facts.Declarations
                                            |> List.exists (fun fact ->
                                                fact.Location.StartLine = lineNumber
                                                && match fact.Kind with
                                                   | SyntaxModel.TypeFact _ -> true
                                                   | _ -> false)

                                        if isAndType then
                                            let endLine = scopeEnd source lineNumber indent Type
                                            let declarationText = sourceText source lineNumber endLine

                                            let accessibility =
                                                let accessibilityMatch =
                                                    Regex.Match(line, "^\\s*and\\s+(private|internal|public)\\s+")

                                                if accessibilityMatch.Success then
                                                    accessibilityMatch.Groups[1].Value
                                                else
                                                    ""

                                            declarations.Add(
                                                makeDeclaration
                                                    source
                                                    name
                                                    Type
                                                    lineNumber
                                                    (indent + 1)
                                                    None
                                                    None
                                                    None
                                                    accessibility
                                                    false
                                                    false
                                                    false
                                                    false
                                                    false
                                                    false
                                                    false
                                                    true
                                                    0
                                                    lineNumber
                                                    endLine
                                                    lineNumber
                                                    endLine
                                                    declarationText
                                            )
                                        else
                                            let endLine = scopeEnd source lineNumber indent Function
                                            let declarationText = sourceText source lineNumber endLine

                                            let parameterCount = parseParameterInfos declarationText name |> List.length

                                            let parent =
                                                nearestDeclarationParent (declarations |> Seq.toList) lineNumber

                                            let moduleLevel =
                                                match parent with
                                                | Some parent when parent.Kind = Type -> false
                                                | _ ->
                                                    enclosingBody (declarations |> Seq.toList) lineNumber
                                                    |> Option.isNone

                                            declarations.Add(
                                                makeDeclaration
                                                    source
                                                    name
                                                    Function
                                                    lineNumber
                                                    (indent + 1)
                                                    (parent |> Option.map (fun item -> item.Name))
                                                    (parent |> Option.map (fun item -> item.Kind))
                                                    (parent |> Option.map (fun item -> item.Location.StartLine))
                                                    ""
                                                    false
                                                    false
                                                    false
                                                    false
                                                    false
                                                    false
                                                    true
                                                    moduleLevel
                                                    parameterCount
                                                    lineNumber
                                                    endLine
                                                    lineNumber
                                                    endLine
                                                    declarationText
                                            )
                                    | None -> ()

        declarations |> Seq.toList

    let private addUnionCases source declarations =
        let result = ResizeArray<Declaration>()

        for declaration in declarations do
            result.Add(declaration)

        for typeDeclaration in
            declarations
            |> List.filter (fun declaration -> declaration.Kind = Type && declaration.IsUnion) do
            let typeIndent =
                indentation (lineAt source.Lines typeDeclaration.Location.StartLine)

            let lineNumbers =
                if typeDeclaration.Location.StartLine <= typeDeclaration.ScopeEndLine then
                    [ typeDeclaration.Location.StartLine .. typeDeclaration.ScopeEndLine ]
                else
                    []

            for lineNumber in lineNumbers do
                let line = lineAt source.Lines lineNumber

                let isDirectTypeLine =
                    if lineNumber = typeDeclaration.Location.StartLine then
                        true
                    else
                        declarations
                        |> List.exists (fun d ->
                            d.Kind = Type
                            && d.Location.StartLine > typeDeclaration.Location.StartLine
                            && d.Location.StartLine <= lineNumber
                            && d.ScopeEndLine >= lineNumber)
                        |> not

                if isDirectTypeLine && indentation line <= typeIndent + 4 then
                    if lineNumber = typeDeclaration.Location.StartLine then
                        let firstCaseMatch = firstUnionCasePattern.Match(line)

                        if firstCaseMatch.Success then
                            let name = firstCaseMatch.Groups[1].Value

                            result.Add(
                                makeDeclaration
                                    source
                                    name
                                    UnionCase
                                    lineNumber
                                    (firstCaseMatch.Groups[1].Index + 1)
                                    (Some typeDeclaration.Name)
                                    (Some Type)
                                    (Some typeDeclaration.Location.StartLine)
                                    ""
                                    false
                                    false
                                    false
                                    false
                                    true
                                    false
                                    false
                                    false
                                    0
                                    lineNumber
                                    lineNumber
                                    lineNumber
                                    lineNumber
                                    (line.Trim())
                            )

                    for caseMatch in unionCasePattern.Matches(line) |> Seq.cast<Match> do
                        let name = caseMatch.Groups[1].Value

                        result.Add(
                            makeDeclaration
                                source
                                name
                                UnionCase
                                lineNumber
                                (caseMatch.Groups[1].Index + 1)
                                (Some typeDeclaration.Name)
                                (Some Type)
                                (Some typeDeclaration.Location.StartLine)
                                ""
                                false
                                false
                                false
                                false
                                true
                                false
                                false
                                false
                                0
                                lineNumber
                                lineNumber
                                lineNumber
                                lineNumber
                                (line.Trim())
                        )

        result |> Seq.toList

    let private addFields source declarations =
        let result = ResizeArray<Declaration>()

        for declaration in declarations do
            result.Add(declaration)

        for typeDeclaration in declarations |> List.filter (fun declaration -> declaration.Kind = Type) do
            let firstLine =
                if typeDeclaration.IsRecord then
                    typeDeclaration.Location.StartLine
                else
                    typeDeclaration.Location.StartLine + 1

            let lineNumbers =
                if firstLine <= typeDeclaration.ScopeEndLine then
                    [ firstLine .. typeDeclaration.ScopeEndLine ]
                else
                    []

            for lineNumber in lineNumbers do
                let line = lineAt source.Lines lineNumber

                let isDirectTypeLine =
                    if lineNumber = typeDeclaration.Location.StartLine then
                        true
                    else
                        declarations
                        |> List.exists (fun d ->
                            d.Kind = Type
                            && d.Location.StartLine > typeDeclaration.Location.StartLine
                            && d.Location.StartLine <= lineNumber
                            && d.ScopeEndLine >= lineNumber)
                        |> not

                let fieldMatches =
                    if not isDirectTypeLine || enclosingBody declarations lineNumber |> Option.isSome then
                        []
                    elif typeDeclaration.IsRecord then
                        recordFieldPattern.Matches(line) |> Seq.cast<Match> |> Seq.toList
                    else
                        let fieldMatch = classFieldPattern.Match(line)

                        if fieldMatch.Success then [ fieldMatch ] else []

                for fieldMatch in fieldMatches do
                    let name =
                        if typeDeclaration.IsRecord then
                            fieldMatch.Groups[1].Value
                        else
                            fieldMatch.Groups[3].Value

                    if name <> "with" && name <> "get" && name <> "set" then
                        let isMutable =
                            not typeDeclaration.IsRecord
                            && line.IndexOf("mutable", StringComparison.Ordinal) >= 0

                        let isStatic = not typeDeclaration.IsRecord && fieldMatch.Groups[1].Value = "static"
                        let accessibility = if typeDeclaration.IsRecord then "" else "private"

                        let fieldDeclaration =
                            makeDeclaration
                                source
                                name
                                Field
                                lineNumber
                                (indentation line + 1)
                                (Some typeDeclaration.Name)
                                (Some Type)
                                (Some typeDeclaration.Location.StartLine)
                                accessibility
                                isMutable
                                isStatic
                                false
                                false
                                false
                                false
                                false
                                false
                                0
                                lineNumber
                                lineNumber
                                lineNumber
                                lineNumber
                                (line.Trim())

                        let isMatchingDeclaration (declaration: Declaration) =
                            declaration.Location.StartLine = lineNumber
                            && declaration.Name = name
                            && (declaration.Parent = Some typeDeclaration.Name || declaration.Parent = None)
                            && (declaration.Kind = Value || declaration.Kind = Function)

                        let existingIndex = result.FindIndex(isMatchingDeclaration)

                        if existingIndex >= 0 then
                            result[existingIndex] <- fieldDeclaration
                            let mutable nextIndex = result.FindIndex(isMatchingDeclaration)

                            while nextIndex >= 0 do
                                result.RemoveAt(nextIndex)
                                nextIndex <- result.FindIndex(isMatchingDeclaration)
                        else
                            result.Add(fieldDeclaration)

        result |> Seq.toList

    let private constructorParameterText (text: string) name =
        let openIndex = text.IndexOf('(')
        let closeIndex = text.LastIndexOf(')')

        if openIndex >= 0 && closeIndex > openIndex then
            sprintf "let %s %s =" name (text.Substring(openIndex, closeIndex - openIndex + 1))
        else
            sprintf "let %s =" name

    let private addConstructors source declarations =
        let result = ResizeArray<Declaration>()

        for declaration in declarations do
            result.Add(declaration)

        for typeDeclaration in
            declarations
            |> List.filter (fun declaration -> declaration.Kind = Type && declaration.IsClassLike) do
            let header = typeDeclaration.Text
            let openIndex = header.IndexOf('(')
            let equalsIndex = header.IndexOf('=')

            let isTypeExtension =
                openIndex >= 0 && Regex.IsMatch(header.Substring(0, openIndex), "\\bwith\\b")

            if openIndex >= 0 && equalsIndex > openIndex && not isTypeExtension then
                let header = header.Substring(0, equalsIndex + 1)

                let startColumn =
                    if header.Substring(0, openIndex).IndexOf('\n') >= 0 then
                        typeDeclaration.Location.StartColumn
                    else
                        openIndex + 1

                let synthetic = constructorParameterText header typeDeclaration.Name

                let parameterCount =
                    parseParameterInfos synthetic typeDeclaration.Name |> List.length

                result.Add(
                    makeDeclaration
                        source
                        typeDeclaration.Name
                        Constructor
                        typeDeclaration.Location.StartLine
                        startColumn
                        (Some typeDeclaration.Name)
                        (Some Type)
                        (Some typeDeclaration.Location.StartLine)
                        ""
                        false
                        false
                        false
                        false
                        false
                        false
                        false
                        false
                        parameterCount
                        typeDeclaration.ScopeStartLine
                        typeDeclaration.ScopeEndLine
                        typeDeclaration.BodyStartLine
                        typeDeclaration.BodyEndLine
                        header
                )

        result |> Seq.toList

    let private addParameters source declarations =
        let result = ResizeArray<Declaration>()

        for declaration in declarations do
            result.Add(declaration)

            if
                declaration.Kind = Function
                || declaration.Kind = Member
                || declaration.Kind = Constructor
            then
                let parameterText =
                    if declaration.Kind = Constructor then
                        constructorParameterText declaration.Text declaration.Name
                    else
                        declaration.Text

                let parameterNames = parseParameterInfos parameterText declaration.Name

                for parameter in parameterNames do
                    let parameterLine = declaration.Location.StartLine + parameter.Line - 1

                    let parameterDeclaration =
                        makeDeclaration
                            source
                            parameter.Name
                            Parameter
                            parameterLine
                            parameter.Column
                            (Some declaration.Name)
                            (Some declaration.Kind)
                            (Some declaration.Location.StartLine)
                            ""
                            false
                            false
                            false
                            false
                            false
                            false
                            false
                            false
                            0
                            declaration.ScopeStartLine
                            declaration.ScopeEndLine
                            declaration.BodyStartLine
                            declaration.BodyEndLine
                            (if parameter.IsBoolean then
                                 sprintf "%s: bool" parameter.Name
                             else
                                 parameter.Name)

                    result.Add(
                        { parameterDeclaration with
                            Location = sourceLocation source parameterLine parameterLine parameter.Column }
                    )

        result |> Seq.toList

    let private applyParents declarations =
        declarations
        |> List.map (fun declaration ->
            match declaration.Kind with
            | UnionCase
            | Field
            | Parameter
            | Constructor -> declaration
            | _ ->
                match nearestDeclarationParent declarations declaration.Location.StartLine with
                | None -> declaration
                | Some parent when
                    parent.Name = declaration.Name
                    && parent.Location.StartLine = declaration.Location.StartLine
                    ->
                    declaration
                | Some parent ->
                    { declaration with
                        Parent = Some parent.Name
                        ParentKind = Some parent.Kind
                        ParentStartLine = Some parent.Location.StartLine
                        IsModuleLevel = declaration.IsModuleLevel })

    let private applyCompilerTypeShapes (facts: SyntaxModel.Facts) (declarations: Declaration list) =
        declarations
        |> List.map (fun declaration ->
            if declaration.Kind <> Type then
                declaration
            else
                facts.Declarations
                |> List.tryFind (fun fact ->
                    fact.Name = declaration.Name
                    && ((fact.Location.StartLine = declaration.Location.StartLine)
                        || (fact.Location.StartLine <= declaration.Location.StartLine
                            && declaration.Location.StartLine <= fact.Location.EndLine))
                    && match fact.Kind with
                       | SyntaxModel.TypeFact _ -> true
                       | _ -> false)
                |> Option.map (fun fact ->
                    let shape =
                        match fact.Kind with
                        | SyntaxModel.TypeFact value -> value
                        | _ -> declaration.TypeShape

                    { declaration with
                        Location = fact.Location
                        ScopeStartLine = fact.Location.StartLine
                        ScopeEndLine = fact.Location.EndLine
                        BodyStartLine = fact.Location.StartLine
                        BodyEndLine = fact.Location.EndLine
                        IsRecord = shape = RecordType
                        IsUnion = shape = UnionType
                        IsClassLike = shape = ClassType
                        IsInterface = shape = InterfaceType
                        TypeShape = shape })
                |> Option.defaultValue declaration)

    let private isOperatorDeclarationName (name: string) =
        name
        |> Seq.exists (fun character -> "!%&*+-./<=>?@^|~:".IndexOf(character) >= 0)

    let private compilerBindingMatches (declaration: Declaration) (fact: SyntaxModel.DeclarationFact) =
        let sameSourceLocation =
            (declaration.Location.StartLine = fact.Location.StartLine)
            || (fact.Location.StartLine <= declaration.Location.StartLine
                && declaration.Location.StartLine <= fact.Location.EndLine)

        let sameName = declaration.Name = fact.Name

        let normalizedOperatorName =
            isOperatorDeclarationName declaration.Name
            && fact.Name.StartsWith("op_", StringComparison.Ordinal)

        sameSourceLocation && (sameName || normalizedOperatorName)

    // The text scan cannot find the end of a right-hand side, so a use after `in` on the same line is not visible.
    // Use the compiler range of the right-hand side when it ends before the text scan body end.
    let private applyCompilerBodyEnds (facts: SyntaxModel.Facts) (declarations: Declaration list) =
        let bodyEnd (declaration: Declaration) =
            facts.Declarations
            |> List.filter (fun fact ->
                fact.Name = declaration.Name
                && fact.Location.StartLine = declaration.Location.StartLine)
            |> List.sortBy (fun fact -> fact.Location.StartColumn)
            |> List.tryHead
            |> Option.bind (fun fact -> fact.BodyLocation)
            |> Option.map (fun body -> body.EndLine, body.EndColumn)
            |> Option.filter (fun position -> position < declaration.VisibleFrom)

        declarations
        |> List.map (fun declaration ->
            if declaration.Kind <> Value || declaration.IsFunction then
                declaration
            else
                match bodyEnd declaration with
                | Some position ->
                    { declaration with
                        VisibleFrom = position }
                | None -> declaration)

    let private addCompilerBindings source (facts: SyntaxModel.Facts) (declarations: Declaration list) =
        let result = ResizeArray<Declaration>(declarations :> seq<Declaration>)

        for fact in facts.Declarations do
            match fact.Kind with
            | (SyntaxModel.BindingFact | SyntaxModel.DestructuredBindingFact) when
                result
                |> Seq.exists (fun declaration ->
                    compilerBindingMatches declaration fact
                    && (declaration.Kind = Function
                        || declaration.Kind = Value
                        || declaration.Kind = Member
                        || declaration.Kind = Property))
                |> not
                ->
                let parent = nearestDeclarationParent (result |> Seq.toList) fact.Location.StartLine
                let parameterCount = SyntaxModel.inputCount fact
                let isFunction = parameterCount > 0

                // Members written after other code on their line, such as `{ new IDisposable with member ... }`,
                // are only known to the compiler.
                let isModuleLevel =
                    not fact.IsMember
                    && enclosingBody (result |> Seq.toList) fact.Location.StartLine |> Option.isNone

                let startLine = fact.Location.StartLine

                let endLine =
                    if isFunction && not fact.IsMember then
                        scopeEnd source startLine (indentation (lineAt source.Lines startLine)) Function
                    else
                        fact.Location.EndLine

                let kind =
                    if fact.IsProperty then Property
                    elif fact.IsMember then Member
                    elif isFunction then Function
                    else Value

                result.Add(
                    makeDeclaration
                        source
                        fact.Name
                        kind
                        startLine
                        fact.Location.StartColumn
                        (parent |> Option.map (fun item -> item.Name))
                        (parent |> Option.map (fun item -> item.Kind))
                        (parent |> Option.map (fun item -> item.Location.StartLine))
                        ""
                        fact.IsMutable
                        false
                        (isLiteralDeclaration source.Lines fact.Location.StartLine)
                        false
                        false
                        fact.IsMember
                        isFunction
                        isModuleLevel
                        parameterCount
                        startLine
                        endLine
                        startLine
                        endLine
                        (sourceText source startLine endLine)
                )
            | _ -> ()

        result |> Seq.toList

    let private addCompilerParameters source (facts: SyntaxModel.Facts) (declarations: Declaration list) =
        let result = ResizeArray<Declaration>(declarations :> seq<Declaration>)

        for fact in facts.Declarations do
            match fact.Kind with
            | SyntaxModel.BindingFact ->
                let owner =
                    result
                    |> Seq.tryFind (fun declaration ->
                        declaration.Name = fact.Name
                        && declaration.Location.StartLine = fact.Location.StartLine
                        && (declaration.Kind = Function || declaration.Kind = Value))

                for name, parameterLocation in fact.Parameters do
                    let alreadyModeled =
                        result
                        |> Seq.exists (fun declaration ->
                            declaration.Kind = Parameter
                            && declaration.Name = name
                            && declaration.Parent = Some fact.Name
                            && declaration.Location.StartLine = parameterLocation.StartLine)

                    match owner with
                    | Some declaration when not alreadyModeled ->
                        let parameter =
                            makeDeclaration
                                source
                                name
                                Parameter
                                parameterLocation.StartLine
                                parameterLocation.StartColumn
                                (Some declaration.Name)
                                (Some declaration.Kind)
                                (Some declaration.Location.StartLine)
                                ""
                                false
                                false
                                false
                                false
                                false
                                false
                                false
                                false
                                0
                                declaration.ScopeStartLine
                                declaration.ScopeEndLine
                                declaration.BodyStartLine
                                declaration.BodyEndLine
                                (sourceText source parameterLocation.StartLine parameterLocation.EndLine)

                        result.Add(
                            { parameter with
                                Location = parameterLocation }
                        )
                    | _ -> ()
            | _ -> ()

        result |> Seq.toList

    let analyze (source: SourceFile) (parsedInput: ParsedInput) =
        let source = Preprocessor.maskInactiveLines source
        let tokens = Scanner.scan source
        let syntaxFacts = SyntaxModel.normalize source.FullPath parsedInput

        let baseDeclarations =
            buildBaseDeclarations source syntaxFacts
            |> applyCompilerTypeShapes syntaxFacts
            |> addCompilerBindings source syntaxFacts
            |> applyCompilerBodyEnds syntaxFacts

        let withConstructors = addConstructors source baseDeclarations
        let withCases = addUnionCases source withConstructors
        let withFields = addFields source withCases

        let withParameters =
            addParameters source withFields |> addCompilerParameters source syntaxFacts

        let nonCodeLines = NonCodeText.lines source

        let declarations =
            withParameters
            |> List.filter (fun declaration -> not (nonCodeLines.Contains declaration.Location.StartLine))
            |> applyParents

        let tokenCounts = tokens |> Array.countBy (fun token -> token.Text) |> Map.ofArray

        let referenceCounts =
            declarations
            |> List.map (fun declaration ->
                declaration.Name, Map.tryFind declaration.Name tokenCounts |> Option.defaultValue 0)
            |> Map.ofList

        let referenceCountsByDeclaration =
            referenceCountsByDeclaration tokens declarations source.Lines.Length

        let mutatedNames =
            tokens
            |> Array.windowed 2
            |> Array.choose (fun pair ->
                if pair[1].Text = "<-" || pair[1].Text = ":=" then
                    Some pair[0].Text
                else
                    None)
            |> Set.ofArray

        let measuredDeclarations =
            declarations
            |> List.filter (fun declaration ->
                declaration.Kind = Function
                || declaration.Kind = Member
                || declaration.Kind = Type
                || declaration.Kind = Module)

        let complexityByDeclaration =
            measuredDeclarations
            |> List.map (fun declaration ->
                (declaration.Name, declaration.Location.StartLine),
                complexity tokens declaration.BodyStartLine declaration.BodyEndLine)
            |> Map.ofList

        let nPathByDeclaration =
            measuredDeclarations
            |> List.map (fun declaration ->
                (declaration.Name, declaration.Location.StartLine),
                nPath tokens declaration.BodyStartLine declaration.BodyEndLine)
            |> Map.ofList

        let lineCountByDeclaration =
            measuredDeclarations
            |> List.map (fun declaration ->
                (declaration.Name, declaration.Location.StartLine),
                lineCount declaration.BodyStartLine declaration.BodyEndLine)
            |> Map.ofList

        let typeFields =
            declarations
            |> List.filter (fun declaration -> declaration.Kind = Field)
            |> List.groupBy (fun declaration -> defaultArg declaration.Parent "")
            |> Map.ofList

        let typeMethods =
            declarations
            |> List.filter (fun declaration -> declaration.Kind = Member || declaration.Kind = Function)
            |> List.groupBy (fun declaration -> defaultArg declaration.Parent "")
            |> Map.ofList

        { Source = source
          Tokens = tokens
          Declarations = declarations
          ComplexityByDeclaration = complexityByDeclaration
          NPathByDeclaration = nPathByDeclaration
          LineCountByDeclaration = lineCountByDeclaration
          ReferenceCounts = referenceCounts
          ReferenceCountsByDeclaration = referenceCountsByDeclaration
          MutatedNames = mutatedNames
          TypeFields = typeFields
          TypeMethods = typeMethods
          Expressions = syntaxFacts.Expressions
          ExceptionHandlerClauses = syntaxFacts.ExceptionHandlerClauses
          LoopIterationRegions = syntaxFacts.LoopIterationRegions
          LexicalScopes = syntaxFacts.LexicalScopes
          SyntacticReferences = syntaxFacts.References
          ImplicitFlows = lazy (Flows.collect source.FullPath parsedInput) }
