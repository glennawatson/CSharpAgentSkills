# Allocation audit workflow

Use this when the deliverable is an allocation ledger, not just a verdict on one patch.

## Choose the denominator before collecting evidence

Keep these independent:

| Evidence | What it can establish | What it cannot establish |
| --- | --- | --- |
| Benchmark registry and result manifest | Which named cases ran and how much each measured window allocated | Which source instructions own the allocated objects |
| Managed byte counter | Total allocated bytes for the measured thread or process | Type, stack, live heap size, or necessity |
| EventPipe allocation ticks | Sampled type, stack, and object size when present | An exact object count, exact allocated bytes, or no allocation when no ticks appear |
| Managed heap snapshots and allocation collection | Managed allocations and survivors for the selected session and interval | Native memory, or minimum possible storage |
| CPU sampling, call tracing, or JIT events | Depending on the mode: samples, recorded calls, or bodies that started compiling | That every repository method ran or that a particular instruction allocated |
| IL inventory | Possible allocation sites in the exact assemblies inventoried | Whether a site executed, escaped, or was removed by the JIT; indirect framework and native allocations |
| Probes in disposable instrumented copies | Recorded method entries and completed direct IL instructions for the marked work | Uninstrumented time, actual allocation bytes, JIT-elided objects, or indirect allocations in uninstrumented dependencies |
| Line and branch reports | Covered instrumented lines and branches for their test build | Benchmark execution, uninstrumented methods, or allocation attribution |

Report counts for each denominator. Do not describe 100% case measurement as 100% allocation
ownership, or 100% source coverage as a full runtime allocation audit. Use “unresolved” when
the evidence cannot distinguish two owners or support a minimum-size claim.

For a production-only audit, choose the product assembly list from the solution and package
boundaries. Test, tool, and benchmark bodies are out of scope unless requested. Their entry into
product code still supplies evidence. Keep public API bodies, all compiled product bodies, and
direct allocation sites as separate denominators. Define whether public means public methods on
visible types (including constructors and accessors), and track protected and explicit interface
implementations separately if they do not count. Keep fixture/setup entries separate from actual
workload entries. A method entered in a benchmark is not an individually timed method.

## Capture reproducible windows

1. Only when the user has asked for a before/after comparison, freeze the baseline before editing.
   Otherwise skip this step and the comparison in step 4: optimisation is proven from the traces of
   the current code (every remaining cost attributed to required output, an irreducible framework
   call, or a forced box), not from an A/B. When a baseline is requested, preserve its actual DLLs, symbols, dependency manifest, and
   workload inputs. Record runtime, GC mode, case parameters, operation count, and build identity.
   For a focused comparison, freeze identical harness/dependencies per TFM and swap only the
   changed product assemblies when they are binary-compatible. Run the replay driver beside the
   frozen build or launch it with that build's `.runtimeconfig.json` and `.deps.json` via
   `dotnet exec`. Match the driver's target to the runtime too. Passing a different benchmark
   DLL path does not prevent the loader from using stale dependencies. Check file hashes, loaded
   module IDs and a small case manifest before launching a sweep.
2. Give every window a stable case ID, including parameters. Mark setup, measured work, and
   teardown separately when possible. A replay can use the registered fixture without using
   BenchmarkDotNet's measured runner; label it accordingly. Match completed case IDs across
   captures and record each operation count. Counts must match when a protocol fixes them;
   duration-based windows can differ, so do not compare raw ticks. Check for failed cases even
   when the runner exits successfully. A frozen directory without the project source can run
   InProcess jobs but fail an extra source-dependent job declared on the benchmark. Compare
   only the matching successful job and report the unmeasured jobs.
3. Use CPU tracing or sampling for work and waits, and a memory capture for allocation or retention.
   For a checkpointed memory run, wait for the profiler to acknowledge the first snapshot before
   doing the work, and wait for the last snapshot and saved workspace before declaring success.
   If using the command-line profilers for this step, retain the native snapshots. A headless
   capture is not a claim that you inspected a viewer or ran a timeline comparison. For viewer
   work on Wayland, use a separate Wayland session for native clients, or an isolated X display
   for an X11-only viewer. Resize or detach the allocation and call-stack panes on that display
   so frame names and callers are visible. Record the selected snapshot interval and type or
   method filters. If the native report cannot be exported, keep the snapshot and use a matched
   EventPipe export for managed stacks rather than treating the sample as a native counter.
