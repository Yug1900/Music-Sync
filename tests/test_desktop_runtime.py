import json
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

from desktop import runtime


class DesktopWorkerTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        env = patch.dict(os.environ, LOCALAPPDATA=temp.name)
        env.start()
        self.addCleanup(env.stop)
        self.config = Path(temp.name) / "a config.json"

    def simulate(self, events, exitcode=0):
        output = "\n".join("MUSIC_SYNC_EVENT " + json.dumps(event) for event in events)
        code = f"print({output!r}); raise SystemExit({exitcode})"
        with patch.object(runtime, "_shell", return_value=[sys.executable, "-c", code]):
            return runtime.run_worker(self.config)

    def test_structured_result_is_persisted_and_scoped(self):
        self.assertEqual(self.simulate([{"stage": "Scanning"}, {"result": "Needs attention", "detail": "Review 1 track"}]), 0)
        state = runtime.read_status(self.config)
        self.assertEqual(state["detail"], "Review 1 track")
        self.assertEqual(state["result"], "Needs attention")
        self.assertFalse(state["running"])
        self.assertTrue(state["finished"])
        self.assertEqual(runtime.read_status(self.config.with_suffix(".other"))["result"], "")

    def test_missing_result_is_failure(self):
        self.assertEqual(self.simulate([], 1), 1)
        self.assertEqual(runtime.read_status(self.config)["result"], "Failed")

    def test_reader_sees_terminal_result_when_worker_exits_during_refresh(self):
        with patch.object(runtime, "_load", side_effect=[
            {"running": True, "stage": "Verifying"},
            {"running": False, "stage": "", "result": "Success"},
        ]):
            self.assertEqual(runtime.read_status(self.config)["result"], "Success")

    def test_overlap_and_interruption(self):
        lock, path = runtime._paths(self.config)
        with runtime._lock(lock):
            runtime._save(path, {"running": True, "stage": "Scanning"})
            self.assertTrue(runtime.read_status(self.config)["running"])
            with patch.object(runtime, "_shell", side_effect=AssertionError("overlap launched")):
                self.assertEqual(runtime.run_worker(self.config), 0)
        state = runtime.read_status(self.config)
        self.assertFalse(state["running"])
        self.assertEqual(state["result"], "Needs attention")
