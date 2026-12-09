"""Daily-use window for the existing Music-Sync workflow."""
import json
import queue
import threading
from datetime import datetime
import tkinter as tk
from tkinter import messagebox, ttk

from . import runtime, schedule


class Window:
    def __init__(self, config):
        self.config = config
        self.root = tk.Tk()
        self.root.title("Music-Sync")
        self.root.geometry("620x480")
        self.root.minsize(560, 460)
        self.events = queue.Queue()
        self.tray = None
        self.tray_color = "#4fc3a1"
        self.tray_title = "Music-Sync"
        self.busy = False
        self.config_ready = False
        self.schedule_loaded = False
        self.schedule_busy = False
        self.schedule_timer = None
        self.playlist = tk.StringVar()
        self.stage = tk.StringVar(value="Checking status…")
        self.outcome = tk.StringVar(value="No sync recorded yet.")
        self.schedule_text = tk.StringVar(value="Checking schedule…")
        self.hours = tk.StringVar(value="24")
        self.start = tk.StringVar(value="09:00")
        self._build()
        self._start_tray()
        self.root.protocol("WM_DELETE_WINDOW", self._close)
        self._refresh()
        self._load_schedule()
        self.root.after(200, self._drain)

    def _build(self):
        style = ttk.Style(self.root)
        if "vista" in style.theme_names():
            style.theme_use("vista")
        style.configure("Title.TLabel", font=("Segoe UI", 20, "bold"))
        style.configure("Heading.TLabel", font=("Segoe UI", 11, "bold"))
        style.configure("Body.TLabel", font=("Segoe UI", 10))
        frame = ttk.Frame(self.root, padding=24)
        frame.pack(fill="both", expand=True)
        ttk.Label(frame, text="Music-Sync", style="Title.TLabel").pack(anchor="w")
        ttk.Frame(frame, height=18).pack()
        status = ttk.LabelFrame(frame, text="Sync status", padding=14)
        status.pack(fill="x")
        ttk.Label(status, textvariable=self.playlist, style="Heading.TLabel", wraplength=500).pack(anchor="w")
        ttk.Label(status, textvariable=self.stage, style="Body.TLabel", wraplength=500).pack(anchor="w", pady=(8, 0))
        ttk.Label(status, textvariable=self.outcome, style="Body.TLabel", wraplength=500).pack(anchor="w", pady=(5, 0))
        actions = ttk.Frame(frame)
        actions.pack(fill="x", pady=14)
        self.sync_button = ttk.Button(actions, text="Sync now", command=self._sync)
        self.sync_button.pack(side="left")
        ttk.Button(actions, text="Setup and review…", command=self._setup).pack(side="left", padx=8)
        sched = ttk.LabelFrame(frame, text="Automatic sync", padding=14)
        sched.pack(fill="x")
        ttk.Label(sched, textvariable=self.schedule_text, wraplength=500).pack(anchor="w", pady=(0, 10))
        row = ttk.Frame(sched)
        row.pack(fill="x")
        ttk.Label(row, text="Every").pack(side="left")
        ttk.Entry(row, textvariable=self.hours, width=5).pack(side="left", padx=5)
        ttk.Label(row, text="hours, starting at").pack(side="left")
        ttk.Entry(row, textvariable=self.start, width=7).pack(side="left", padx=5)
        ttk.Label(row, text="(HH:MM)").pack(side="left")
        buttons = ttk.Frame(sched)
        buttons.pack(anchor="w", pady=(10, 0))
        self.save_button = ttk.Button(buttons, text="Save schedule", command=self._save_schedule)
        self.save_button.pack(side="left")
        self.pause_button = ttk.Button(buttons, text="Pause schedule", command=self._pause_schedule)
        self.pause_button.pack(side="left", padx=8)
        self.tray_hint = tk.StringVar()
        ttk.Label(frame, textvariable=self.tray_hint, wraplength=500).pack(anchor="w", pady=(16, 0))

    def _tray_image(self, color):
        from PIL import Image, ImageDraw
        image = Image.new("RGBA", (64, 64), "#183153")
        draw = ImageDraw.Draw(image)
        draw.ellipse((10, 10, 54, 54), fill=color)
        draw.ellipse((20, 37, 30, 45), fill="#183153")
        draw.rectangle((27, 19, 30, 41), fill="#183153")
        draw.polygon(((30, 19), (43, 16), (43, 22), (30, 25)), fill="#183153")
        return image

    def _start_tray(self):
        try:
            import pystray
            image = self._tray_image("#4fc3a1")
            menu = pystray.Menu(
                pystray.MenuItem("Open", lambda: self.events.put(("open", None)), default=True),
                pystray.MenuItem("Sync now", lambda: self.events.put(("sync", None))),
                pystray.MenuItem("Quit", lambda: self.events.put(("quit", None))),
            )
            self.tray = pystray.Icon("Music-Sync", image, "Music-Sync", menu)
            self.tray.run_detached()
            self.tray_hint.set("Close this window to keep Music-Sync in the notification area.")
        except Exception:
            self.tray = None
            self.tray_hint.set("Notification area unavailable. Closing this window quits Music-Sync.")

    def _refresh(self):
        try:
            data = json.loads(self.config.read_text(encoding="utf-8-sig"))
            name = data.get("PlaylistName", "") if isinstance(data, dict) else ""
            self.config_ready = isinstance(name, str) and bool(name.strip())
            self.playlist.set("Playlist: " + name if self.config_ready else "Playlist not configured — open setup to get started.")
        except FileNotFoundError:
            self.config_ready = False
            self.playlist.set("Configuration not found — open setup to get started.")
        except (OSError, ValueError, AttributeError):
            self.config_ready = False
            self.playlist.set("Configuration could not be read — open setup to review it.")
        try:
            status = runtime.read_status(self.config)
            self.busy = bool(status.get("running"))
            self.stage.set(("Running: " if self.busy else "Status: ") + (status.get("stage") or ("Starting…" if self.busy else status.get("result") or "Ready")))
            if self.tray:
                title = "Music-Sync — " + (status.get("stage") or status.get("result") or "Ready")
                color = "#f5bd5b" if self.busy else "#e77c72" if status.get("result") in ("Failed", "Needs attention") else "#4fc3a1"
                if title != self.tray_title:
                    self.tray.title = self.tray_title = title
                if color != self.tray_color:
                    self.tray.icon = self._tray_image(color)
                    self.tray_color = color
            result = status.get("result", "")
            detail = status.get("detail", "")
            finished = status.get("finished", "")
            if finished:
                try:
                    finished = datetime.fromisoformat(finished).astimezone().strftime("%b %d, %Y %I:%M %p")
                except ValueError:
                    pass
            self.outcome.set("Last sync: " + " · ".join(x for x in (result, detail, finished) if x) if result or detail or finished else "No sync recorded yet.")
        except (OSError, ValueError):
            self.stage.set("Status unavailable")
        self.sync_button.configure(state="disabled" if self.busy or not self.config_ready else "normal")
        self.root.after(2000, self._refresh)

    def _sync(self):
        if self.busy or not self.config_ready:
            return
        try:
            runtime.start_sync(self.config)
            self.busy = True
            self.sync_button.configure(state="disabled")
            self.stage.set("Running: Starting…")
        except OSError as exc:
            messagebox.showerror("Unable to start sync", str(exc), parent=self.root)

    def _setup(self):
        try:
            runtime.open_setup(self.config)
        except OSError as exc:
            messagebox.showerror("Unable to open setup", str(exc), parent=self.root)

    def _task(self, operation, show_error=True):
        if self.schedule_busy:
            return
        if self.schedule_timer is not None:
            self.root.after_cancel(self.schedule_timer)
            self.schedule_timer = None
        self.schedule_busy = True
        self.save_button.configure(state="disabled")
        self.pause_button.configure(state="disabled")
        def work():
            try:
                operation()
                self.events.put(("schedule", schedule.get_schedule(self.config)))
            except (OSError, ValueError, RuntimeError) as exc:
                self.events.put(("schedule_error", (str(exc), show_error)))
        threading.Thread(target=work, daemon=True).start()

    def _load_schedule(self):
        self.schedule_timer = None
        self._task(lambda: None, show_error=False)

    def _save_schedule(self):
        try:
            hours = int(self.hours.get())
            start = self.start.get().strip()
            if hours < 1:
                raise ValueError("Hours must be a positive whole number.")
        except ValueError as exc:
            messagebox.showerror("Invalid schedule", str(exc), parent=self.root)
            return
        self._task(lambda: schedule.save_schedule(self.config, hours, start))

    def _pause_schedule(self):
        self._task(lambda: schedule.disable_schedule(self.config))

    def _show(self):
        self.root.deiconify()
        self.root.lift()
        self.root.focus_force()
        self._task(lambda: None, show_error=False)

    def _close(self):
        if self.tray:
            self.root.withdraw()
        else:
            self._quit()

    def _quit(self):
        if self.tray:
            self.tray.stop()
        self.root.destroy()

    def _drain(self):
        try:
            while True:
                kind, value = self.events.get_nowait()
                if kind == "open":
                    self._show()
                elif kind == "sync":
                    self._sync()
                elif kind == "quit":
                    self._quit()
                    return
                elif kind in ("schedule", "schedule_error"):
                    self.schedule_busy = False
                    self.save_button.configure(state="normal")
                    self.pause_button.configure(state="disabled")
                    if kind == "schedule_error":
                        self.schedule_text.set("Schedule unavailable.")
                        if value[1]:
                            messagebox.showerror("Schedule", value[0], parent=self.root)
                    else:
                        if not self.schedule_loaded:
                            self.hours.set(str(value.get("hours") or 24))
                            self.start.set(value.get("start") or "09:00")
                            self.schedule_loaded = True
                        enabled = value.get("enabled")
                        self.pause_button.configure(state="normal" if enabled else "disabled")
                        self.schedule_text.set("Enabled · Next run: " + (value.get("next_run") or "Pending") if enabled else "Paused")
                        if enabled:
                            self.schedule_timer = self.root.after(900000, self._load_schedule)
        except queue.Empty:
            pass
        self.root.after(200, self._drain)


def run(config):
    Window(config).root.mainloop()
