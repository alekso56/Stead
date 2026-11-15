import unittest
from math import gcd

from enigma_m4 import M4, analyze, even_notches, min_circular_gap, notch_set

U264_CIPHERTEXT = (
    "NCZWVUSXPNYMINHZXMQXSFWXWLKJAHSHNMCOCCAKUQPMKCSMHKSEINJUSBLKIOSXCKUBHMLL"
    "XCSJUSRRDVKOHULXWCCBGVLIYXEOAHXRHKKFVDREWEZLXOBAFGYUJQUKGRTVUKAMEURBVEKS"
    "UHHVOYHABCJWMAKLFKLMYFVNRIZRVVRTKOFDANJMOLBGFFLEOPRGTFLVRHOWOPBEKVWMUQFM"
    "PWPARMFHAGKXIIBG"
)


class KnownVectors(unittest.TestCase):
    def test_m3_compatible_vector(self):
        # Thin B + Beta at A behaves as an M3 with UKW-B.
        self.assertEqual(M4().encrypt("AAAAA"), "BDZGO")

    def test_u264_message(self):
        machine = M4(
            rotors=("Beta", "II", "IV", "I"),
            reflector="B",
            rings="AAAV",
            start="VJNA",
            plugs="AT BL DF GJ HM NW OP QY RZ VX",
        )
        plain = machine.encrypt(U264_CIPHERTEXT)
        self.assertTrue(plain.startswith("VONVONJLOOKSJHFFTTTEINSEINSDREIZWO"), plain)

    def test_double_step_sequence(self):
        machine = M4(start="AADU")
        windows = []
        for _ in range(4):
            machine.press(0)
            windows.append(machine.window[1:])
        self.assertEqual(windows, ["ADV", "AEW", "BFX", "BFY"])


class Properties(unittest.TestCase):
    def machine(self, **kwargs):
        return M4(
            rotors=("Gamma", "VIII", "III", "V"),
            reflector="C",
            rings="BCDE",
            start="QWER",
            plugs="AB CD EF",
            **kwargs,
        )

    def test_reciprocal_with_custom_notches(self):
        notches = {"right_notches": "AFKPU", "middle_notches": "BHN"}
        text = "DETTEERENTESTAVMANGEHAKK" * 40
        cipher = self.machine(**notches).encrypt(text)
        self.assertEqual(self.machine(**notches).encrypt(cipher), text)

    def test_letter_never_encrypts_to_itself(self):
        text = "ABCDEFGHIJKLMNOPQRSTUVWXYZ" * 40
        cipher = self.machine(right_notches="AFKPU").encrypt(text)
        self.assertTrue(all(p != c for p, c in zip(text, cipher)))

    def test_notches_change_output(self):
        text = "A" * 200
        stock = self.machine().encrypt(text)
        custom = self.machine(right_notches="AFKPU").encrypt(text)
        self.assertNotEqual(stock, custom)

    def test_greek_wheel_never_moves(self):
        machine = self.machine(right_notches="AFKPU", middle_notches="BHN")
        machine.encrypt("A" * 5000)
        self.assertEqual(machine.window[0], "Q")


class Analysis(unittest.TestCase):
    def test_stock_period(self):
        stats = analyze("Q", "E")
        self.assertEqual(stats.period_main, 16900)
        self.assertEqual(stats.pair_period, 650)

    def test_stock_crib_probability_uses_single_notch_math(self):
        # Hand count: from right-rotor position, a 20-letter crib covers 19
        # transitions, so 19 of 26 right positions contain a turnover.
        self.assertLessEqual(analyze("Q", "E").crib_still[20], 7 / 26)

    def test_period_formula_with_double_stepping(self):
        # n right notches, k middle notches, none adjacent. Each middle
        # revolution gets k free advances from double-stepping, so only 26 - k
        # must come from the right rotor.
        for n in range(1, 14):
            for k in (1, 2, 3, 4, 5, 7):
                with self.subTest(n=n, k=k):
                    driven = 26 - k
                    common = gcd(n, driven)
                    revolutions = n // common
                    pair = 26 * driven // common
                    expected = pair * 26 // gcd(k * revolutions, 26)
                    stats = analyze(even_notches(n), even_notches(k))
                    self.assertEqual(stats.period_main, expected)

    def test_adjacent_notches_cancel_the_double_step_gain(self):
        self.assertEqual(analyze("AB", "E").pair_period, 338)
        self.assertEqual(analyze("AN", "E").pair_period, 650)

    def test_min_gap(self):
        self.assertEqual(min_circular_gap(notch_set("AB")), 1)
        self.assertEqual(min_circular_gap(notch_set("AZ")), 1)
        self.assertEqual(min_circular_gap(notch_set("Q")), 26)
        self.assertEqual(min_circular_gap(notch_set("AN")), 13)

    def test_even_notches(self):
        self.assertEqual(even_notches(5), "AFKPU")
        self.assertEqual(even_notches(13), "ACEGIKMOQSUWY")


if __name__ == "__main__":
    unittest.main()
