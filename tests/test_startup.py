import base64
import json
import re
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from desktop import startup


class StartupTests(unittest.TestCase):
    def test_enabled_is_scoped_to_config_shortcut(self):
        with tempfile.TemporaryDirectory() as directory, patch.object(startup, "_startup_folder", return_value=Path(directory)):
            config = Path(directory) / "config one.json"
            self.assertFalse(startup.enabled(config))
            link = startup._shortcut(config)
            link.parent.mkdir(parents=True, exist_ok=True)
            link.touch()
            self.assertTrue(startup.enabled(config))
            self.assertFalse(startup.enabled(Path(directory) / "different.json"))

    def test_disable_only_removes_this_config_shortcut(self):
        with tempfile.TemporaryDirectory() as directory, patch.object(startup, "_startup_folder", return_value=Path(directory)):
            config = Path(directory) / "Music & Sync.json"
            link = startup._shortcut(config)
            link.parent.mkdir(parents=True, exist_ok=True)
            link.touch()
            startup.set_enabled(config, False)
            self.assertFalse(link.exists())
            startup.set_enabled(config, False)  # Idempotent.

    def test_enable_builds_hidden_tray_shortcut_with_quoted_config(self):
        with tempfile.TemporaryDirectory() as directory, patch.object(startup, "_startup_folder", return_value=Path(directory)), \
             patch.object(startup, "ROOT", Path(directory) / "Music Sync"), \
             patch.object(startup.sys, "executable", str(Path(directory) / "Python 3/python.exe")), \
             patch.object(startup.shutil, "which", return_value="powershell.exe"), \
             patch.object(startup.subprocess, "run") as run:
            config = Path(directory) / "A & B/config file.json"
            startup.set_enabled(config, True)
        command = run.call_args.args[0]
        self.assertIn("-WindowStyle", command)
        script = base64.b64decode(command[-1]).decode("utf-16le")
        payload = json.loads(base64.b64decode(re.search(r"FromBase64String\('([^']+)'\)", script).group(1)))
        self.assertIn("pythonw.exe", payload["pythonw"])
        self.assertIn("--tray", payload["arguments"])
        self.assertIn('"' + str(config.resolve()) + '"', payload["arguments"])
        self.assertIn("CreateShortcut", script)

    def test_reject_non_boolean_setting(self):
        with self.assertRaises(ValueError):
            startup.set_enabled(Path("config.json"), 1)


if __name__ == "__main__":
    unittest.main()
