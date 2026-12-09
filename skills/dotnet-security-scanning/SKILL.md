---
name: dotnet-security-scanning
description: Use when running a security or hardening audit of a C#/.NET repository with off-the-shelf scanners, covering vulnerable NuGet packages (dotnet list package --vulnerable, OSV-Scanner), secrets in git history (Gitleaks), GitHub Actions workflows (zizmor), static analysis (Semgrep, DevSkim, Roslyn security analyzers), a manual review for memory-safety and unbounded-buffer patterns, and triaging each finding into a fix or a justified exemption with evidence.
---

# Security scanning for .NET repositories

A security audit runs several scanners, because each one sees a different kind of risk.
No single tool covers packages, secrets, workflows and code together.
The audit ends with every finding either fixed or recorded as an exemption with evidence.

Pair this skill with `dotnet-analyzers` for the Roslyn rules, `csharp-fuzzing` for turning a suspected input bug into a property, and `csharp-verification` for the done gate after fixes.

## What each tool covers

| Area | Tool | What it finds |
| --- | --- | --- |
| Known-vulnerable packages | `dotnet list package --vulnerable --include-transitive` | NuGet advisories for direct and transitive packages, per project and target framework. |
| Known-vulnerable packages | OSV-Scanner | The same advisories from the OSV database, plus lock files and other ecosystems in the repo. |
| Secrets | Gitleaks | Keys, tokens and passwords in every commit of the git history, not only the current tree. |
| CI workflows | zizmor | Template injection, unpinned actions, excess permissions, credential persistence and missing concurrency in GitHub Actions. |
| Code patterns | Semgrep | Rule packs for C#, general security audit and secrets. |
| Code patterns | DevSkim | Microsoft's rules for unsafe code, weak crypto, insecure URLs and dangerous APIs. |
| Code patterns | Roslyn security analyzers | Build-time rules, such as regular expressions built from caller input or insecure deserialization. |
| Memory and resource safety | Manual review | `Unsafe`, `stackalloc`, pooled buffers, unchecked arithmetic and unbounded queues, which scanners rarely judge well. |

## Installing the tools

Most of these are not in distribution package repositories. On Fedora:

```bash
sudo dnf install gitleaks golang cargo pipx
go install github.com/google/osv-scanner/v2/cmd/osv-scanner@latest
cargo install --locked zizmor
pipx install semgrep
dotnet tool install --global Microsoft.CST.DevSkim.CLI
```

Add `~/go/bin`, `~/.cargo/bin` and `~/.local/bin` to `PATH`.
Other distributions and macOS have the same tools through their own package managers or Homebrew.

## Running the scans

Keep every raw report outside the repository, in a scratch folder such as `~/.cache/<task>/scans`.
Write reports with each tool's own output option rather than shell redirection.
Commit fixes, never the reports.

### Packages

```bash
cd src
dotnet list <solution> package --vulnerable --include-transitive
osv-scanner scan source -r <repo-root> --format table
```

- Restore first. The `dotnet` command reads the restored assets, so an unrestored project reports nothing.
- OSV-Scanner reads versions from project files and lock files. Under central package management the `PackageReference` items carry no version, so it logs `found 0 packages` for each project. That is a blind spot, not a clean result. Trust `dotnet list package --vulnerable` for NuGet in a CPM repo, or enable lock files (`RestorePackagesWithLockFile`) so OSV-Scanner can read `packages.lock.json`.

### Secrets

```bash
gitleaks git <repo-root> --no-banner --redact --report-format json --report-path <scratch>/gitleaks.json
```

- `git` mode scans the whole history. A secret removed in a later commit is still leaked.
- `--redact` keeps the secret values out of the report and the terminal.
- A real leak needs the credential revoked or rotated first. Rewriting history comes second and does not undo the exposure.

### Workflows

```bash
zizmor --offline .github/workflows
GH_TOKEN=$(gh auth token) zizmor --persona auditor .github/workflows
```

