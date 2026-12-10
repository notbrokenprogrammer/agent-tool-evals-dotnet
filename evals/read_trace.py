"""Summarize a captured agent run using only journal events. No model or credentials required."""
import argparse
import json
from pathlib import Path


def known_sum(responses, field):
    values = [r.get(field) for r in responses]
    return sum(values) if values and all(v is not None for v in values) else None


def summarize_trace(trace):
    responses = [e["details"] for e in trace["sequence"] if e["event"] == "ModelResponded"]
    tools = [e["details"]["name"] for e in trace["sequence"] if e["event"] == "ToolCalled"]
    return {
        "model": trace["run"]["model"],
        "status": trace["run"]["status"],
        "wallTimeMs": trace["run"]["elapsedMs"],
        "modelResponses": len(responses),
        "toolCalls": tools,
        "inputTokens": known_sum(responses, "inputTokens"),
        "outputTokens": known_sum(responses, "outputTokens"),
        "estimatedUsd": known_sum(responses, "estimatedUsd"),
    }


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("trace", type=Path)
    args = parser.parse_args()
    print(json.dumps(summarize_trace(json.loads(args.trace.read_text())), ensure_ascii=False, indent=2))
