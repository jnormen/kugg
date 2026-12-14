import unittest
from service import probe


class Recovery(unittest.TestCase):
    def test_single_expired_item(self):
        actual = probe("baseline", 1, 61, False)
        self.assertEqual("ready", actual["health"])
        self.assertEqual(1, actual["done"])


if __name__ == "__main__":
    unittest.main(verbosity=2)
