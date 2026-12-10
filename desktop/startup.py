"""Opt-in launch of the Music-Sync tray UI at this user's next sign-in."""
import base64
import ctypes
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import uuid

ROOT = Path(__file__).resolve().parent.parent

_PS = r'''
$ErrorActionPreference = 'Stop'
$p = ConvertFrom-Json ([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('__PAYLOAD__')))
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($p.link)
$shortcut.TargetPath = $p.pythonw
$shortcut.Arguments = $p.arguments
$shortcut.WorkingDirectory = $p.root
$shortcut.Description = 'Start Music-Sync in the system tray.'
$shortcut.Save()
'''


class StartupError(RuntimeError):
    """The per-user Startup shortcut could not be updated."""


def _startup_folder():
    if os.name != "nt":
        raise StartupError("The current user's Windows Startup folder is unavailable.")

    class GUID(ctypes.Structure):
        _fields_ = [("Data1", ctypes.c_uint32), ("Data2", ctypes.c_uint16), ("Data3", ctypes.c_uint16),
                    ("Data4", ctypes.c_ubyte * 8)]

    folder_id = GUID.from_buffer_copy(uuid.UUID("B97D20BB-F46A-4C97-BA10-5E3608430854").bytes_le)
    path = ctypes.c_wchar_p()
    result = ctypes.WinDLL("shell32").SHGetKnownFolderPath(ctypes.byref(folder_id), 0, None, ctypes.byref(path))
    if result:
        raise StartupError(f"Could not locate the current user's Startup folder (HRESULT {result:#x}).")
    try:
        return Path(path.value)
    finally:
        ctypes.WinDLL("ole32").CoTaskMemFree(ctypes.cast(path, ctypes.c_void_p))


def _shortcut(config):
    startup = _startup_folder()
    key = os.path.normcase(str(Path(config).resolve()))
    digest = hashlib.sha256(key.encode("utf-8")).hexdigest()[:20]
    return startup / f"Music-Sync-{digest}.lnk"


def enabled(config) -> bool:
    return _shortcut(config).is_file()


def set_enabled(config, value: bool):
    if not isinstance(value, bool):
        raise ValueError("enabled must be true or false")
    link = _shortcut(config)
    if not value:
        link.unlink(missing_ok=True)
        return
    pythonw = Path(sys.executable).with_name("pythonw.exe").resolve()
    arguments = subprocess.list2cmdline([str((ROOT / "Music-Sync.pyw").resolve()),
                                         "--tray", "--config", str(Path(config).resolve())])
    payload = {"link": str(link), "pythonw": str(pythonw), "arguments": arguments, "root": str(ROOT)}
    encoded = base64.b64encode(json.dumps(payload, ensure_ascii=False).encode("utf-8")).decode("ascii")
    command = base64.b64encode(_PS.replace("__PAYLOAD__", encoded).encode("utf-16le")).decode("ascii")
    powershell = shutil.which("powershell.exe") or "powershell.exe"
    try:
        link.parent.mkdir(parents=True, exist_ok=True)
        subprocess.run([powershell, "-NoLogo", "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden",
                        "-EncodedCommand", command], check=True, capture_output=True, text=True,
                       encoding="utf-8", errors="replace", creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    except (OSError, subprocess.CalledProcessError) as error:
        raise StartupError("Could not create the Music-Sync sign-in shortcut.") from error
