# Exploratory testing report: CLI gating, tuning, and F# constructs

Date: 2026-12-05

Build: `origin/main` at `3f65c30`, version `0.1.18`, Release, .NET SDK `10.0.302` on macOS (arm64). Dependencies were restored with `dotnet restore messfsharp.sln --locked-mode` in the workspace, per the fleet storage policy. The CLI was driven as `dotnet src/MessFSharp/bin/Release/net10.0/messfsharp.dll` (the apphost needs `DOTNET_ROOT`, which is not set in this shell). Evidence scripts and transcripts are in [2026-12-05-evidence](2026-12-05-evidence/); the scripts take an absolute scratch path and DLL path, which a replayer must adjust.

## Starting state and cleanup

All temporary test scripts, fixtures, and logs were created under a scratch directory made with `mktemp -d "$TMPDIR/et.XXXXXX"` and kept there for the whole run. One deviation: at setup, a one-line pointer file recording the scratch path was briefly written to `/tmp/et_scratch_path`; it was removed before any test ran and no check depended on it (every script hard-codes the scratch path). Apart from that removed pointer file, no temporary files were written anywhere else; the published evidence above is the deliberate report destination, not scratch.

Each run was a sequential shell script, so there was nothing to register beyond the script itself. No browser, application server, container, image, volume, or listening port was started. `dotnet build-server shutdown` was run at the end to stop the MSBuild worker. The owner cannot clean up after an uncatchable kill; no such event occurred.

## Journeys

### 1. Gate a CI scan and retain the report

Goal: valid findings, parse errors, and a report CI can consume, with the documented exit codes (0 clean, 1 tool/error, 2 findings).

- Ordinary path: a clean file exited 0 with an empty report; a file with a mutated module variable exited 2 under `text`, `json`, `sarif`, `github`, `gitlab`, `checkstyle`, `xml`, `html`, and `ansi`. JSON, XML, checkstyle, SARIF, and GitLab outputs for a directory containing spaces, `#`, `&`, `<`, a quote, and unicode in names parsed cleanly with Python's `json`/`xml` parsers; SARIF URIs percent-encode spaces and `#`, GitHub annotations escape `,` and `:` in properties.
- Variations: a malformed file alongside valid files still reported the valid findings and exited 1; `--ignore-errors-on-exit` changed that to 2, and `--ignore-violations-on-exit` changed a finding-only scan to 0, without changing report bytes. `--reportfile` created parent directories and replaced existing files. Missing paths, unknown rulesets, malformed custom XML, unknown formats, unknown options, missing option values, and bad priorities all exited 1 with a diagnostic.
- Real project: the CI self-analysis command (`messfsharp.dll src/MessFSharp text fsharp,codesize,design --ignore-tests`) exited 0 with no findings, matching the repo's own gate ([run10.sh](2026-12-05-evidence/run10.sh), [run10.log](2026-12-05-evidence/run10.log)).

### 2. Tune discovery and rulesets

Goal: a team can scope the scan and tune thresholds, and the effect is visible in findings.

- Custom XML with the documented schema (`<rule ref="LongVariable"><properties><property name="maximum" value="8"/></properties></rule>`) reported at maximum 8 and was clean at maximum 40. Priority overrides worked: with `GlobalVariable` at priority 1 and `LongVariable` at 5, `--minimumpriority 1/2`, `--maximumpriority 4/5`, and `--minimumpriority 2 --maximumpriority 4` retained exactly the documented priority bands.
- `--only`/`--enable`, `--disable`, case-insensitive rule and format names, repeated `--only`/`--disable`/`--exclude` (accumulating), repeated `--reportfile`/`--basedir`/`--suffixes`/`--minimumpriority` (last wins), `--suffixes` with and without a leading dot, `--exclude` (case-insensitive substring, including excluding the scan root itself), `--basedir` (`dirty`, `dirty/`, `./dirty`, `../case2/dirty`), options before the positional arguments, `.FS` uppercase suffixes, CRLF and BOM files, empty files, and duplicate/`./`/`../` spellings of one path (reported once) all behaved as documented.
- `--ignore-tests` skipped `Tests` directories under the scan root, while the same directory scanned directly still reported its files; see the rejected candidate below.
- `.fsi` interface files, `.fsx` scripts, `#if` branches, bad-UTF-8 files (parse error, exit 1, valid files still reported), and unreadable files (read error, exit 1) were exercised.

### 3. Suppress an exception and run idiomatic F#

Goal: a reviewed exception stops failing CI, `--strict` reveals it again, and ordinary F# does not produce false findings.

- `SuppressMessage("messfsharp", "GlobalVariable")` on a module and on a binding suppressed the finding (exit 0); `--strict` restored it (exit 2). The named-argument form, a lowercase rule name, and the `SuppressMessageAttribute` suffix form all suppressed, matching #205/#206 fixes. Suppression on an unrelated function did not suppress the finding on the mutable binding — correct scoping.
- Two confirmed bugs were found in ordinary F# code, described below. Related observations that were rejected or left unresolved are listed after the findings.

## Confirmed bugs filed

