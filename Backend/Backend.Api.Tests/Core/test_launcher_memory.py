"""Database-free contract tests for the trusted launcher; no container is started."""
import runpy
import unittest
from pathlib import Path


launcher = runpy.run_path(str(Path(__file__).resolve().parents[2]
                              / "Backend.JudgeWorker/Docker/judge-python/judge-entry.py"))


class LauncherMemoryTests(unittest.TestCase):
    def test_exact_canonical_limit(self):
        for limit in ("67108864", "134217728"):
            launcher["verify_memory"]([limit], limit)

    def test_invalid_argument(self):
        for args in ([], ["1", "2"], [""], ["+134217728"], ["0134217728"],
                     ["134217728 "], ["０"], ["0"], ["1"], ["2147483648"]):
            with self.subTest(args=args), self.assertRaises(launcher["IsolationFailure"]):
                launcher["verify_memory"](args, args[0] if args else "")

    def test_missing_unlimited_or_unequal_kernel_limit(self):
        for effective in ("", "max", "67108864", "268435456"):
            with self.subTest(effective=effective), self.assertRaises(launcher["IsolationFailure"]):
                launcher["verify_memory"](["134217728"], effective)


if __name__ == "__main__":
    unittest.main()
