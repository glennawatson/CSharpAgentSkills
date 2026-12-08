---
name: csharp-fuzzing
description: Use when writing, extending or reviewing fuzz tests and property-based tests for C#/.NET code with CsCheck, including generators, properties and invariants, model-based action sequences for stateful classes, damaging real files to fuzz binary file readers and decoders, chaos test doubles, a Roslyn or reflection first pass over the public API, running with several seeds, turning a failing seed into a permanent unit test, telling real bugs from test artefacts, and proving fuzz coverage of production code.
---

# Fuzzing C# with CsCheck

A fuzz test throws generated input at code and checks a rule that must hold for every input.
A unit test checks one example; a fuzz test checks a property over thousands.
The two work together: fuzz tests find bugs, and each bug they find becomes a unit test.

CsCheck is the library used here.
It generates values, runs the property, and shrinks a failing case to the smallest input that still fails.
Pair this skill with `csharp-tunit` for the test framework and `tdd` for the fix loop.

## Core terms

- A **generator** (`Gen<T>`) makes random values of a type.
- A **property** is a check that must hold for every generated value.
- **Shrinking** is how CsCheck reduces a failing value to a smaller one that still fails.
- A **seed** fixes the random sequence, so a failure can be replayed exactly.
- An **invariant** is a rule the code must keep after any sequence of operations.
- A **refusal** is a clean rejection of bad input, such as an `ArgumentException`. It is not a bug.

## CsCheck essentials

```csharp
using CsCheck;

// Build generators from smaller ones.
Gen<string> name = Gen.Select(Gen.Char.AlphaNumeric, Gen.String[Gen.Char["abc-_"], 0, 20], static (first, rest) => first + rest);
Gen<int?> limit = Gen.Int[-1, 1_500].Nullable();          // value types: Nullable()
Gen<string?> note = Gen.String.Null();                     // reference types: Null()
Gen<string> mixed = Gen.Frequency((4, name), (1, Gen.String)); // weighted choice
Gen<string[]> list = name.Array[0, 5];                     // sizes are inclusive

// Run a property. A thrown exception, or false, fails it.
name.Sample(static n => Parse(n).Name == n, iter: 5_000);

// Async code: SampleAsync awaits each case.
await steps.SampleAsync(async seq => await RunAsync(seq, ct), iter: 200, threads: 1);
```

- `Gen.OneOf(a, b, c)` picks a constant; `Gen.OneOf(genA, genB)` picks a generator.
- `Gen.Select` takes up to about seven generators and a combining function. Nest a `Gen.Select(...)` tuple for more fields.
- `Gen.Enum<T>()` covers every defined value. Add an undefined value yourself when the code casts integers to enums.
- `threads: 1` is right for anything touching files, processes, ports or shared state.
- Set a global case count once (for example in an assembly hook that sets `Check.Iter`), and lower it per test with `iter:` for expensive cases.
- Replay a failure with the environment variable `CsCheck_Seed=<seed>`, or pass `seed:`.

## Four tiers, cheapest first

Work down the list. Each tier reaches code the one above cannot.

### 1. Pure functions and parsers

Check a rule, not an example.
Good rules are round trips (`Parse(Format(x)) == x`), agreement between two code paths (a validator and a command builder must accept the same input), and safety rules (no output contains a control character, a path never escapes its root).
Only the documented refusal exceptions may escape.

### 2. A generated pass over the whole public API

Before hand-writing anything, generate a first pass that calls every public member.
It finds crashes on edge values cheaply and shows where hand-written fuzzers are needed.

- **Records:** build each record from generated constructor arguments. Read every property, compare with its copy, check `ToString` and `GetHashCode` match, and call `Deconstruct`.
- **Pure static helpers:** call each public static method on an allow-listed set of types with generated arguments. Exclude members that touch files, processes or the network by name.
- **Value generator by type:** keep one table from `Type` to generator (strings, numbers with edge values, enums plus an undefined value, collections, dictionaries, domain settings, an `HttpContext`). Build anything else through its widest public constructor, with a depth limit.
- **Honour nullability:** read the parameter's nullable annotation (`NullabilityInfoContext`) and only pass `null` where it is allowed. Passing `null` to a non-nullable parameter breaks the contract; it does not find a bug.
- **Refusals:** treat `ArgumentException`, `InvalidOperationException`, `FormatException`, `UnauthorizedAccessException` and `OperationCanceledException` as clean refusals. Anything else is reported with the member name and seed.
- **Stay public:** reflection over non-public members couples tests to internals and most analyzer sets refuse it.

