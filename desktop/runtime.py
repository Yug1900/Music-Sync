"""Launch the existing engine and publish its desktop status per configuration."""
import errno
import hashlib
import json
import msvcrt
import os
from pathlib import Path
import shutil
import subprocess
import sys
import time
from datetime import datetime

from .startup import enabled as tray_start_enabled, set_enabled as set_tray_start

ROOT = Path(__file__).resolve().parent.parent
LAUNCHER = ROOT / "Music-Sync.pyw"
RESULTS = {"Success", "Needs attention", "Failed", "Busy"}


def _paths(config):
    key = os.path.normcase(str(config.resolve())).encode("utf-8")
    directory = Path(os.environ["LOCALAPPDATA"]) / "Music-Sync" / "desktop" / hashlib.sha256(key).hexdigest()
    return directory / "run.lock", directory / "status.json"


def _lock(path):
    path.parent.mkdir(parents=True, exist_ok=True)
    handle = path.open("a+b")
    handle.seek(0)
    try:
        msvcrt.locking(handle.fileno(), msvcrt.LK_NBLCK, 1)
    except OSError as error:
        handle.close()
        if error.errno in (errno.EACCES, errno.EDEADLK):
            return None
        raise
    return handle


def acquire_window(config, start_in_tray):
    lock, _ = _paths(config)
    handle = _lock(lock.with_name("window.lock"))
    if handle is None and not start_in_tray:
        lock.with_name("show.request").touch()
    return handle


def window_requested(config):
    lock, _ = _paths(config)
    try:
        lock.with_name("show.request").unlink()
    except FileNotFoundError:
        return False
    return True


def _load(path):
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
        return data if isinstance(data, dict) else {}
    except (FileNotFoundError, ValueError):
        return {}


def _save(path, data):
    temp = path.with_suffix(".tmp")
    temp.write_text(json.dumps(data), encoding="utf-8")
    # Windows may deny replacement briefly while the UI is reading the file.
    for attempt in range(5):
        try:
            temp.replace(path)
            return
        except PermissionError:
            if attempt == 4:
                raise
            time.sleep(0.03)


def read_status(config):
    lock, path = _paths(config)
    state = {"running": False, "stage": "", "result": "", "detail": "", "finished": ""}
    state.update(_load(path))
    if state["running"]:
        handle = _lock(lock)
        if handle is not None:
            with handle:
                # The worker may have published its final result between our read and lock.
                state.update(_load(path))
                if state["running"]:
                    state.update(running=False, stage="", current=None, total=None, unit="", result="Needs attention", finished="",
                                 detail="The worker stopped before reporting a result. Run sync again to reconcile.")
                    _save(path, state)
    return state


def _shell(config, command, *options):
    pwsh = shutil.which("pwsh.exe")
    if not pwsh:
        raise FileNotFoundError("PowerShell 7 (pwsh.exe) is required. Install it or add it to PATH.")
    return [pwsh, "-NoLogo", "-NoProfile", *options, "-File", str(ROOT / "Music-Sync.ps1"),
            command, "-ConfigPath", str(config)]


def open_setup(config):
    subprocess.Popen(_shell(config, "Menu"), cwd=ROOT, creationflags=subprocess.CREATE_NEW_CONSOLE)


def open_settings(config):
    command = "EditConfig" if config.is_file() else "Configure"
    subprocess.Popen(_shell(config, command), cwd=ROOT, creationflags=subprocess.CREATE_NEW_CONSOLE)


def start_sync(config):
    pythonw = Path(sys.executable).with_name("pythonw.exe")
    subprocess.Popen([str(pythonw), str(LAUNCHER), "--worker", "--config", str(config)],
                     creationflags=subprocess.CREATE_NO_WINDOW, cwd=ROOT,
                     stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


def run_worker(config):
    lock, path = _paths(config)
    handle = _lock(lock)
    if handle is None:
        return 0  # Another desktop or scheduled worker is already reporting this run.
    with handle:
        state = _load(path)
        state.update(running=True, stage="Starting sync", current=None, total=None, unit="")
        _save(path, state)
        result, detail = "Failed", "The sync engine stopped without a result. Open Setup and review for diagnostics."
        try:
            args = _shell(config, "Sync", "-NonInteractive") + ["-Unattended"]
            with subprocess.Popen(args, cwd=ROOT, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                                  stderr=subprocess.STDOUT, encoding="utf-8", errors="replace",
                                  creationflags=subprocess.CREATE_NO_WINDOW) as process:
                for line in process.stdout:
                    if not line.startswith("MUSIC_SYNC_EVENT "):
                        continue
                    event = json.loads(line.removeprefix("MUSIC_SYNC_EVENT "))
                    if event.get("stage"):
                        state.update(stage=event["stage"], current=event.get("current"),
                                     total=event.get("total"), unit=event.get("unit", ""))
                        _save(path, state)
                    if event.get("result") in RESULTS:
                        result, detail = event["result"], event.get("detail", "")
                if process.wait() and result != "Failed":
                    result, detail = "Failed", "Sync exited with an error. Check the saved report."
        except (OSError, ValueError) as error:
            result, detail = "Failed", str(error)
        state.update(running=False, stage="", current=None, total=None, unit="", result=result, detail=detail,
                     finished=datetime.now().astimezone().isoformat(timespec="seconds"))
        _save(path, state)
        return int(result == "Failed")
