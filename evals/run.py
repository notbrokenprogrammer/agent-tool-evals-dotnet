"""Measure real MAF sessions. Keep infrastructure failures distinct from incorrect answers."""
import argparse
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import statistics
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
PROJECT = ROOT / "src" / "MafSession"


def summarize(trials):
    finished = [trial for trial in trials if "first" in trial]
    passed = sum(trial["passed"] for trial in finished)
    return {
        "attempted": len(trials),
        "passed": passed,
        "incorrect": len(finished) - passed,
        "runtimeErrors": len(trials) - len(finished),
        "medianFirstMs": statistics.median(trial["first"]["elapsedMs"] for trial in finished) if finished else None,
        "medianFollowupMs": statistics.median(trial["followup"]["elapsedMs"] for trial in finished) if finished else None,
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runs", type=int, default=3)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    if args.runs < 1:
        parser.error("--runs must be a positive integer")
    subprocess.run(["dotnet", "build", str(PROJECT), "-c", "Release", "--no-restore"], check=True, stdout=sys.stderr)
    trials = []
    for _ in range(args.runs):
        try:
            proc = subprocess.run(["dotnet", "run", "--project", str(PROJECT), "-c", "Release", "--no-build"],
                                  capture_output=True, text=True, timeout=140)
            trial = json.loads(proc.stdout)
            if not isinstance(trial.get("passed"), bool) or proc.returncode != (0 if trial["passed"] else 1):
                raise ValueError("unexpected trial exit status")
        except subprocess.TimeoutExpired:
            trial = {"runtimeError": "timeout"}
        except (ValueError, AttributeError):
            trial = {"runtimeError": "no valid trial record", "exitCode": proc.returncode}
        trials.append(trial)
    provider = os.getenv("LIVE_PROVIDER", "local")
    model = os.getenv("LIVE_MODEL", "qwen3:4b-instruct-2507-q4_K_M" if provider == "local" else "gpt-oss:120b")
    report = {"timestampUtc": datetime.now(timezone.utc).isoformat(), "provider": provider, "model": model,
              "summary": summarize(trials), "trials": trials}
    body = json.dumps(report, ensure_ascii=False, indent=2) + "\n"
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(body, encoding="utf-8")
    sys.stdout.write(body)
    return 0 if report["summary"]["passed"] == len(trials) else 1


if __name__ == "__main__":
    sys.exit(main())
