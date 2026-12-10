import unittest
import queue
import tempfile
from pathlib import Path
from unittest.mock import Mock, patch

from desktop.ui import Window


class WindowActionsTest(unittest.TestCase):
    def window(self):
        window = Window.__new__(Window)
        window.config = Path("config.json")
        window.busy = False
        window.config_ready = True
        window.sync_button = Mock()
        window.stage = Mock()
        window.root = Mock()
        return window

    def test_sync_starts_once_and_disables_button(self):
        window = self.window()
        with patch("desktop.ui.runtime.start_sync") as start:
            window._sync()
            window._sync()
        start.assert_called_once_with(window.config)
        window.sync_button.configure.assert_called_with(state="disabled")

    def test_schedule_rejects_nonpositive_hours(self):
        window = self.window()
        window.hours = Mock(get=Mock(return_value="0"))
        window.start = Mock(get=Mock(return_value="09:00"))
        window._task = Mock()
        with patch("desktop.ui.messagebox.showerror") as error:
            window._save_schedule()
        error.assert_called_once()
        window._task.assert_not_called()

    def test_schedule_refresh_only_when_enabled(self):
        for enabled in (False, True):
            with self.subTest(enabled=enabled):
                window = self.window()
                window.events = queue.Queue()
                window.events.put(("schedule", {"enabled": enabled}))
                window.schedule_loaded = True
                window.schedule_timer = None
                window.tray = None
                window.save_button = Mock()
                window.pause_button = Mock()
                window.schedule_text = Mock()
                window._drain()
                window.pause_button.configure.assert_called_with(state="normal" if enabled else "disabled")
                self.assertEqual(window.root.after.call_count, 2 if enabled else 1)
                if enabled:
                    self.assertEqual(window.root.after.call_args_list[0].args[0], 900000)

    def test_running_progress_clears_when_idle(self):
        window = self.window()
        window.tray = None
        window.playlist = Mock()
        window.outcome = Mock()
        window.progress_text = Mock()
        window.progress_bar = Mock()
        window.review_button = Mock()
        with tempfile.TemporaryDirectory() as temp:
            window.config = Path(temp) / "config.json"
            window.config.write_text('{"PlaylistName":"Fixture"}')
            status = {"running": True, "stage": "Scanning", "current": 1, "total": 700, "unit": "songs scanned"}
            with patch("desktop.ui.runtime.window_requested", return_value=False), patch("desktop.ui.runtime.read_status", return_value=status):
                window._refresh()
                window.progress_text.set.assert_called_with("1 of 700 songs scanned")
                status.update(running=False, stage="", result="Success")
                window._refresh()
                window.progress_text.set.assert_called_with("")
                window.progress_bar.pack_forget.assert_called()

    def test_closing_without_tray_quits(self):
        window = self.window()
        window.tray = None
        window._close()
        window.root.destroy.assert_called_once()


if __name__ == "__main__":
    unittest.main()
