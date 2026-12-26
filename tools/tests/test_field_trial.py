import unittest

from tools.test_unity import verify_field


class FieldTrialTests(unittest.TestCase):
    def setUp(self):
        labels = {"ready": ["clean", "unrelated", "late"], "review": ["stale"],
                  "invalid": ["partial", "anchor", "uv", "faces", "refusal", "throw"]}
        self.rows = [dict(arm=arm, case=case, decision=decision, ms=0.5,
                          applied=(case != "late") if decision == "ready" else None)
                     for arm in ("checked", "native")
                     for decision, cases in labels.items() for case in cases]

    def test_complete_pairs_required(self):
        totals = verify_field(self.rows)
        for arm in ("native", "checked"):
            self.assertEqual(totals[arm], {"review": 1, "invalid": 6, "applied": 2, "stale_at_apply": 1})
        for rows in (self.rows[:-1], self.rows[1:] + self.rows[1:2]):
            with self.assertRaises(ValueError):
                verify_field(rows)

    def test_late_refusal_is_distinct_from_review_and_success(self):
        for case, value in (("late", True), ("late", None), ("clean", False), ("stale", True),
                            ("partial", False), ("unrelated", 1)):
            with self.subTest(case=case), self.assertRaises(ValueError):
                verify_field([dict(c, applied=value) if c["case"] == case else c for c in self.rows])

    def test_errors_cannot_be_scored_as_human_review(self):
        for change in (dict(decision="review"), dict(error="failed undo"), dict(ms=float("nan")), dict(ms=True)):
            with self.assertRaises(ValueError):
                verify_field([dict(self.rows[0], **change)] + self.rows[1:])
