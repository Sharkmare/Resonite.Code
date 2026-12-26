import importlib.util
import json
import os
import re
import subprocess
import sys
import tempfile
import unittest

CHECKS = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
LAUNCHER = os.path.join(CHECKS, "changed_tests.py")
WORKFLOW = os.path.join(CHECKS, "..", ".github", "workflows", "build-and-test.yml")
# An absolute Windows or POSIX home path, which a fresh clone on another machine would not have.
MACHINE_PATH = re.compile(r"[A-Za-z]:[/\\]|/home/|/Users/")


def load_launcher():
    spec = importlib.util.spec_from_file_location("changed_tests_under_test", LAUNCHER)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def environment_without_override():
    return {name: value for name, value in os.environ.items() if name != "CHANGED_TESTS_RUNNER"}


def groups_neither_run_nor_excused(group_ids, workflow):
    run = {name for line in re.findall(r"changed_tests\.py .*--only (.+)", workflow) for name in line.split()}
    # A local-only group starts its comment line, so a word in a sentence does not excuse it.
    comment = re.search(r"^# Local only.*\n((?:#.*\n)*)", workflow, re.MULTILINE)
    excused = re.findall(r"^# ([\w-]+)", comment.group(1), re.MULTILINE) if comment else []
    return [name for name in group_ids if name not in run and name not in excused]


class WorkflowTests(unittest.TestCase):
    def test_every_group_runs_on_github_or_is_named_local_only(self):
        with open(os.path.join(CHECKS, "test_groups.json"), encoding="utf-8") as file:
            group_ids = [group["id"] for group in json.load(file)["groups"]]
        with open(WORKFLOW, encoding="utf-8") as file:
            self.assertEqual([], groups_neither_run_nor_excused(group_ids, file.read()))

    def test_a_forgotten_group_is_found(self):
        workflow = "# Local only:\n# The dotnet tests of a live session.\n# slow needs a machine.\n" \
                   "run: python checks/changed_tests.py --all --only fast\n"
        self.assertEqual(["dotnet"], groups_neither_run_nor_excused(["fast", "slow", "dotnet"], workflow))


class LauncherTests(unittest.TestCase):
    def test_the_runner_in_the_repository_is_the_default(self):
        saved = os.environ.pop("CHANGED_TESTS_RUNNER", None)
        try:
            self.assertEqual(os.path.join(CHECKS, "test_runner.py"), load_launcher().runner_path())
        finally:
            if saved is not None:
                os.environ["CHANGED_TESTS_RUNNER"] = saved

    def test_the_variable_names_another_runner(self):
        with tempfile.TemporaryDirectory() as folder:
            stand_in = os.path.join(folder, "stand_in.py")
            with open(stand_in, "w", encoding="utf-8") as file:
                file.write("import sys\n\ndef main_for_project(root, config, state):\n    print('stand-in', root)\n    return 7\n")
            completed = subprocess.run([sys.executable, LAUNCHER], capture_output=True, text=True,
                                       env={**environment_without_override(), "CHANGED_TESTS_RUNNER": stand_in})
        self.assertEqual(7, completed.returncode, completed.stderr)
        self.assertIn("stand-in", completed.stdout)

    def test_the_checks_name_no_path_on_this_machine(self):
        for name in ("changed_tests.py", "test_runner.py"):
            with open(os.path.join(CHECKS, name), encoding="utf-8") as file:
                self.assertIsNone(MACHINE_PATH.search(file.read()), name)

    def test_the_default_runner_lists_the_groups(self):
        completed = subprocess.run([sys.executable, LAUNCHER, "--list"], capture_output=True, text=True,
                                   env=environment_without_override())
        self.assertEqual(0, completed.returncode, completed.stderr)
        self.assertIn("test-runner", completed.stdout)


if __name__ == "__main__":
    unittest.main()
