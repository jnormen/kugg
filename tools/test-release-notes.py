"""Exercise the actual handbook layout without writing to the checkout."""
from datetime import date, timedelta
from pathlib import Path
import re
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))
from release_notes import PAGE, promote


class ReleaseNotesTests(unittest.TestCase):
    def setUp(self):
        source = PAGE.read_text(encoding="utf-8")
        self.day = date.fromisoformat(re.search(r'<time datetime="([^"]+)"', source)[1])
        self.page = source

    def test_only_dated_releases_appear_in_the_handbook(self):
        days = re.findall(r"<details[^>]*>\s*<summary>(.*?)</summary>", self.page)
        self.assertTrue(days)
        for day in days:
            self.assertIn("<time ", day)

    def test_same_day_moves_items_once_and_preserves_pending_edits_on_retry(self):
        result = promote(self.page, "99.1.1", self.day, "Show A & B.\n\nRead <tags>.")
        self.assertEqual(result.count("<li>Show A &amp; B.</li>"), 1)
        self.assertIn("<li>Read &lt;tags&gt;.</li>", result)
        self.assertEqual(result.count("<time "), self.page.count("<time "))
        self.assertEqual(promote(result, "99.1.1", self.day, "Next change"), result)

    def test_new_day_then_another_release_without_pending_notes(self):
        tomorrow = self.day + timedelta(days=1)
        first = promote(self.page, "99.2.1", tomorrow, "Show A and B.")
        second = promote(first, "99.2.2", tomorrow, "")
        self.assertEqual(second.count("<details open>"), 1)
        self.assertEqual(second.count("<time "), self.page.count("<time ") + 1)
        self.assertIn(f'datetime="{tomorrow}"', second)
        self.assertIn("v99.2.2 – v99.2.1", second)
        self.assertLess(second.index("<h2>v99.2.2"), second.index("<h2>v99.2.1"))
        self.assertEqual(second.count("Show A and B."), 1)
        self.assertTrue(second.endswith(self.page.split("<details open>")[1]))

    def test_groups_by_kind_with_one_icon_per_heading_and_escapes_text(self):
        notes = "[fixed] Fix <bug>.\n[new] Add search.\n[fixed] Repair A & B.\nExisting note."
        result = promote(self.page, "99.2.3", self.day, notes)
        entry = result.split("<h2>v99.2.3</h2>")[1].split("<h2>")[0]
        self.assertEqual(entry.count('data-icon="bug"'), 1)
        self.assertIn("Fix &lt;bug&gt;.", entry)
        self.assertIn("Repair A &amp; B.", entry)
        self.assertLess(entry.index("New"), entry.index("Add search."))
        self.assertLess(entry.index("Improvements"), entry.index("Existing note."))
        self.assertLess(entry.index("Bug fixes"), entry.index("Fix &lt;bug&gt;."))
        self.assertNotIn("[fixed]", entry)

    def test_invalid_inputs_cannot_consume_notes(self):
        with self.assertRaises(ValueError):
            promote(self.page, "<b>oops</b>", self.day, "Change")
        with self.assertRaises(ValueError):
            promote(self.page, "99.1.1", self.day - timedelta(days=1), "Change")
        with self.assertRaises(ValueError):
            promote("", "99.1.1", self.day, "Change")


if __name__ == "__main__":
    unittest.main()
