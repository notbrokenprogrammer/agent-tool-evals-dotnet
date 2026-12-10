import json
from pathlib import Path
import unittest
from read_trace import known_sum, summarize_trace


class TraceTests(unittest.TestCase):
    def test_verified_run(self):
        fixture = Path(__file__).resolve().parents[1] / "results" / "project-run.trace.json"
        s = summarize_trace(json.loads(fixture.read_text()))
        self.assertEqual((s["modelResponses"], s["inputTokens"], s["outputTokens"]), (5, 3379, 147))
        self.assertEqual(set(s["toolCalls"]), {"GetObject","QueryProtocols","GetFragment","CreateProposal"})
        self.assertIsNone(s["estimatedUsd"])

    def test_incomplete_usage_is_unknown(self):
        self.assertIsNone(known_sum([{"count": 12}, {}], "count"))
        self.assertEqual(known_sum([{"count": 0}, {"count": 0}], "count"), 0)
        self.assertIsNone(known_sum([], "count"))