#### Using Roslyn for the first pass

When the surface is large, write a throwaway Roslyn program (see `roslyn-discovery` and `dotnet-file-based-apps`) that lists every public type and member with its parameter types.
Use the list to:

- generate one fuzz class per stateful type, with an action enum built from its public methods;
- spot parameter types the value table cannot build yet;
- check nothing was missed by comparing the list with the members the fuzzers call.

The generated code is a skeleton.
The invariants are the part that finds bugs, and they need a person or an agent who understands the type.

### 3. Model-based sequences for stateful classes

For a class with state (a dispatcher, a session store, a cache), generate a sequence of actions and run them in order.
After each step, check the class against a simple model of what should be true.

```csharp
private enum StepKind { Mint = 0, Redeem = 1, Revoke = 2, Advance = 3, Reload = 4, Dispose = 5 }

private sealed record Step(StepKind Kind, int Pick, string Text);

var steps = Gen.Select(Gen.Enum<StepKind>(), Gen.Int[0, 400], FuzzInputs.Text, static (k, p, t) => new Step(k, p, t)).Array[1, 40];
steps.Sample(RunSequence, iter: 400);
```

- Use `Pick % list.Count` to choose an existing item, so steps refer to real ids, tokens and runs.
- Weight the actions so state builds up. A redeem step that is too rare never reaches the per-invite limit.
- Include the awkward actions: dispose mid-sequence, restart from the saved file, corrupt the saved file, move the clock, cancel.
- Keep the model simple. Where the exact answer is ambiguous (for example which tied item a sort drops), check safety rules instead: nothing invalid is ever accepted, and no limit is exceeded.
- Drive time with a manual `TimeProvider`, never real waiting.
- Put the step list in the failure message, so a shrunk failure reads as a recipe.

### 4. Chaos doubles and the whole pipeline

Replace the outside world with doubles that answer with fuzzed results: process runners returning any exit code and output, HTTP handlers returning any status and any body, GitHub answering with partial JSON.
Then fuzz the real pipeline end to end, for example every request a browser or attacker could send through an ASP.NET Core test server.
Check the rules that matter: no server error, security headers on every response, owner pages never served to the wrong caller.

## Binary formats: file readers and decoders

Readers of untrusted files (containers, codecs, image formats) are the best fit for fuzzing.
The rule is simple: any byte sequence either opens and reads to its end, or is refused with the format's documented exception (often `InvalidDataException`).
Anything else, such as `ArgumentOutOfRangeException`, `IndexOutOfRangeException`, `OverflowException` or a hang, is a bug.

### Damage real files

Random bytes almost never get past the first signature check, so start from small real files made by an independent encoder and damage them.

```csharp
private sealed record Change(int Position, byte Value);

private sealed record Damage(Change[] Changes, int Length);

var file = await File.ReadAllBytesAsync(path);
var changes = Gen.Select(Gen.Int[0, file.Length - 1], Gen.Byte, static (position, value) => new Change(position, value)).Array[1, 8];
Gen.Select(changes, Gen.Int[1, file.Length], static (edits, length) => new Damage(edits, length))
    .Sample(damage => OpenAndReadAll(Apply(file, damage)), iter: 512, threads: 1);
```

- Combine a few byte changes with a cut-off end. Truncation finds a different class of bug from flipped bytes: a header that ends mid-field, a length that points past the end.
- Keep fixtures tiny (a few frames, a small picture) so hundreds of cases run in seconds.
- Run the same damage test over every fixture with `[Arguments]`, one per codec or layout, since each reaches different code.

### Get past the gate on purpose

When the format has a framing layer, keep a valid prefix and randomise what follows it.
For example, write a real program table, then random packets with the sync byte and a known stream identifier forced into place.
The fuzzer then spends its cases inside the payload parsers instead of failing the sync check.

### Exercise everything after opening

Opening is only the first gate. When a damaged file opens, read every packet to the end, seek to the middle and the start, and decode what was read.
A reader that indexes lazily can open cleanly and fail on the first read.

### Bugs this finds