4. If a before/after comparison was requested, compare without profilers. Use separate warmed processes and alternate
   order, with the same inputs and settings. Report a cold pool separately. A warmed synchronous
   operation that stays on one thread can use a calling-thread counter. An async or parallel
   operation needs a process-wide counter over an otherwise quiet window; unrelated background
   work remains a limit. Keep file hashing and validation outside the byte and timing windows.
   For code that writes to a caller's buffer, run the same input with both a pre-sized buffer
   and a small fresh buffer. The first isolates internal work; the second includes buffer
   growth. Treat the fresh case as a stress test unless it matches real callers. Include
   trailing output after a large write: an exact reservation can trigger another resize.
   A new `ArrayPool<T>` specialization can cost more on its first rent than a small owned
   array. Prime unrelated buffers without touching that pool, then measure the first rent
   and the warm path. For per-item metadata, include a large input with no match and one
   with a single late match to expose storage sized for items that need no metadata.
   When making a collection lazy, measure iteration setup and the first mutation separately.
   The same bucket array can move from setup into the measured workload without changing its
   size. For a collection that switches storage, compare both sides of the threshold and keep
   a large concurrent workload and an explicit capacity hint as separate controls.
   A caller may already know the size of a parsed batch. Measure using that count before the
   first insert, including a batch sent to a partially populated collection and a batch with
   duplicate keys. Report whether the hint avoids a second table or just shifts its allocation.
   When parsed data becomes long-lived index data, distinguish a borrowed span from a buffer
   the parser owns and can hand off. Compare both paths before removing a copy. Use identity
   checks for the owned path, mutate the original input in tests for the borrowed path, and
   confirm in allocation stacks that the old copy disappeared rather than moving upstream.
   When a filter compacts an owned snapshot, a synchronous consumer can borrow the kept
   prefix instead of forcing a second array. Measure all-pass, mixed and all-rejected cases.
   If a legacy consumer can retain its array, preserve that contract and measure that path
   independently. Use result-order and content hashes to check that rejected entries never leak.
   Add an exact-fit control too. A size estimate can force a resize even when the output
   already fits. If exact sizing needs a pass over the output, consider doing it only
   before a predicted resize and using the same emitter for counting and writing.
   When compacting a bounded selector, separate a valid selection's effect on output from
   the entries that can be rendered. Measure a huge range against a short input as well
   as against a long one. Test valid entries beyond the end, invalid entries, overlapping
   ranges, and the boundary between adjacent storage words.
   Check that a whole-site benchmark actually enables the plugin you changed; a site
   with the plugin off is an output control, not evidence of that plugin's cost.
5. Verify equivalent results, not merely return codes or lengths. Hash sorted output paths and
   contents, or compare semantic bytes when encoding may legitimately differ. Record any excluded
   volatile metadata. If hashes differ unexpectedly, isolate the first differing output before
   interpreting the numbers.
   When replacing owned arrays with borrowed bytes, include a fixture with simultaneous scratch
   views, then render two adjacent items with different contents. Compare them with isolated
   renders to catch views that outlive the rental or overwrite a sibling's input.

## Attribute the bytes

- Keep the runtime type, allocation stack, nearest product frame, sample count, reported object
  size, and estimated byte weight separate. An allocation tick's byte weight estimates a
  sampling interval; its object size is for the sampled object only.
- Identify product frames by assembly identity or module path, not by repo-wide namespace prefix.
  Match the trace module to the exact built assembly and check its module version ID (MVID) before
  using its method token to join IL. Rebuilt DLLs with identical names may have different tokens.
- Normalize only known equivalent type spellings, such as CLI primitive names and closed generic
  syntax. Keep namespace and nesting intact. Do not infer an unqualified runtime type or an
  open generic argument just because it resembles a candidate.
