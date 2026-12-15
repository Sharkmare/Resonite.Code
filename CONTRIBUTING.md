# Contributing

You may use AI tools, but you must review and understand every commit and pull request you submit. [AI_POLICY.md](AI_POLICY.md) sets out what that means.

## Changing the language

1. Find what the construct does in the engine and name the engine type in the specification and in a code comment.
2. Change [spec/LANGUAGE.md](spec/LANGUAGE.md) first: the construct, its meaning and its grammar.
3. Change the .NET implementation.
4. Add a fixture to `fixtures/check/` for every new finding, and an example to `examples/` for every new construct that checks clean.
5. Teach the editor grammar the new construct and add syntax test assertions for it ([editors/README.md](editors/README.md#changing-the-grammar)). A new keyword fails `EditorGrammarTests` until the grammar has it.

## Adding a finding

Add the code to `FindingCodes`, the table in the specification and a fixture that produces it. `EveryFindingCodeHasAFixture` fails until the fixture exists.

## Code style

- Keep the layers of [ARCHITECTURE.md](ARCHITECTURE.md): syntax knows nothing of catalogs, catalogs nothing of checking.
- Name things for what they hold or do. Use comments for reasons, constraints and the engine type a rule comes from, not to repeat the code.
- After writing a test, break the code it covers and check that the test fails.

## Running the tests

```powershell
dotnet test dotnet/Resonite.Code.slnx
```

```powershell
cd editors/test; npm install; node run_grammar_tests.mjs
```

`python checks/changed_tests.py` runs only the groups whose files changed.
