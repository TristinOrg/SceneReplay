import unittest

from tools.test_unity import verify_field


class FieldTrialTests(unittest.TestCase):
    def setUp(self):
        labels = {"ready": ["clean", "unrelated", "late"], "review": ["stale"],
                  "invalid": ["partial", "anchor", "uv", "faces", "refusal", "throw"]}
        self.rows = [dict(arm=arm, case=case, decision=decision, ms=0.5)
                     for arm in ("checked", "native")
                     for decision, cases in labels.items() for case in cases]

    def test_complete_pairs_required(self):
        verify_field(self.rows)
        for rows in (self.rows[:-1], self.rows[1:] + self.rows[1:2]):
            with self.assertRaises(ValueError):
                verify_field(rows)

    def test_errors_cannot_be_scored_as_human_review(self):
        for change in (dict(decision="review"), dict(error="failed undo"), dict(ms=float("nan"))):
            with self.assertRaises(ValueError):
                verify_field([dict(self.rows[0], **change)] + self.rows[1:])
