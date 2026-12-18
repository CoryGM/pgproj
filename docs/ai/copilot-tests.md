# GitHub Copilot Test-Writing Instructions for pgproj

These instructions tell GitHub Copilot how to safely generate or modify tests in
this repository without breaking architectural invariants or changing behavior.

---

## 1. General Principles

Copilot must:
- Preserve existing test behavior.
- Add tests only when they validate existing functionality.
- Avoid rewriting large portions of the test suite unless explicitly instructed.
- Prefer small, focused tests over broad integration rewrites.

Copilot must not:
- Change public APIs to “make tests pass.”
- Change semantic model behavior to satisfy tests.
- Change diff engine behavior to satisfy tests.
- Change SQL generation behavior to satisfy tests.

---

## 2. Test Coverage Priorities

Copilot should prioritize tests for:
- SQL parsing (PgProj.Parser)
- Semantic model construction (PgProj.Semantics)
- Dependency graph correctness (PgProj.Dependencies)
- DiffEngine correctness (PgProj.Diff)
- SQL generation (PgProj.Deploy)
- The engine's calls and results (PgProj.Engine: statuses, typed warnings and refusals, file sources, the public surface in `PublicApi.txt`, the library page's examples)
- CLI behavior (PgProj.Cli: options, help, what it prints and exits with)

---

## 3. Test Style Rules

Copilot should:
- Use Arrange/Act/Assert structure.
- Prefer deterministic inputs and outputs.
- Avoid mocking PgQuery unless absolutely necessary.
- Use real SQL snippets for parser tests.
- Use small semantic models for diff tests.
- Use explicit expected SQL for deployment tests.

Copilot must not:
- Introduce flaky tests.
- Introduce timing-based tests, except as below.
- Introduce network-dependent tests.

Timed tests are allowed for two purposes (the user's decision of 2026-10-21): to keep a **directional history** of performance (how a measured step
moves from change to change), and to **compare performance characteristics before and after a change** (for example, that doubling an input no
longer quadruples a step's time). A timed test must still not be flaky. It compares measurements taken in the same run (one size against another,
one way against another) rather than an absolute number of milliseconds, and it allows a generous margin, so a slow or busy machine does not fail it.
Where a deterministic check exists (a counter of the work done, as G-310's `TextPassCounter` and G-314's `ColumnKeyLookup` count), prefer it, or use
both. A timed test carries `[TestCategory("Performance")]` and `[DoNotParallelize]`, times with its project's `TimedRuns` (after a warm-up, the fastest of
the runs: a busy machine only adds time, G-327, G-330), and is checked to fail against the code before the change it guards where that code can be run (G-321).

---

## 4. Adding New Tests

When adding tests, Copilot must:
- Base test behavior strictly on existing code.
- Validate real behavior, not hypothetical behavior.
- Avoid speculative architectural changes.

---

## 5. Modifying Existing Tests

Copilot may:
- Fix broken assertions.
- Improve readability.
- Reduce duplication.
- Add missing edge cases.
- Delete scratch/diagnostic tests (see section 6) without explicit approval.

Copilot must not:
- Change test intent.
- Remove tests unless explicitly instructed, except scratch tests as defined in section 6.
- Change expected outputs unless the code has changed.

---

## 6. Scratch and Diagnostic Tests

A "scratch test" is a temporary test written to inspect behavior (for example, dumping an
AST) rather than to validate it. Copilot may delete scratch tests **without asking for
approval**.

A test qualifies as a scratch test only if **all** of the following are true:

- It performs no real validation. It either calls `Assert.Fail(...)` unconditionally to
  print diagnostic output, or asserts nothing meaningful about behavior.
- It fails (or is ignored) by design, not because of a regression.
- Removing it does not reduce coverage of any production behavior.

Common indicators: names such as `Scratch*`, `Dump*`, `Debug*`, `Temp*`, or `Explore*`;
`Assert.Fail` used to emit serialized state; bodies that only print or format data.

Rules:

- Copilot must confirm a test is genuinely a scratch test by reading its body before
  deleting it. When in doubt, ask.
- A failing test is **not** a scratch test merely because it fails. A genuine test that
  fails indicates a bug or regression and must be investigated and fixed, never deleted.
- Copilot must never reclassify a real test as a scratch test in order to make the suite
  pass. This is expressly forbidden by section 1.
- Deletions of scratch tests must be named in the change that makes them (its commit message).

All other test removals still require explicit instruction from the user.

A test that asserts behavior the user has since changed is **replaced** by a test of the new behavior, not deleted and not loosened (G-136 replaced G-118's;
the G-106 example statements were swapped as each kind was modeled). The change that does it says so.

---

## 7. What a Change's Tests Must Show

(Moved here from the maintainer's gap analysis on 2026-12-03.)

- **Convergence is the test of a modeled thing.** After `publish --execute`, `diff` against the same database reports `0/0/0`. Most defects found have been a
  thing that deployed but never converged (a phantom diff: a view PostgreSQL prints differently, a default with an implicit cast, an unqualified name), and the
  worst were silent: an object read as empty, a character changed, a statement ignored.
- **Silent is worse than loud.** A statement pgproj does not model is a `build` warning naming it; something it cannot deploy is refused before anything runs;
  something that discards data needs `--allow-destructive`. A test checks the warning or refusal, not only the happy path.
- **Both directions, for every comparison.** Diff a model against itself and assert an empty change set; diff two inputs that differ only cosmetically
  (whitespace, identifier casing, order within an order-insensitive collection) and assert no change; diff two inputs that genuinely differ and assert the
  change. The last is the one that catches a missed migration, the dangerous direction. Every lossy normalization needs both.
- **Tests at every layer the change touches** (parser, semantics, diff, deploy, live loader in `PgProj.Core.Tests`, engine, CLI), with real SQL snippets.
- **Include the plain shapes:** unnamed constraints, the `public` schema, a second `publish` after the first. A pass on an older server says nothing about what
  18 adds.
- **A new object kind, or new data a live database can hold, gets a Docker end-to-end test** on every supported version (`tools/test-all-versions.sh`; a
  version-specific test is marked `[PostgreSqlVersion]`) using `EndToEndSupport` (`CreateDatabaseAsync`, `CreateProjectDirectory`, `WriteSchema`, `RunAsync`,
  `AssertDiffIsEmptyAsync`, `ScalarTextAsync`, `ExecuteAsync`): publish, read back the catalog, re-diff `0/0/0`, a second publish changes nothing, the same object
  written another way is no change, a round trip through `init` into a second database, a change, a destructive removal refused until `--allow-destructive`,
  `schemas` scoping, and what PostgreSQL makes on its own (a shell operator, a range type's cast) not read as the project's.
- **A survivor of mutation testing** (`tools/mutation`, `DEVELOPING.md` §7; G-421) gets a test of the behaviour it hides, written like any other test here, not
  one aimed at the mutant's text. A `// Stryker disable once <mutator> : <reason>` comment is only for a change no test could ever notice, and its reason says
  why; it never stands in for a missing test or hides wrong behaviour, which becomes a gap.
- **The unit suites cannot detect loader-SQL regressions:** a change to `LiveDatabaseModelLoader` is not verified until the Docker suite has run.
  `ServerVersionTests` fails if the server is not the major version the image names.

---

# End of Copilot Test Instructions
