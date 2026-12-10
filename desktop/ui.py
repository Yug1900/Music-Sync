"""Daily-use window for the existing Music-Sync workflow."""
import json
import queue
import threading
from datetime import datetime
import tkinter as tk
from tkinter import messagebox, ttk

from . import runtime, schedule


class Window:
    def __init__(self, config, start_in_tray=False):
        self.config = config
        self.root = tk.Tk()
        self.root.title("Music-Sync")
        self.root.geometry("680x630")
        self.root.minsize(620, 600)
        self.events = queue.Queue()
        self.tray = None
        self.tray_color = "#4fc3a1"
        self.tray_title = "Music-Sync"
        self.busy = False
        self.config_ready = False
        self.schedule_loaded = False
        self.schedule_busy = False
        self.schedule_timer = None
        self.next_run = ""
        self.playlist = tk.StringVar()
        self.stage = tk.StringVar(value="Checking status…")
        self.outcome = tk.StringVar(value="No sync recorded yet.")
        self.schedule_text = tk.StringVar(value="Checking schedule…")
        self.hours = tk.StringVar(value="24")
        self.start = tk.StringVar(value="09:00")
        self.progress_text = tk.StringVar()
        self.start_in_tray = tk.BooleanVar(value=False)
        self._build()
        self._start_tray()
        try:
            self.start_in_tray.set(runtime.tray_start_enabled(config))
        except (OSError, ValueError, RuntimeError):
            pass
        if start_in_tray and self.tray:
            self.root.withdraw()
        self.root.protocol("WM_DELETE_WINDOW", self._close)
        self._refresh()
        self._load_schedule()
        self.root.after(200, self._drain)

    def _build(self):
        self.root.configure(bg="#edf1f0")
        style = ttk.Style(self.root)
        if "clam" in style.theme_names():
            style.theme_use("clam")
        style.configure("TButton", font=("Segoe UI", 10), padding=(12, 7))
        style.configure("Accent.TButton", background="#54cba8", foreground="#102c30", font=("Segoe UI", 10, "bold"))
        style.map("Accent.TButton", background=[("disabled", "#c5d1cd"), ("active", "#71d8b8")])
        style.configure("Mint.Horizontal.TProgressbar", troughcolor="#344b59", background="#66d6b2", borderwidth=0, thickness=7)
        frame = tk.Frame(self.root, bg="#edf1f0", padx=28, pady=22)
        frame.pack(fill="both", expand=True)
        header = tk.Frame(frame, bg="#edf1f0")
        header.pack(fill="x", pady=(0, 16))
        tk.Label(header, text="Music-Sync", bg="#edf1f0", fg="#142e3a", font=("Segoe UI", 21, "bold")).pack(side="left")
        self.settings_button = ttk.Button(header, text="Settings", command=self._settings)
        self.settings_button.pack(side="right")
        status = tk.Frame(frame, bg="#17313f", padx=22, pady=18)
        status.pack(fill="x")
        tk.Label(status, textvariable=self.playlist, bg="#17313f", fg="#d9f5e9", font=("Segoe UI", 11, "bold"), anchor="w", wraplength=560, justify="left").pack(fill="x")
        tk.Label(status, textvariable=self.stage, bg="#17313f", fg="#ffffff", font=("Segoe UI", 19, "bold"), anchor="w", wraplength=560, justify="left").pack(fill="x", pady=(8, 2))
        tk.Label(status, textvariable=self.progress_text, bg="#17313f", fg="#c8e1dd", font=("Segoe UI", 10), anchor="w").pack(fill="x")
        self.progress_bar = ttk.Progressbar(status, style="Mint.Horizontal.TProgressbar", maximum=100, mode="determinate")
        self.progress_bar.pack(fill="x", pady=(10, 0))
        actions = tk.Frame(frame, bg="#edf1f0")
        actions.pack(fill="x", pady=(16, 14))
        self.sync_button = ttk.Button(actions, text="Sync now", style="Accent.TButton", command=self._sync)
        self.sync_button.pack(side="left")
        self.review_button = ttk.Button(actions, text="Guided review", command=self._setup)
        self.review_button.pack(side="left", padx=8)
        tk.Label(frame, text="LAST SYNC", bg="#edf1f0", fg="#4b656a", font=("Segoe UI", 9, "bold"), anchor="w").pack(fill="x")
        tk.Label(frame, textvariable=self.outcome, bg="#edf1f0", fg="#193440", font=("Segoe UI", 10), wraplength=600, anchor="w", justify="left").pack(fill="x", pady=(2, 14))
        tk.Frame(frame, bg="#cad8d5", height=1).pack(fill="x")
        tk.Label(frame, text="Automatic sync", bg="#edf1f0", fg="#142e3a", font=("Segoe UI", 13, "bold"), anchor="w").pack(fill="x", pady=(12, 0))
        tk.Label(frame, textvariable=self.schedule_text, bg="#edf1f0", fg="#38585d", font=("Segoe UI", 10), anchor="w").pack(fill="x", pady=(2, 8))
        row = tk.Frame(frame, bg="#edf1f0")
        row.pack(fill="x")
        tk.Label(row, text="Every", bg="#edf1f0", fg="#193440", font=("Segoe UI", 10)).pack(side="left")
        ttk.Entry(row, textvariable=self.hours, width=5).pack(side="left", padx=5)
        tk.Label(row, text="hours, starting at", bg="#edf1f0", fg="#193440", font=("Segoe UI", 10)).pack(side="left")
        ttk.Entry(row, textvariable=self.start, width=7).pack(side="left", padx=5)
        tk.Label(row, text="(HH:MM)", bg="#edf1f0", fg="#38585d", font=("Segoe UI", 10)).pack(side="left")
        buttons = tk.Frame(frame, bg="#edf1f0")
        buttons.pack(fill="x", pady=(9, 0))
        self.save_button = ttk.Button(buttons, text="Save schedule", command=self._save_schedule)
        self.save_button.pack(side="left")
        self.pause_button = ttk.Button(buttons, text="Pause schedule", command=self._pause_schedule)
        self.pause_button.pack(side="left", padx=8)
        tk.Checkbutton(frame, text="Start in tray at sign-in", variable=self.start_in_tray, command=self._set_start_in_tray, bg="#edf1f0", fg="#193440", activebackground="#edf1f0", selectcolor="#ffffff", font=("Segoe UI", 10)).pack(anchor="w", pady=(8, 0))
        self.tray_hint = tk.StringVar()
        tk.Label(frame, textvariable=self.tray_hint, bg="#edf1f0", fg="#38585d", font=("Segoe UI", 9), anchor="w", wraplength=600).pack(fill="x")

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
                pystray.MenuItem(lambda item: "Next sync: " + self.next_run, None, enabled=False, visible=lambda item: not self.busy and bool(self.next_run)),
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
        if runtime.window_requested(self.config):
            self._show()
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
            if self.busy:
                heading = status.get("stage") or "Starting…"
            elif not self.config_ready:
                heading = "Configuration needed"
            elif status.get("result") in ("Failed", "Needs attention"):
                heading = "Review needed"
            else:
                heading = "Ready to sync"
            self.stage.set(heading)
            current, total, unit = status.get("current"), status.get("total"), status.get("unit", "")
            valid = self.busy and isinstance(current, int) and isinstance(total, int) and total >= 0 and 0 <= current <= total
            self.progress_text.set(f"{current} of {total} {unit}".strip() if valid else "")
            if valid:
                self.progress_bar.pack(fill="x", pady=(10, 0))
                self.progress_bar.configure(value=100 * current / total if total else 0)
            else:
                self.progress_bar.pack_forget()
            if status.get("result") in ("Failed", "Needs attention") or not self.config_ready:
                self.review_button.pack(side="left", padx=8)
                self.review_button.configure(text="Guided review" if self.config_ready else "Set up")
            else:
                self.review_button.pack_forget()
            if self.tray:
                title = "Music-Sync — " + ((status.get("stage") or "Starting") + (f" · {current}/{total} {unit}" if valid else "") if self.busy else ("Next sync: " + self.next_run if self.next_run else "Ready"))
                color = "#f5bd5b" if self.busy else "#e77c72" if status.get("result") in ("Failed", "Needs attention") else "#4fc3a1"
                title = title[:127]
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
            self.outcome.set(" · ".join(x for x in (result, detail, finished) if x) if result or detail or finished else "No sync recorded yet.")
        except (OSError, ValueError):
            self.stage.set("Status unavailable")
        self.sync_button.configure(state="disabled" if self.busy or not self.config_ready else "normal")
        self.root.after(400 if self.busy else 2000, self._refresh)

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
            if self.config_ready:
                runtime.open_setup(self.config)
            else:
                runtime.open_settings(self.config)
        except OSError as exc:
            messagebox.showerror("Unable to open setup", str(exc), parent=self.root)

    def _settings(self):
        try:
            runtime.open_settings(self.config)
        except OSError as exc:
            messagebox.showerror("Unable to open settings", str(exc), parent=self.root)

    def _set_start_in_tray(self):
        try:
            runtime.set_tray_start(self.config, self.start_in_tray.get())
        except (OSError, ValueError, RuntimeError) as exc:
            self.start_in_tray.set(not self.start_in_tray.get())
            messagebox.showerror("Unable to update sign-in", str(exc), parent=self.root)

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
                        self.next_run = ""
                        if self.tray:
                            self.tray.update_menu()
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
                        next_value = value.get("next_run") or ""
                        self.next_run = ""
                        delay = 900000
                        if enabled and next_value:
                            try:
                                next_time = datetime.fromisoformat(next_value).astimezone()
                                self.next_run = next_time.strftime("%b %d, %Y %I:%M %p")
                                seconds = (next_time - datetime.now().astimezone()).total_seconds()
                                delay = max(10000, min(900000, int((seconds + 5) * 1000)))
                            except ValueError:
                                self.next_run = next_value
                        self.schedule_text.set("Next sync: " + (self.next_run or "Pending") if enabled else "Schedule paused")
                        if self.tray:
                            self.tray.update_menu()
                        if enabled:
                            self.schedule_timer = self.root.after(delay, self._load_schedule)
        except queue.Empty:
            pass
        self.root.after(200, self._drain)


def run(config, start_in_tray=False):
    Window(config, start_in_tray=start_in_tray).root.mainloop()