- The default run hides low-confidence and pedantic findings. The `auditor` persona shows everything, and a token lets it check whether pinned SHAs still match tags.
- Common findings and fixes:
  - `undocumented-permissions`: add a comment after each permission saying why the job needs it.
  - `concurrency-limits`: add a `concurrency` group. Cancel superseded pull request builds; never cancel a release in progress.
  - `anonymous-definition`: give the job a `name`.
  - `stale-action-refs`: a SHA pinned to a branch, such as a shared workflow pinned to `main`, does not point to a tag. When the organisation deliberately pins its own shared workflows to branch commits, record that as an exemption rather than inventing tags.

### Static analysis

```bash
semgrep scan --config p/csharp --config p/security-audit --config p/secrets --metrics=off --json --output <scratch>/semgrep.json src .github
devskim analyze --source-code src --output-file <scratch>/devskim.sarif --output-format sarif --ignore-globs "**/bin/**,**/obj/**" --skip-git-ignored-files
```

- Read Semgrep's `errors` array, not only its `results`. `PartialParsing` warnings mean the parser skipped part of a file, often on the newest C# syntax, so a clean result there covers less than it looks.
- DevSkim flags the text `unsafe`, even inside a string literal in a test. Check each hit's file and context before treating it as code.
- Build with the repository's Roslyn security analyzers turned on. They run on every build, so a new rule after a package update shows up as a build error.

### Manual review

Scanners judge memory-safety and resource limits badly. Search the production code (not tests) and read each hit:

| Search for | Why | What is safe |
| --- | --- | --- |
| `Unsafe.As`, `Unsafe.Add`, `MemoryMarshal`, `CollectionsMarshal` | Reinterprets memory with no type check. | Each call is guarded by a type check, such as `typeof(T) == typeof(int)`, on every path that reaches it, including public constructors. |
| `stackalloc`, `fixed`, `unsafe`, `Marshal.` | Raw memory and native interop. | Sizes are bounded and checked before allocation. |
| `ArrayPool<T>.Shared.Rent` | A rented array is longer than asked for and may hold old data. | The code uses only the requested length and returns the array in a `finally`, clearing it when it held references or secrets. |
| `unchecked`, size arithmetic in `new T[...]` and `Array.Resize` | Overflow wraps to a small or negative size. | Hash mixing is fine. Growth arithmetic overflows into an exception in managed code, not corruption, but check that the limit is reached on purpose. |
| Queues, buffers and `StringBuilder`s fed by a source | Unbounded growth when the producer outruns the consumer. | A default limit with an overload that changes it, including a way to turn it off. Going past the limit fails with a clear exception. |
| `Regex` built from a parameter | Catastrophic backtracking. | A match timeout or `RegexOptions.NonBacktracking`, or a constant pattern. |
| `Type.GetType`, `Activator`, `BinaryFormatter`, `Process.Start` | Type or command injection. | Inputs come only from trusted configuration. |

A public type that reinterprets memory needs its guard in the constructor, not only in the factory method that normally creates it, because callers can construct it directly.

## Triaging findings

Sort every finding into one of three outcomes:

1. **Fix.** The finding is real and the code can change. Fix it, add a test that fails without the fix, and use `csharp-fuzzing` when the bug depends on input shape.
2. **Exemption.** The finding is a false positive, or the risk is accepted by design. Record the evidence: the tool, the rule, the file and line, and why it does not apply. Use the tool's own scoped suppression, never a blanket one, and never weaken analyzer settings to pass.
3. **Push back.** The finding describes intended behaviour, such as a library that runs code its caller supplies. State the design reason and what an attacker would need to control.

Before calling the audit done:

- Every tool ran, or its absence is stated with the reason.
- Every blind spot is named, such as OSV-Scanner under central package management or Semgrep partial parsing.
- Each fix is verified by the build and tests.
- The summary of findings, fixes and exemptions goes in the pull request, not into committed report files.