- Reclassify unknown framework sites from the same frozen trace. Require both an allocator
  frame and a compatible sampled type. Put trace-reader and benchmark harness allocations
  in separate buckets. Verify that existing labels, case and stack totals, byte weights, and
  sampled object sizes reconcile before replacing the unresolved count in the ledger.
- Classify reference constructors, value constructors, arrays, and boxing separately.
  A value constructor is not itself a heap allocation; its body may allocate. A compatible
  type and IL offset in a sampled caller are candidates, not proof that the instruction ran.
- For repeated allocation, walk until you find the owner and its lifetime. A writer can grow
  while a renderer is on the stack, but retention is the pool's decision; a list's backing array
  can come from framework growth even without a product `newarr` instruction. Use a focused
  control, mutation, or direct trace of that path to support an ownership claim.

## When you need exact entry or direct-site counts

Prefer the profiler's recorded call counts when you can export and verify them. If the
snapshot opens but the installed reporter cannot export on your platform, a throwaway
managed IL instrumenter can record entries on separate copies of your own binaries.
Map probes back to the original assembly MVID, method token, and original IL offset.
Verify the probes after rewriting and calibrate with a case whose counts you know.
Keep setup and cleanup counts separate from the marked benchmark operation.

Count a completed direct instruction after it returns. A throwing constructor may
allocate before it throws; a generic box may be a no-op. An executed instruction does
not establish that the JIT left a heap object in the shipping build. Use the original,
uninstrumented build for timing, managed byte totals, and allocation ownership evidence.

When ranking sampled growth, join each stack to its marked case and recorded operation
count. A cold or deliberately undersized buffer can dominate a suite without identifying
a production opportunity. Validate the same owner in representative callers before
changing either production sizing or a benchmark's intentionally small buffer.

## Close the ledger row

Include build IDs, case and input shape, exact bytes per operation if measured, sample evidence,
allocation owner, disposition, why any retained object is needed, and what is still unknown. Keep
setup-only, warm steady state, pooled capacity growth, and retained/live memory separate. Archive
raw captures outside the repo unless the user wants them versioned; link the evidence from the
machine-readable ledger.

Keep negative experiments when they change the next decision. A smaller table on insertion can
still slow every lookup, or move pressure to cold starts. Measure each affected operation at
representative sizes and contention levels before calling it an overall win. If remaining
bytes match one required output array, say so for that fixture and runtime, not for every caller.

## Resume after a merge or a context reset

1. Start from the landed revision and reread the ledger. Keep the commit, product assembly
   identities, case manifest and fixture identity together in the handoff. A squashed merge
   can change the commit ID without changing source; compare the trees before carrying test
   evidence forward. Release method tokens still require matching the exact binaries.
2. Give the next session exact artifact paths and runnable entry points for the profiler,
   the unprofiled comparison, test coverage and case analysis. Keep helpers and binary
   layouts needed by an existing driver, not just reports. Keep machine-local paths in a
   project handoff, not shared skill instructions. For a local handoff, use a stable path
   such as `~/.local/share/<repo>-audit/handoff.md`. Use a fresh output directory for new
   evidence: a resume-aware runner may skip a stage if it sees an old log or workspace.
3. Smoke-test the baseline. Compare the current case registry with the recorded one and
   list new, removed, and renamed cases before an expensive sweep. Rebuild the method and
   direct-site inventory if the relevant binaries changed. Keep unchanged history labeled
   by revision; do not sum hits across builds or renumber method tokens by name.
4. Turn gaps into work in this order: uncovered supported product behavior, then reproducible
   high-cost paths, then unattributed bytes or unobserved methods within the requested scope.
   Use a representative caller to test that a path matters. Keep separate statuses for
   “not reached by this run,” “direct instruction reached,” “allocated bytes attributed,”
   and “required storage justified.” Do not exclude product code from coverage merely because a
   test finds it hard to reach. When measuring model coverage, verify executed cases and their
   results; a source search for a generator or sampling call does not show that it ran.
5. Record accepted and rejected changes, output comparison rules, coverage exclusions and
   remaining trade-offs. For a review handoff, summarize outcomes by product area rather than
   helper name, and state whether an observed allocation win came with higher elapsed time.
