"""Thin launcher around the unmodified OurNotes-Auto parser/planner/executor.

The desktop UI owns song selection only.  Once started, this worker uses the
reference project's complete live-score model, first-note synchronizer,
gesture planner and absolute-clock executor as one coherent playback chain.
"""

from __future__ import annotations

import argparse
import importlib.util
import json
import logging
import sys
import traceback
from pathlib import Path

sys.dont_write_bytecode = True


def arguments() -> argparse.Namespace:
    parser = argparse.ArgumentParser()
    parser.add_argument("--chart", required=True)
    parser.add_argument("--music-id", required=True, type=int)
    parser.add_argument("--difficulty", required=True)
    parser.add_argument("--title", default="")
    parser.add_argument("--mumu-path", required=True)
    parser.add_argument("--instance", required=True, type=int)
    parser.add_argument("--adb-path", required=True)
    parser.add_argument("--adb-serial", required=True)
    parser.add_argument("--offset-ms", default=0.0, type=float)
    parser.add_argument("--jitter-ms", default=0.0, type=float)
    parser.add_argument("--position-jitter", default=0.0, type=float)
    parser.add_argument("--great-ratio", default=0.0, type=float)
    parser.add_argument("--tap-hold-ms", default=35.0, type=float)
    parser.add_argument("--flick-duration-ms", default=30.0, type=float)
    parser.add_argument("--tau-s", default=1.35, type=float)
    parser.add_argument("--plan-only", action="store_true")
    return parser.parse_args()


def main() -> int:
    args = arguments()
    root = Path(__file__).resolve().parent
    sys.path.insert(0, str(root))

    from ournotes_auto.charts.parser import parse_live_score
    from ournotes_auto.config import Config
    from ournotes_auto.context import open_device
    from ournotes_auto.geometry import Geometry
    from ournotes_auto.planner import Planner
    from ournotes_auto.player.session import PlaySession

    logging.basicConfig(
        level=logging.DEBUG,
        format="%(asctime)s %(levelname)s %(message)s",
        datefmt="%H:%M:%S",
        stream=sys.stdout,
        force=True,
    )

    chart_path = Path(args.chart).resolve()
    data = json.loads(chart_path.read_text(encoding="utf-8"))
    chart = parse_live_score(data, args.music_id, args.difficulty, args.title)

    cfg = Config()
    cfg.device.mumu_path = str(Path(args.mumu_path).resolve())
    cfg.device.instance = args.instance
    cfg.device.adb_path = str(Path(args.adb_path).resolve())
    cfg.device.adb_serial = args.adb_serial
    cfg.device.touch = "minitouch" if importlib.util.find_spec("MaaAgentBinary") is not None else "mumu"
    cfg.play.offset_ms = args.offset_ms
    cfg.play.guard_lost_s = 0.0
    cfg.play.guard_life_zero_s = 0.0
    cfg.play.touch.jitter_ms = max(0.0, min(args.jitter_ms, 12.0))
    cfg.play.touch.position_jitter = max(0.0, min(args.position_jitter, 0.25))
    cfg.play.touch.great_ratio = max(0.0, min(args.great_ratio, 0.05))
    cfg.play.touch.tap_hold_ms = max(1.0, min(args.tap_hold_ms, 100.0))
    cfg.play.touch.flick_duration_ms = max(10.0, min(args.flick_duration_ms, 100.0))
    # The user's in-game speed has repeatedly measured near 1.35 s.  The
    # reference fitter still estimates tau from frames; this is only its prior.
    cfg.play.sync.tau_s = args.tau_s
    # 1920x1080 yields more edge samples than the reference 1280x720 setup.
    # Keep the same fit, but accept dense/low-sigma fits up to 12 ms RMS.
    cfg.play.sync.max_rms_ms = 12.0

    if args.plan_only:
        plan = Planner(Geometry(1920, 1080, cfg.geometry), cfg.play.touch).plan(chart)
        print(
            f"REFERENCE_PLAN gestures={len(plan.gestures)} events={len(plan.events)} "
            f"dropped={len(plan.dropped)} first_ms={plan.first_ms:.3f} last_ms={plan.last_ms:.3f}",
            flush=True,
        )
        return 0 if not plan.dropped else 3

    print(
        f"REFERENCE_CHART key={chart.key} point_notes={len(chart.notes)} "
        f"slides={len(chart.slides)} judged={chart.parsed_judged}/{chart.judged_count}",
        flush=True,
    )
    with open_device(cfg) as (source, touch):
        if source.size != (1920, 1080):
            raise RuntimeError(f"MuMu 当前为 {source.size[0]}x{source.size[1]}，需保持 1920x1080")
        session = PlaySession(cfg, source, touch)
        plan, _ = session.prepare(chart)
        print(
            f"REFERENCE_READY size={source.size[0]}x{source.size[1]} "
            f"gestures={len(plan.gestures)} events={len(plan.events)} dropped={len(plan.dropped)}",
            flush=True,
        )
        outcome = session.play(chart)
        print(
            f"REFERENCE_DONE sent={outcome.stats.sent} batches={outcome.stats.batches} "
            f"mean_late_ms={outcome.stats.mean_late_ms:.3f} max_late_ms={outcome.stats.max_late_ms:.3f} "
            f"skipped_moves={outcome.stats.skipped_moves}",
            flush=True,
        )
    return 0


if __name__ == "__main__":
    try:
        code = main()
    except KeyboardInterrupt:
        code = 130
    except Exception:
        traceback.print_exc()
        code = 1
    raise SystemExit(code)
