import importlib.util
import io
import json
from pathlib import Path
import sys
import types
import unittest
from unittest.mock import patch


spec = importlib.util.spec_from_file_location("native_entry", Path(__file__).with_name("native-entry.py"))
launcher = importlib.util.module_from_spec(spec)
if sys.platform == "win32":
    # These tests exercise protocol and classification without invoking Linux rlimits.
    with patch.dict(sys.modules, {"resource": types.ModuleType("resource")}):
        spec.loader.exec_module(launcher)
else:
    spec.loader.exec_module(launcher)

# Exact stderr bytes from the operator probe with the pinned v2 GCC image.
GCC_UNDECLARED = b"""[{"kind": "error",
  "message": "'unknown' undeclared (first use in this function)",
  "children": [{"kind": "note",
                "message": "each undeclared identifier is reported only once for each function it appears in",
                "locations": [{"caret": {"file": "/submission/main.c",
                                         "line": 1,
                                         "display-column": 25,
                                         "byte-column": 25,
                                         "column": 25},
                               "finish": {"file": "/submission/main.c",
                                          "line": 1,
                                          "display-column": 31,
                                          "byte-column": 31,
                                          "column": 31}}],
                "escape-source": false}],
  "column-origin": 1,
  "locations": [{"caret": {"file": "/submission/main.c",
                           "line": 1,
                           "display-column": 25,
                           "byte-column": 25,
                           "column": 25},
                 "finish": {"file": "/submission/main.c",
                            "line": 1,
                            "display-column": 31,
                            "byte-column": 31,
                            "column": 31}}],
  "escape-source": false}]
"""
UNDECLARED_MESSAGE = b"'unknown' undeclared (first use in this function)"


class NativeLauncherTests(unittest.TestCase):
    def test_operator_multiline_error_produces_compilation_error_status(self):
        self.assertEqual(UNDECLARED_MESSAGE, launcher.source_feedback(GCC_UNDECLARED))
        with patch.object(launcher.os, "write"), patch.object(launcher, "write_all") as feedback, \
             patch.object(launcher.signal, "SIGXFSZ", 25, create=True), \
             patch.object(launcher, "read", return_value="oom_kill 0"), \
             patch.object(launcher.subprocess, "Popen") as popen:
            popen.return_value.stderr = io.BytesIO(GCC_UNDECLARED)
            popen.return_value.wait.return_value = 1
            self.assertEqual(40, launcher.compile_program("main.c", "/submission/main.c"))
        feedback.assert_called_once_with(2, UNDECLARED_MESSAGE)

    def test_multiple_documents_and_linker_output(self):
        linker = b"/usr/bin/ld: test.o: undefined reference to `main'"
        self.assertEqual(UNDECLARED_MESSAGE + b"\n" + linker,
                         launcher.source_feedback(b"[]\n" + GCC_UNDECLARED + linker + b"\n"))
        self.assertIsNone(launcher.source_feedback(GCC_UNDECLARED + b"[\n"))
        self.assertIsNone(launcher.source_feedback(
            GCC_UNDECLARED + b'[{"kind":"internal compiler error","message":"ICE"}]\n'))

    def test_located_error_uses_metadata_even_with_remapped_name_and_infrastructure_words(self):
        message = "#error No space left on device; Cannot allocate memory; internal compiler error"
        diagnostic = [{"kind": "error", "message": message,
                       "locations": [{"caret": {"file": "remapped.cpp", "line": 90}}]}]
        self.assertEqual(message.encode(), launcher.source_feedback(json.dumps(diagnostic).encode()))

    def test_tool_failures_are_not_source_feedback(self):
        for text in (
            b"gcc: fatal error: cannot execute cc1",
            b'[{"kind":"fatal error","message":"tool unavailable","locations":[]}]',
            b'[{"kind":"internal compiler error","message":"ICE","locations":[{"caret":{"line":1}}]}]',
            b"gcc: error: undefined reference to worksheet",
        ):
            with self.subTest(text=text):
                self.assertIsNone(launcher.source_feedback(text))

    def test_waits_for_release_and_reports_load_failure_without_started_frame(self):
        events = []

        def fail_load(*args, **kwargs):
            events.append("load")
            raise OSError("test load failure")

        def release(*args):
            events.append("release")
            return b"G"

        with patch.object(launcher.os, "write", side_effect=lambda fd, data: events.append(data)), \
             patch.object(launcher.os, "read", side_effect=release), \
             patch.object(launcher.subprocess, "Popen", side_effect=fail_load):
            with self.assertRaises(OSError):
                launcher.run_program()
        self.assertEqual([launcher.NATIVE_READY, "release", "load"], events)

    def test_eof_never_loads_executable(self):
        with patch.object(launcher.os, "write"), patch.object(launcher.os, "read", return_value=b""), \
             patch.object(launcher.subprocess, "Popen") as load:
            self.assertEqual(42, launcher.run_program())
        load.assert_not_called()


if __name__ == "__main__":
    unittest.main()
