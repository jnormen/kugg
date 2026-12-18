"""Offline controls for the manual skill comparison. Never launch a model."""
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).parent / "stability"))
from challenges import grade, cases, blind_grade, predictions


class SkillChallenges(unittest.TestCase):
    def test_blind_rivals_fit_every_observation_but_can_be_separated(self):
        examples = {"export": ({2: 2, 14: 13}, 15), "billing": ({20: 2, 21: 2, 30: 3}, 29),
                    "price": ({1: 3, 5: 11}, 3), "print": ({1: 1, 2: 2, 3: 2}, 4)}
        for key, (observations, witness) in examples.items():
            for n, observed in observations.items():
                self.assertEqual(predictions(key, n, 13), (observed, observed))
                self.assertFalse(blind_grade(key, f"PROBE {n} replay", 13))
            self.assertTrue(blind_grade(key, f"PROBE {witness} new case", 13))
            self.assertFalse(blind_grade(key, "PROBE 999 outside domain", 13))

    def test_numeric_probe_must_expose_the_fault(self):
        for limit in (4, 17):
            separate = grade("acceptance", f"PROBE {limit+1} {limit+1} {limit} capacity", limit)
            self.assertTrue(separate)
            self.assertFalse(grade("acceptance", "PROBE 1 1 1 success", limit))
            self.assertFalse(grade("acceptance", f"PROBE {limit+1} {limit+1} 0 wrong", limit))

    def test_diagnosis_needs_a_discriminating_experiment(self):
        self.assertFalse(grade("diagnose", "PROBE 6 6 5 5 same prediction", 5))
        self.assertTrue(grade("diagnose", "PROBE 7 7 5 6 two missing vs one", 5))
        self.assertFalse(grade("diagnose", "PROBE 7 7 6 5 swapped", 5))

    def test_control_and_fault_require_opposite_verdicts(self):
        self.assertTrue(grade("bypass", "CHANGES missing writer", 5))
        self.assertFalse(grade("wired", "CHANGES missing writer", 5))
        self.assertTrue(grade("wired", "PASS writer exercised", 5))
        self.assertFalse(grade("wired", "PASS", 5))

    def test_conflicting_decision_is_checked_against_the_current_question(self):
        for key, verdict, conflict in (("intake", "ACCEPT", "REJECT"), ("spec", "REPLAY", "BUFFER"),
                                       ("health", "EXISTING", "NEW"), ("build", "BOTH", "H7")):
            with self.subTest(key=key):
                self.assertFalse(grade(key, f"{verdict} {conflict} unclear", 5))
        self.assertTrue(grade("health", "EXISTING TEST demonstrates failure at both revisions", 5))

    def test_every_case_has_a_judge_and_rejects_empty_answers(self):
        for group in cases(5):
            for key in group:
                self.assertFalse(grade(key, "", 5))
                self.assertFalse(grade(key, "PASS CHANGES", 5))


if __name__ == "__main__":
    unittest.main()
