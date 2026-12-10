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

    def test_progress_resets_between_phases_and_at_completion(self):
        states = []
        events = [{"stage": "Scanning library", "current": 1, "total": 700, "unit": "songs scanned"},
                  {"stage": "Waiting for Apple Music"}, {"result": "Success"}]
        with patch.object(runtime, "_save", side_effect=lambda path, data: states.append(data.copy())):
            self.simulate(events)
        self.assertEqual((states[1]["current"], states[1]["total"], states[1]["unit"]), (1, 700, "songs scanned"))
        self.assertIsNone(states[2]["total"])
        self.assertIsNone(states[-1]["current"])

    def test_existing_window_only_reopens_for_manual_launch(self):
        with runtime.acquire_window(self.config, True):
            self.assertIsNone(runtime.acquire_window(self.config, True))
            self.assertFalse(runtime.window_requested(self.config))
            self.assertIsNone(runtime.acquire_window(self.config, False))
            self.assertTrue(runtime.window_requested(self.config))
            self.assertFalse(runtime.window_requested(self.config))

    def test_settings_routes_new_and_existing_configuration(self):
        with patch.object(runtime.subprocess, "Popen") as launch:
            runtime.open_settings(self.config)
            self.assertIn("Configure", launch.call_args.args[0])
            self.config.write_text("{}")
            runtime.open_settings(self.config)
            self.assertIn("EditConfig", launch.call_args.args[0])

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