- **A length field trusted over the data held.** A file that ends inside a header object, or a declared size past the end, indexes outside the buffer. Check every length and offset against the bytes actually available before slicing.
- **A helper that returns more than asked.** A buffered window or pool may hand back a span longer than the requested count. Code that assumes the exact length reads the next record's bytes. Always slice to the count you asked for.
- **Integer overflow in offset sums.** Two large fields added together wrap around and pass a bounds check. Use checked arithmetic or compare against the remaining length.
- **Runtime differences.** Library behaviour can differ between target frameworks. One runtime's decompression stream reported truncated data as an error while an older one returned short reads silently. Run the fuzzers on every target framework and handle both behaviours explicitly.

### Seeds: a fixed seed fixes only the first case

- CsCheck's `seed:` sets the **first** case only. Every later iteration is a new random case on each run. A committed `seed:` does not make a fuzz test repeatable, so do not claim it does.
- A fuzz failure that "goes away" on a rerun is a real bug that a rare random case found, not flakiness. Never dismiss it as load or noise.
- To catch a rare one, hunt for it: a small throwaway program that damages the same fixture with hundreds of thousands of cases, numbered so each can be rebuilt (for example `new Random(caseNumber)`), and saves the first input that throws anything but the documented refusal. Then reduce it to a hand-built regular unit test.
- To replay a case CsCheck reported, pass the seed from its failure message as `seed:` with `iter: 1`, or set `CsCheck_Seed`.
- Use `threads: 1` for code that touches files or shared state, and run the fuzzers locally with far more cases (tens of thousands) before calling them green.

### Check the test's own builders

Hand-built test streams can be wrong in ways that make a test pass for the wrong reason.
A section written at the wrong offset, or a "damage" helper that edits padding instead of the field, silently tests nothing.

- Confirm a builder's valid output opens in an independent reference tool before trusting it.
- Confirm each damage case actually reaches its target branch by reading coverage, not by assuming.
- When a test's expected count disagrees with the reader, check the reference tool's answer before changing either.

### Unreachable guards

Coverage of a well-fuzzed reader often leaves a guard that no input reaches, because an earlier check already rules the case out.
Prove it is unreachable from the earlier check, then remove it rather than writing an artificial test.

## Writing good generators