### 1. `UnusedLocalVariable` flags a let-bound function in a type that a member calls

- **Issue:** [#245](https://github.com/quality-gates/messfsharp/issues/245)
- **Repro:** `type Service() = let helper x = x + 1; member this.Run() = helper 1` — `helper` is reported as never used, exit 2. Replayed twice from a fresh directory with identical output ([replay.sh](2026-12-05-evidence/replay.sh), [replay.log](2026-12-05-evidence/replay.log)).
- **Expected:** exit 0. The value-field, module-level, and function-local equivalents are all clean.

### 2. `UnknownEffect` for pattern-matching a same-file union case

- **Issue:** [#246](https://github.com/quality-gates/messfsharp/issues/246)
- **Repro:** `type Colour = Red | Green of int` with `let isGreen c = match c with Green _ -> true | _ -> false` under `explicitness` — `UnknownEffect` from `Green`, exit 2. Constructing `Green 42` and matching `Some`/`None` are clean. Replayed twice ([replay2.sh](2026-12-05-evidence/replay2.sh), [replay2.log](2026-12-05-evidence/replay2.log)).
- **Expected:** exit 0, per `docs/rulesets.md`: same-file type constructors are treated as allocation, not ambient effects.

## Unresolved observations (not filed)

- **LackOfCohesionOfMethods** reported 2 cohesion groups for the larger `Service` fixture in bug 1, whose members share one field through `helper`. It may share bug 1's root cause or be separate; not replayed in isolation, so not filed.
- **Directory symlink to the parent**: scanning a directory that contains a symlink to its parent reported files in sibling directories outside the requested root. Following directory symlinks appears to be intentional (see the cycle test in `AnalyzerTests.fs`), so this is recorded as an observation, not a confirmed bug. A replayer can reproduce it from [run3.sh](2026-12-05-evidence/run3.sh) (`symlinkdir/loop -> ..`).
- **Report-write failure under `--ignore-errors-on-exit`**: `--reportfile <existing directory>` with `--ignore-errors-on-exit` returned the analysis exit code (0 for a clean scan) even though no report was written. This follows the documented "do not return 1 for processing errors" and the code in `Program.fs`, so it is not filed as a bug.

## Rejected candidates (evidence explains the behaviour)

- `--ignore-tests` does not skip a `Tests` directory or file passed as the scan root itself. #97 explicitly puts "altering the handling of explicitly specified root scan directories" out of scope, and `Discovery.isIgnoredTestPath` intentionally evaluates paths relative to the root. Rejected.
- `SuppressMessage` with a non-`messfsharp` category (e.g. `"OtherCategory"`) still suppresses by `checkId`. The suppression regex in `Model.fs` discards the category by design, and existing tests use a generic `"Category"`; consistent with the current contract. Rejected.
- Unknown references in a custom ruleset (unknown rule, missing referenced ruleset file, circular reference) produce only a `--verbose` warning and otherwise an empty selection. `docs/ruleset-schema.md` documents unknown references as verbose diagnostics. Rejected.
- A directory whose name contains a comma cannot be passed as a path, because paths are comma-separated with no escaping mechanism. That is the documented interface; recorded as a usability observation, not a bug.
- Processing errors appear both in the report (stdout) and on stderr. `Engine` puts them in `Report.Errors` and `Program` also prints them; all formats include them, which appears to be the intended design.

## Blocked and unexplored areas

- The packaged global tool (`dotnet tool install`) and the Homebrew binary were not exercised; the Release DLL from the checkout was used, as in CI.
- Hosted GitHub/GitLab annotation rendering was not exercised; only the emitted workflow-command text and Code Quality JSON were inspected.
- Large projects and performance were not re-measured. The full test suite passed this run (264 tests, 0 failed; see [test.log](2026-12-05-evidence/test.log)), unlike the timing-assertion failure recorded in the 2026-11-09 report, which did not recur here.
- Rules beyond those exercised (`Excessive*`, `CouplingBetweenObjects`, `DevelopmentCodeFragment`, `BooleanGetMethodName`, `DuplicatedArrayKey`, and most `explicitness` effects) were covered only indirectly through the synthetic fixtures; prior passes cover them more deeply.

## Independent review

A separate ephemeral agent session (`pi -p --no-session`, read-only tools, session name `et-review-2026-12-05`, not sharing this session's context) reviewed the report, the evidence, issues #245/#246, and PR #247, re-ran both replay scripts, and spot-checked claims (test count, self-analysis, CI checks, duplicate searches, cleanup/landing state).

Verdict: **PASS+NOTES**.

Notes, all non-blocking, and how each was addressed:

1. The self-analysis claim had no published run script (only an empty `self.txt`). The reviewer re-ran it independently (exit 0, no output); this report now also ships [run10.sh](2026-12-05-evidence/run10.sh)/[run10.log](2026-12-05-evidence/run10.log) so the claim is script-reproducible.
2. The remote branch `origin/et/2026-12-05-cli-pass` still existed. It was deleted after the merge.
3. The cleanup wording sat awkwardly against the disclosed `/tmp` pointer file. The sentence now says "apart from that removed pointer file" explicitly.
