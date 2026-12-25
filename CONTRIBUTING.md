# Contributing

You may use AI tools, but you must review and understand every commit and pull request you submit. [AI_POLICY.md](AI_POLICY.md) sets out what that means.

## Reporting a file we handle wrong

Resonite Code the checker gets wrong is the most useful report you can send: a finding the engine would not raise, one it misses, text the parser refuses, or an object the text cannot describe. Open an issue with the **A file we handle wrong** form: it asks for the text (or the package or record it came from), the command you ran, the checker's findings, what Resonite does with the same object, the catalog you used and the versions. Paste short text into the form; zip longer files and packages, since GitHub refuses `.rcode`, `.resonitepackage` and `.brson` as they are, and link them instead when they are over 25 MB. Issues are public: share only what you have the right to share.

Without a file, use **Something went wrong** for a problem, **I wish it could do this** for something new you want to make or do in Resonite, and **Question, or not sure if it's a bug** for anything else. None of them needs programming knowledge: only a title and a short description are required.

## Changing the language

1. Find what the construct does in the engine and name the engine type in the specification.
2. Change [spec/LANGUAGE.md](spec/LANGUAGE.md) first: the construct, its meaning and its grammar.
3. Change the .NET implementation.
4. Add a fixture to `fixtures/check/` for every new finding, and an example to `examples/` for every new construct that checks clean.
5. Teach the editor grammar the new construct and add syntax test assertions for it ([editors/README.md](editors/README.md#changing-the-grammar)). A new keyword fails `EditorGrammarTests` until the grammar has it.

## Adding a finding

Add the code to `FindingCodes`, the table in the specification and a fixture that produces it. `EveryFindingCodeHasAFixture` fails until the fixture exists.

## Code style

- Keep the layers of [ARCHITECTURE.md](ARCHITECTURE.md): syntax knows nothing of catalogs, catalogs nothing of checking.
- Name things for what they hold or do, so the code explains itself. The default is no comment.
- Write no docstrings: nothing at the top of a file and nothing at the start of a function or class. Command line help goes in the argument parser.
- Add a comment only when it is necessary, for a reason or trap the code cannot show, on one short line. In C#, use `///` only on a public member whose name and signature cannot carry the meaning.
- Do not wrap by hand: a comment, sentence, paragraph or list item is one line.
- When you change code, remove the docstrings and unnecessary comments of that code in the same change.
- Before you add a generic function, look for it in the repository. Use or extend what exists.
- After writing a test, break the code it covers and check that the test fails.

## Running the tests

```powershell
dotnet test dotnet/Resonite.Code.slnx
```

```powershell
cd editors/test; npm install; node run_grammar_tests.mjs
```

`python checks/changed_tests.py` runs only the groups whose files changed. It needs nothing outside the repository: the runner is `checks/test_runner.py`, and `CHANGED_TESTS_RUNNER` names another copy of it to run instead.

## Changelog

[CHANGELOG.md](CHANGELOG.md) is written from the commit history by `python checks/changelog.py --write`, never by hand. Each commit on `main` is one line, its subject and short hash, under the newest version tag that contains it, or under Unreleased. So write the subject as the line a reader of the changelog should see: the feature, fix or change itself, at most 60 characters, without a full stop.

A subject starts with its type, `feat`, `fix`, `perf`, `refactor`, `docs`, `test`, `build`, `ci`, `chore` or `revert`, with an optional scope: `feat: Login`, `fix(ui): Step keys`. It does not name the files edited or how the change was checked, and most commits have no body.

Authors do not touch CHANGELOG.md. Whoever merges into `main` regenerates it after the merge and commits it with the trailer `Changelog: skip`. The Changelog workflow fails on `main` when the file is missing any commit before HEAD.

A trailer at the end of the commit message changes a commit's line:

```text
Changelog: skip
```

leaves the commit out: merges, typo fixes, banner changes. Any other text replaces the subject:

```text
Changelog: Refuse empty files instead of crashing on them
```

A release is one commit and one tag. `python checks/changelog.py --write --release v0.2.0` heads the untagged commits `v0.2.0`; commit that with `Changelog: skip`, then tag the commit `v0.2.0`. The Release workflow checks the changelog at the tag and publishes that section as the GitHub release notes.

`python checks/tests/test_changelog.py` tests the generator, and `python checks/tests/sabotage_changelog.py` shows each test fails when the generator is broken.
