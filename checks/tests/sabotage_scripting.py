import argparse
import json
import pathlib
import subprocess
import sys

TESTS = pathlib.Path(__file__).resolve().parent
REPOSITORY = TESTS.parents[1]
DEFAULT_PROJECT = "Resonite.Code.TypeScript.Tests"
MUTATIONS = TESTS / "typescript_mutations.json"
REQUIRED_KEYS = ("name", "file", "anchor", "replacement", "filter")


def load_mutations(path):
    mutations = json.loads(path.read_text(encoding="utf-8"))
    for mutation in mutations:
        missing = [key for key in REQUIRED_KEYS if key not in mutation]
        if missing:
            raise ValueError(f"mutation {mutation.get('name', '?')} has no {', '.join(missing)}")
    return mutations


def mutated_text(text, anchor, replacement):
    count = text.count(anchor)
    if count != 1:
        raise ValueError(f"anchor occurs {count} times, expected once: {anchor[:80]!r}")
    return text.replace(anchor, replacement)


def tests_fail(project, test_filter):
    completed = subprocess.run(
        ["dotnet", "test", str(REPOSITORY / "dotnet" / "tests" / project / f"{project}.csproj"), "--nologo", "--filter", test_filter],
        capture_output=True, text=True)
    summary = [line.strip() for line in completed.stdout.splitlines()
               if "Passed!" in line or "Failed!" in line or "error CS" in line]
    # A mutant that does not compile proves nothing about the tests.
    return completed.returncode != 0 and "Failed!" in completed.stdout, summary[-1] if summary else completed.stdout[-300:]


def run_mutation(mutation):
    path = REPOSITORY / mutation["file"]
    original = path.read_bytes()
    try:
        path.write_bytes(mutated_text(original.decode("utf-8"), mutation["anchor"], mutation["replacement"]).encode("utf-8"))
        return tests_fail(mutation.get("project", DEFAULT_PROJECT), mutation["filter"])
    finally:
        path.write_bytes(original)


def main():
    parser = argparse.ArgumentParser(description="Break a scripting front end one way at a time; with --mutation NAME the exit is non-zero when the tests catch it.")
    parser.add_argument("--mutations", type=pathlib.Path, default=MUTATIONS)
    parser.add_argument("--mutation", help="run only the mutation of this name")
    arguments = parser.parse_args()
    try:
        mutations = load_mutations(arguments.mutations)
    except (ValueError, json.JSONDecodeError) as error:
        print(f"sabotage_scripting: {error}", file=sys.stderr)
        return 2
    if arguments.mutation:
        mutations = [mutation for mutation in mutations if mutation["name"] == arguments.mutation]
        if not mutations:
            print(f"sabotage_scripting: no mutation named {arguments.mutation}", file=sys.stderr)
            return 2

    caught = 0
    for mutation in mutations:
        try:
            failed, summary = run_mutation(mutation)
        except ValueError as error:
            print(f"sabotage_scripting: {mutation['name']}: {error}", file=sys.stderr)
            return 2
        caught += failed
        print(f"{'caught' if failed else 'MISSED'} {mutation['name']}: {summary}", flush=True)
    print(f"{caught} of {len(mutations)} mutations caught")
    if arguments.mutation:
        return 1 if caught else 0
    return 0 if caught == len(mutations) else 1


if __name__ == "__main__":
    sys.exit(main())
