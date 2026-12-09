import subprocess
import sys
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from desktop import schedule


class ScheduleTests(unittest.TestCase):
    def test_task_is_per_user_and_configuration(self):
        with patch.dict("os.environ", {"USERDOMAIN": "PC", "USERNAME": "Alice"}):
            first = schedule._task_name(Path("config one.json"))
            self.assertEqual(first, schedule._task_name(Path("config one.json")))
            self.assertNotEqual(first, schedule._task_name(Path("config two.json")))
        with patch.dict("os.environ", {"USERDOMAIN": "PC", "USERNAME": "Bob"}):
            self.assertNotEqual(first, schedule._task_name(Path("config one.json")))

    def test_save_passes_safe_paths_and_schedule_values(self):
        with patch.object(schedule, "_call") as call:
            schedule.save_schedule(Path("C:/Users/A Name/config & data.json"), 168, "08:30")
        args, kwargs = call.call_args
        self.assertEqual(args, ("save", Path("C:/Users/A Name/config & data.json")))
        self.assertEqual(kwargs, {"hours": 168, "start": "08:30"})

    def test_save_rejects_invalid_interval_or_wall_time(self):
        with patch.object(schedule, "_call") as call:
            for hours, start in [(0, "09:00"), (745, "09:00"), (True, "09:00"), (2.5, "09:00"), (2, "9:00"), (2, "24:00")]:
                with self.subTest(hours=hours, start=start), self.assertRaises(ValueError):
                    schedule.save_schedule(Path("config.json"), hours, start)
            call.assert_not_called()

    def test_get_schedule_returns_scheduler_values(self):
        expected = {"enabled": True, "hours": 6, "start": "08:30", "next_run": "2026-12-09T14:30:00"}
        with patch.object(schedule, "_call", return_value=expected) as call:
            self.assertEqual(schedule.get_schedule(Path("config.json")), expected)
            call.assert_called_once_with("get", Path("config.json"))

    def test_scheduler_errors_are_visible_as_schedule_errors(self):
        error = subprocess.CalledProcessError(1, ["powershell"], output='{"error":"Access is denied"}')
        with patch.object(schedule.subprocess, "run", side_effect=error), \
             patch.object(schedule.shutil, "which", return_value="powershell.exe"):
            with self.assertRaisesRegex(schedule.ScheduleError, "Access is denied"):
                schedule.get_schedule(Path("config.json"))

    def test_com_helper_uses_locale_free_duration_and_allows_battery_runs(self):
        self.assertIn("[Xml.XmlConvert]::ToTimeSpan", schedule._PS)
        self.assertIn("DisallowStartIfOnBatteries = $false", schedule._PS)
        self.assertIn("StopIfGoingOnBatteries = $false", schedule._PS)
        self.assertIn("GetBaseException().HResult", schedule._PS)
        self.assertIn("StartWhenAvailable = $true", schedule._PS)
        self.assertIn("MultipleInstances = 2", schedule._PS)


if __name__ == "__main__":
    unittest.main()
