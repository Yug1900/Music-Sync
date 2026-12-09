"""Per-user Windows Task Scheduler integration for periodic Music-Sync runs."""
import base64
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
from datetime import datetime

ROOT = Path(__file__).resolve().parent.parent
MAX_HOURS = 31 * 24

_PS = r'''
$ErrorActionPreference = 'Stop'
$p = ConvertFrom-Json ([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('__PAYLOAD__')))
try {
$service = New-Object -ComObject Schedule.Service
$service.Connect()
$folder = $service.GetFolder('\')
$task = $null
try { $task = $folder.GetTask($p.name) } catch {
  if ($_.Exception.GetBaseException().HResult -ne -2147024894) { throw }
}
if ($p.operation -eq 'get') {
  if ($null -eq $task) { @{enabled=$false; hours=24; start='09:00'; next_run=''} | ConvertTo-Json -Compress; exit }
  $trigger = $task.Definition.Triggers | Select-Object -First 1
  $hours = 24
  if ($trigger.Repetition.Interval) { $hours = [int][Xml.XmlConvert]::ToTimeSpan($trigger.Repetition.Interval).TotalHours }
  $start = ([datetime]$trigger.StartBoundary).ToString('HH:mm', [Globalization.CultureInfo]::InvariantCulture)
  $next = ''
  if ($task.Enabled -and $task.NextRunTime -ne [datetime]::MinValue) { $next = $task.NextRunTime.ToString('yyyy-MM-ddTHH:mm:ss', [Globalization.CultureInfo]::InvariantCulture) }
  @{enabled=[bool]$task.Enabled; hours=$hours; start=$start; next_run=$next} | ConvertTo-Json -Compress
} elseif ($p.operation -eq 'disable') {
  if ($null -ne $task) { $task.Enabled = $false }
  @{ok=$true} | ConvertTo-Json -Compress
} else {
  $definition = $service.NewTask(0)
  $definition.RegistrationInfo.Description = 'Periodic Music-Sync run for this user and configuration.'
  $definition.Principal.UserId = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
  $definition.Principal.LogonType = 3
  $definition.Principal.RunLevel = 0
  $definition.Settings.Enabled = $true
  $definition.Settings.StartWhenAvailable = $true
  $definition.Settings.MultipleInstances = 2
  $definition.Settings.ExecutionTimeLimit = 'PT0S'
  $definition.Settings.DisallowStartIfOnBatteries = $false
  $definition.Settings.StopIfGoingOnBatteries = $false
  $trigger = $definition.Triggers.Create(1)
  $trigger.StartBoundary = [datetime]::Now.ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture) + 'T' + $p.start + ':00'
  $trigger.Enabled = $true
  $trigger.Repetition.Interval = 'PT' + $p.hours + 'H'
  $action = $definition.Actions.Create(0)
  $action.Path = $p.pythonw
  $action.Arguments = $p.arguments
  $action.WorkingDirectory = $p.root
  # TASK_VALIDATE_ONLY validates without storing the task.
  [void]$folder.RegisterTaskDefinition($p.name, $definition, 1, $null, $null, 3, $null)
  [void]$folder.RegisterTaskDefinition($p.name, $definition, 6, $null, $null, 3, $null)
  @{ok=$true} | ConvertTo-Json -Compress
}
} catch {
  [Console]::Out.WriteLine((@{error=$_.Exception.GetBaseException().Message} | ConvertTo-Json -Compress))
  exit 1
}
'''


class ScheduleError(RuntimeError):
    """Task Scheduler could not read or update this user's schedule."""


def _task_name(config):
    identity = os.environ.get("USERDOMAIN", "").casefold() + "\\" + os.environ.get("USERNAME", "").casefold()
    key = identity + "\0" + os.path.normcase(str(Path(config).resolve()))
    return "Music-Sync-" + hashlib.sha256(key.encode("utf-8")).hexdigest()[:24]


def _call(operation, config, **values):
    pythonw = Path(sys.executable).with_name("pythonw.exe").resolve()
    launcher = (ROOT / "Music-Sync.pyw").resolve()
    arguments = subprocess.list2cmdline([str(launcher), "--worker", "--config", str(Path(config).resolve())])
    payload = {"operation": operation, "name": _task_name(config), "pythonw": str(pythonw),
               "arguments": arguments, "root": str(ROOT), **values}
    encoded = base64.b64encode(json.dumps(payload, ensure_ascii=False).encode("utf-8")).decode("ascii")
    script = _PS.replace("__PAYLOAD__", encoded)
    command = base64.b64encode(script.encode("utf-16le")).decode("ascii")
    shell = shutil.which("powershell.exe") or "powershell.exe"
    try:
        result = subprocess.run([shell, "-NoLogo", "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden",
                                 "-EncodedCommand", command], check=True, capture_output=True, text=True,
                                encoding="utf-8", errors="replace", creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        return json.loads(result.stdout)
    except subprocess.CalledProcessError as error:
        try:
            detail = json.loads(error.stdout).get("error", "Task Scheduler returned an error.")
        except (TypeError, ValueError, AttributeError):
            detail = f"Task Scheduler failed (exit code {error.returncode})."
        raise ScheduleError(f"Could not update the Windows schedule: {detail}") from error
    except OSError as error:
        detail = str(error)
        raise ScheduleError(f"Could not update the Windows schedule: {detail}") from error
    except ValueError as error:
        detail = "Task Scheduler returned invalid data."
        raise ScheduleError(f"Could not update the Windows schedule: {detail.strip()}") from error


def get_schedule(config: Path) -> dict:
    result = _call("get", config)
    return {"enabled": bool(result["enabled"]), "hours": int(result["hours"]),
            "start": result["start"], "next_run": result["next_run"]}


def save_schedule(config, hours: int, start: str):
    if isinstance(hours, bool) or not isinstance(hours, int) or not 1 <= hours <= MAX_HOURS:
        raise ValueError(f"hours must be a whole number between 1 and {MAX_HOURS}")
    try:
        parsed = datetime.strptime(start, "%H:%M")
    except (TypeError, ValueError) as error:
        raise ValueError("start must use HH:MM (24-hour local time)") from error
    if parsed.strftime("%H:%M") != start:
        raise ValueError("start must use HH:MM (24-hour local time)")
    _call("save", config, hours=hours, start=start)


def disable_schedule(config):
    _call("disable", config)
