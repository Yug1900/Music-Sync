"""Windows desktop launcher and independent scheduled worker."""
import argparse
import os
from pathlib import Path

from desktop import runtime


def main():
    parser = argparse.ArgumentParser(description="Music-Sync desktop")
    parser.add_argument("--config", type=Path, default=Path(os.environ["LOCALAPPDATA"]) / "Music-Sync" / "Music-Sync.Config.json")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--tray", action="store_true", help="start in the notification area")
    mode.add_argument("--worker", action="store_true", help="sync eligible tracks without opening a window")
    args = parser.parse_args()
    config = args.config.resolve()
    if args.worker:
        return runtime.run_worker(config)

    handle = runtime.acquire_window(config, args.tray)
    if handle is not None:
        with handle:
            from desktop import ui
            ui.run(config, start_in_tray=args.tray)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
