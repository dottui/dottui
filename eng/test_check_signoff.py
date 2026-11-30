#!/usr/bin/env python3
"""Tests for eng/check-signoff.py. Run: python3 eng/test_check_signoff.py

Builds a throwaway git repository under artifacts/ (git-ignored) and runs the check over real commits.
"""
import pathlib
import shutil
import subprocess
import sys
import unittest

HERE = pathlib.Path(__file__).resolve().parent
SCRIPT = HERE / "check-signoff.py"
WORK = HERE.parent / "artifacts" / "signoff-test"


def git(*args: str) -> str:
    done = subprocess.run(["git", "-C", str(WORK), "-c", "user.name=A Tester", "-c", "user.email=tester@example.com",
                           "-c", "commit.gpgsign=false", *args], check=True, capture_output=True, text=True)
    return done.stdout.strip()


def commit(message: str) -> str:
    git("commit", "--allow-empty", "-q", "-m", message)
    return git("rev-parse", "HEAD")


def check(base: str, head: str) -> subprocess.CompletedProcess:
    return subprocess.run([sys.executable, str(SCRIPT), str(WORK), base, head], capture_output=True, text=True)


class SignOffTests(unittest.TestCase):
    def setUp(self) -> None:
        shutil.rmtree(WORK, ignore_errors=True)
        WORK.mkdir(parents=True)
        git("init", "-q")
        self.base = commit("chore: base, which is before the range and is not checked")

    def tearDown(self) -> None:
        shutil.rmtree(WORK, ignore_errors=True)

    def test_every_commit_signed_off_passes(self) -> None:
        commit("fix: one\n\nSigned-off-by: A Tester <tester@example.com>")
        head = commit("fix: two\n\nBody.\n\nSigned-off-by: A Tester <tester@example.com>\nReviewed-by: B <b@example.com>")
        done = check(self.base, head)
        self.assertEqual(0, done.returncode, done.stdout + done.stderr)
        self.assertIn("2 commit(s) checked, 0 without a sign-off", done.stdout)

    def test_one_commit_without_sign_off_fails_and_is_named(self) -> None:
        commit("fix: signed\n\nSigned-off-by: A Tester <tester@example.com>")
        unsigned = commit("fix: not signed")
        head = commit("fix: signed again\n\nSigned-off-by: A Tester <tester@example.com>")
        done = check(self.base, head)
        self.assertEqual(1, done.returncode, done.stdout + done.stderr)
        self.assertIn(unsigned[:12], done.stdout)
        self.assertIn("3 commit(s) checked, 1 without a sign-off", done.stdout)

    def test_a_sign_off_must_be_a_line_of_its_own_with_a_name_and_an_address(self) -> None:
        for message in ("fix: a\n\nI did not write Signed-off-by: A Tester <tester@example.com> here",
                        "fix: b\n\nSigned-off-by: A Tester",
                        "fix: c\n\nSigned-off-by: <tester@example.com>",
                        "fix: d\n\nsigned-off-by A Tester <tester@example.com>"):
            self.setUp()
            head = commit(message)
            done = check(self.base, head)
            self.assertEqual(1, done.returncode, message)

    def test_an_empty_range_fails_so_a_wrong_base_cannot_pass(self) -> None:
        done = check(self.base, self.base)
        self.assertEqual(1, done.returncode, done.stdout + done.stderr)
        self.assertIn("0 commit(s)", done.stdout)

    def test_an_unknown_commit_fails(self) -> None:
        done = check(self.base, "0" * 40)
        self.assertNotEqual(0, done.returncode)

    def test_merge_commits_are_not_checked(self) -> None:
        first = commit("fix: on main\n\nSigned-off-by: A Tester <tester@example.com>")
        git("checkout", "-q", "-b", "side", self.base)
        commit("fix: on side\n\nSigned-off-by: A Tester <tester@example.com>")
        git("merge", "-q", "--no-ff", "-m", "Merge main into side", first)
        done = check(self.base, git("rev-parse", "HEAD"))
        self.assertEqual(0, done.returncode, done.stdout + done.stderr)
        self.assertIn("2 commit(s) checked", done.stdout)


if __name__ == "__main__":
    unittest.main()