- **Mix the interesting with the random.** Keep an array of fragments known to break parsers (`..`, `%00`, `\u202e`, `--privileged`, `C:\`, `\\server\share`, long strings, empty strings) and join random picks. Pure random text rarely hits them.
- **Keep valid input reachable.** If almost every generated value is invalid, only the error paths get tested. Weight a share of cases toward valid shapes.
- **Share generators.** Put settings, names, addresses and requests in one place and reuse them across fuzzers.
- **Generate what a real caller could send.** Fix up only what the platform itself would refuse before it reaches your code: a lone surrogate in a URL, a raw null character in a path, a host name the platform cannot encode. Do this in the generator, never by weakening the property.

## Telling a bug from a test artefact

Not every failure is a product bug. Check before fixing.

- **Reproduce outside the double.** If the test host reports something odd, confirm against the real thing, then find out why they differ before changing the check. For example, an app started from the test output folder may have the map of its static files but not the files, so it answers with empty responses that a published app never sends. The fix is to start it with the right content root, not to weaken the rule.
- **Start a real host the way a user does.** An ASP.NET Core app started inside a test process takes the test assembly as its application name, so it cannot find its own static-file map and serves a 500 for framework files. Pass `--applicationName` with the app's assembly name and `--environment Development`, as `dotnet run` would. For an in-memory test server, set `ApplicationName` and call `WebHost.UseStaticWebAssets()` but stay in Production: Development turns on the developer error page, which changes the answers under test.
- **Read live pages once per step.** A rendered page can redraw between two reads as background work finishes. Read the list of controls once, then index into that copy, or the test throws an index error the app never causes.
- **Failures that appear only under coverage** are usually timing. Coverage slows every line, so bounded waits run out. Replay the seed without coverage first, then fix the test's timing or the race it exposed.
- **Respect documented behaviour.** Reading state from a disposed object throws by design. Track disposal in the sequence and skip checks that need a live object.
- **Settings the validator refuses** may fail elsewhere. Assert that link directly: a failure is only acceptable when the validator rejects the same input.
- **A status is not completion.** A disposed run may report itself as canceled while its work still hangs. Check the task itself finished.

## When a seed finds a bug

1. Replay it with the seed and read the shrunk input or step list.
2. Write a regular unit test that reproduces it without CsCheck. Name it for the behaviour, and say in its comment that the fuzz tests found it.
3. Confirm the unit test fails before the fix. Races may need a loop of attempts to fail reliably.
4. Fix the root cause in production code, not the test.
5. Rerun the unit test and the fuzzers.

The unit test keeps the bug fixed for good. The fuzzer may never draw that seed again.

## Running fuzz tests

- **Run each fuzzer several times** before calling it green. Every run uses a new seed, so one pass proves little. Three to five runs is a sensible minimum after a change.
- **Keep them fast.** Aim for seconds per fuzzer. Avoid waiting out real timeouts: use short internal timeouts, a manual clock, and skip waits that cannot finish (such as waiting on held work).
- **Do not sleep or poll.** Await the work, or wait with a bounded timeout and then check it completed.
- **Isolate.** Give each case its own temporary folder and settings file, and delete them afterwards.

## Proving coverage

To show the fuzzers reach the production code, run only the fuzz tests with coverage, then read the uncovered lines.
With TUnit and Microsoft.Testing.Platform:

```sh
dotnet test --project tests/App.Tests/App.Tests.csproj -c Release -f net11.0 -- \
  --treenode-filter '/*/App.Tests.Fuzzing/*/*' \
  --coverage --coverage-output-format cobertura --coverage-output fuzz.cobertura.xml
```

Close each gap with a fuzzer that reaches it through behaviour, not a unit test.
A gap that no input can reach is dead code; remove it.
Run the report on every target framework the project builds.

### Closing the last gaps

Coverage from one run depends on the seed. A line reached only by luck shows up as covered one run and missed the next. Close gaps with steps that reach them on purpose:

- **Pair the steps a person pairs.** Random steps rarely type a valid owner and then click Add. Add compound steps that type a realistic value and then run the command.
- **Seed the starting state.** Lists, rows and status badges only render when there is data. Generate whether to start with filled settings, a synced index, and finished, failed and running jobs.
- **Sweep every control.** After the random steps, wait until the page stops changing (bounded), then fire one event at every control in page order, reading the page again after each.
- **Drive the limits directly.** Per-user and global limits need one caller to ask twice, or many callers at once. Bias targets toward valid ones, and add "crowd" and "flood" steps that fill every slot or pass a retention cap.
- **Script every failure point.** Let the doubles fail at each step (clone, checkout, diff, agent, post), then check one run ends in the state that failure calls for. A table of step to expected outcome is a strong oracle.
- **Generate the overload.** When a type has several constructors or overloads, generate which one each case uses.
- **Probe, then delete.** When a gap has no clear cause, write a short temporary test that counts outcomes (status and message per case). Read the counts, fix the generator, and delete the probe.

### Read the whole output, not just the result

A green run can still hide bugs:

- **`Unobserved task exception`** means production code started a task and never awaited it. A failure in that task is lost. Find the fire-and-forget call, add a unit test that shows the failure is reported, and handle it.
- **A run that never finishes** is a hang. Run the suite repeatedly with a session time limit and a TRX report (`--timeout 3m --report-trx`). An aborted session still writes the tests that finished, so compare its TRX with a complete run's to name the test that never reports. A test that runs alone (`[NotInParallel]`) only waits behind it.
- **A slow "hang" is often a test waiting out its own timeouts.** For example, a step that waits up to ten seconds per run, fifty times, while an earlier step still holds every slot. Make the step release what earlier steps hold, then fail fast with the stuck item's state instead of waiting again.
- **Check coverage gaps in the raw report.** One source line can appear in several classes (a method and the closure class for its lambda). A summary that merges by file can hide a lambda that never ran, so count `hits="0"` entries in the Cobertura file too.

## Checklist

- Every fuzzer states its rule in the test name and summary.
- Only documented refusal exceptions are caught, never `Exception` broadly.
- Generators reach both valid and hostile input.
- File readers are fuzzed by damaging and truncating real files, and every opened file is read, seeked and decoded to the end.
- Fuzz failures were treated as real bugs even when a rerun passed; many more cases were run locally on every target framework.
- Stateful classes have a model-based sequence fuzzer, including dispose, restart and cancel steps.
- Outside systems are replaced by doubles that fail in random ways.
- Each fuzzer passed several runs with different seeds.
- Every bug a seed found has its own unit test and a root-cause fix.
- Fuzz-only coverage has been measured and the gaps closed.
- The output was read for unobserved task exceptions and runs that never finish.
