import unittest
from run import summarize


class SummaryTests(unittest.TestCase):
    def test_incorrect_answers_count_as_completed_and_timeouts_do_not(self):
        def trial(ok, ms):
            return {"passed": ok, "first": {"elapsedMs": ms}, "followup": {"elapsedMs": ms // 2}}
        result = summarize([trial(True, 40), trial(False, 20), {"runtimeError": "timeout"}])
        self.assertEqual(result, {"attempted": 3, "passed": 1, "incorrect": 1, "runtimeErrors": 1,
                                  "medianFirstMs": 30, "medianFollowupMs": 15})

    def test_all_infrastructure_errors_have_unknown_latency(self):
        result = summarize([{"runtimeError": "timeout"}])
        self.assertIsNone(result["medianFirstMs"])
        self.assertIsNone(result["medianFollowupMs"])
        self.assertEqual(result["passed"], 0)


if __name__ == "__main__":
    unittest.main()
