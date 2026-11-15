#!/usr/bin/env python3
"""Enigma M4 simulator with configurable turnover notches.

Usage:
    python enigma_m4.py compare
    python enigma_m4.py analyze --right AFKPU --middle E
    python enigma_m4.py encrypt --rotors Beta,II,IV,I --reflector B \
        --rings AAAV --start VJNA --plugs "AT BL" --right AFKPU HELLO

Notches are given as window letters: a rotor showing that letter makes its
left neighbour step on the next key press. The notch sits on the alphabet
ring, so the ring setting moves it relative to the wiring but not relative
to the window letter.

The M4 has three pawls. Only the right and middle rotors' notches do anything;
the left rotor's notch has nothing to drive, and the Greek wheel never steps.
"""
from __future__ import annotations

import argparse
import sys
from collections import Counter
from dataclasses import dataclass

ROTORS = {
    "I": ("EKMFLGDQVZNTOWYHXUSPAIBRCJ", "Q"),
    "II": ("AJDKSIRUXBLHWTMCQGZNPYFVOE", "E"),
    "III": ("BDFHJLCPRTXVZNYEIWGAKMUSQO", "V"),
    "IV": ("ESOVPZJAYQUIRHXLNFTGKDCMWB", "J"),
    "V": ("VZBRGITYUPSDNHLXAWMJQOFECK", "Z"),
    "VI": ("JPGVOUMFYQBENHZRDKASXLICTW", "MZ"),
    "VII": ("NZJHGRCXMYSWBOUFAIVLPEKQDT", "MZ"),
    "VIII": ("FKQHTLXOCBJSPDZRAMEWNIUYGV", "MZ"),
}
GREEK = {
    "BETA": "LEYJVCNIXWPBQMDRTAKZGFUHOS",
    "GAMMA": "FSOKANUERHMBTIYCWLQPZXVGJD",
}
REFLECTORS = {
    "B": "ENKQAUYWJICOPBLMDXZVFTHRGS",
    "C": "RDOBJNTKVEHMLFCWZAXGYIPSUQ",
}
CRIB_LENGTHS = (12, 20, 30)
STATES = 26**3


def idx(letter: str) -> int:
    return ord(letter.upper()) - ord("A")


def letter(value: int) -> str:
    return chr(value + ord("A"))


def to_ints(text: str) -> list[int]:
    return [idx(c) for c in text]


def notch_set(letters: str) -> frozenset[int]:
    cleaned = letters.upper()
    if not cleaned.isalpha() or not cleaned.isascii():
        raise ValueError(f"ugyldige hakk: {letters!r}")
    return frozenset(to_ints(cleaned))


def step(
    left: int, middle: int, right: int,
    middle_notches: frozenset[int], right_notches: frozenset[int],
) -> tuple[int, int, int]:
    """Advance the three moving rotors once, including double-stepping."""
    if middle in middle_notches:
        left = (left + 1) % 26
        middle = (middle + 1) % 26
    elif right in right_notches:
        middle = (middle + 1) % 26
    return left, middle, (right + 1) % 26


class M4:
    """An M4 machine. Rotors, rings and start are listed left to right."""

    def __init__(
        self,
        rotors: tuple[str, str, str, str] = ("Beta", "I", "II", "III"),
        reflector: str = "B",
        rings: str = "AAAA",
        start: str = "AAAA",
        plugs: str = "",
        right_notches: str | None = None,
        middle_notches: str | None = None,
    ) -> None:
        greek, left, middle, right = rotors
        self.wirings = [
            to_ints(GREEK[greek.upper()]),
            to_ints(ROTORS[left.upper()][0]),
            to_ints(ROTORS[middle.upper()][0]),
            to_ints(ROTORS[right.upper()][0]),
        ]
        self.inverses = [self._invert(w) for w in self.wirings]
        self.reflector = to_ints(REFLECTORS[reflector.upper()])
        self.rings = to_ints(rings)
        self.positions = to_ints(start)
        self.right_notches = notch_set(right_notches or ROTORS[right.upper()][1])
        self.middle_notches = notch_set(middle_notches or ROTORS[middle.upper()][1])
        self.plugboard = list(range(26))
        for pair in plugs.upper().split():
            a, b = idx(pair[0]), idx(pair[1])
            if self.plugboard[a] != a or self.plugboard[b] != b:
                raise ValueError(f"bokstav er allerede plugget: {pair}")
            self.plugboard[a], self.plugboard[b] = b, a

    @staticmethod
    def _invert(wiring: list[int]) -> list[int]:
        inverse = [0] * 26
        for i, value in enumerate(wiring):
            inverse[value] = i
        return inverse

    @property
    def window(self) -> str:
        return "".join(letter(p) for p in self.positions)

    def press(self, value: int) -> int:
        greek, left, middle, right = self.positions
        left, middle, right = step(
            left, middle, right, self.middle_notches, self.right_notches
        )
        self.positions = [greek, left, middle, right]

        value = self.plugboard[value]
        for slot in (3, 2, 1, 0):
            value = self._through(value, slot, self.wirings[slot])
        value = self.reflector[value]
        for slot in (0, 1, 2, 3):
            value = self._through(value, slot, self.inverses[slot])
        return self.plugboard[value]

    def _through(self, value: int, slot: int, table: list[int]) -> int:
        offset = self.positions[slot] - self.rings[slot]
        return (table[(value + offset) % 26] - offset) % 26

    def encrypt(self, text: str) -> str:
        letters = [c for c in text.upper() if c.isascii() and c.isalpha()]
        return "".join(letter(self.press(idx(c))) for c in letters)


@dataclass(frozen=True)
class Stats:
    right: str
    middle: str
    period_main: int
    period_min: int
    period_expected: float
    cycle_count: int
    pair_period: int
    presses_per_middle_move: float
    longest_middle_still: int
    double_steps_per_1000: float
    left_steps_per_1000: float
    crib_still: dict[int, float]
    min_gap: int


def min_circular_gap(notches: frozenset[int]) -> int:
    """Smallest distance between two notches; 26 for a single notch."""
    ordered = sorted(notches)
    if len(ordered) < 2:
        return 26
    return min((b - a) % 26 for a, b in zip(ordered, ordered[1:] + ordered[:1]))


def analyze(right: str, middle: str) -> Stats:
    right_set, middle_set = notch_set(right), notch_set(middle)

    next_state = [0] * STATES
    for state in range(STATES):
        l, m, r = state // 676, state // 26 % 26, state % 26
        nl, nm, nr = step(l, m, r, middle_set, right_set)
        next_state[state] = nl * 676 + nm * 26 + nr

    cycle_of = [-1] * STATES
    cycles: list[list[int]] = []
    for start in range(STATES):
        path: list[int] = []
        seen: dict[int, int] = {}
        state = start
        while cycle_of[state] == -1 and state not in seen:
            seen[state] = len(path)
            path.append(state)
            state = next_state[state]
        if cycle_of[state] == -1:
            cycle_id = len(cycles)
            cycles.append(path[seen[state]:])
        else:
            cycle_id = cycle_of[state]
        for visited in path:
            cycle_of[visited] = cycle_id

    basin = Counter(cycle_of)
    main_id = max(basin, key=lambda c: (basin[c], len(cycles[c])))
    main = cycles[main_id]
    lengths = [len(c) for c in cycles]
    expected = sum(basin[i] * lengths[i] for i in range(len(cycles))) / STATES

    middle_moves = [
        i for i, state in enumerate(main)
        if state // 26 % 26 in middle_set or state % 26 in right_set
    ]
    double_steps = sum(state // 26 % 26 in middle_set for state in main)
    if middle_moves:
        longest = max(
            (b - a) % len(main) or len(main)
            for a, b in zip(middle_moves, middle_moves[1:] + middle_moves[:1])
        )
    else:
        longest = len(main)

    return Stats(
        right=right.upper(),
        middle=middle.upper(),
        period_main=len(main),
        period_min=min(lengths),
        period_expected=expected,
        cycle_count=len(cycles),
        pair_period=_pair_period(main[0], right_set, middle_set),
        presses_per_middle_move=len(main) / max(len(middle_moves), 1),
        longest_middle_still=longest,
        double_steps_per_1000=1000 * double_steps / len(main),
        left_steps_per_1000=1000 * double_steps / len(main),
        crib_still={k: _crib_still(k, right_set, middle_set) for k in CRIB_LENGTHS},
        min_gap=min(min_circular_gap(right_set), min_circular_gap(middle_set)),
    )


def _pair_period(
    state: int, right_set: frozenset[int], middle_set: frozenset[int]
) -> int:
    """Cycle length of (middle, right) alone, ignoring the left rotor."""
    first = (state // 26 % 26, state % 26)
    m, r = first
    count = 0
    while True:
        _, m, r = step(0, m, r, middle_set, right_set)
        count += 1
        if (m, r) == first:
            return count


def _crib_still(
    length: int, right_set: frozenset[int], middle_set: frozenset[int]
) -> float:
    """Chance the middle rotor never moves during a crib of `length` letters.

    Averaged over all 676 (middle, right) starts. The first letter is enciphered
    at the start state, so a crib spans length - 1 rotor movements.
    """
    still = 0
    for m_start in range(26):
        for r_start in range(26):
            m, r = m_start, r_start
            for _ in range(length - 1):
                _, new_m, r = step(0, m, r, middle_set, right_set)
                if new_m != m:
                    break
                m = new_m
            else:
                still += 1
    return still / 676


def even_notches(count: int) -> str:
    """`count` notches spaced as evenly as 26 positions allow."""
    return "".join(letter(i * 26 // count) for i in range(count))


def presets() -> list[tuple[str, str, str]]:
    rows = [
        ("Original I-V", "Q", "E"),
        ("Original VI-VIII", "MZ", "MZ"),
        ("To hakk, side om side", "AB", "E"),
    ]
    for count in (3, 5, 7, 9, 11, 13):
        rows.append((f"{count} hakk, kun hoyre", even_notches(count), "E"))
    for count in (3, 5, 7, 9, 11):
        rows.append((f"{count} hakk, hoyre + midt", even_notches(count), even_notches(count)))
    return rows


def format_table(rows: list[tuple[str, Stats]]) -> str:
    headers = (
        f"{'Oppsett':<26}{'Syklus':>8}{'Min':>7}{'M+H':>6}{'Trykk/midt':>12}"
        f"{'Lengst ro':>11}{'Dobbelt/1000':>14}"
        + "".join(f"{f'Ro {k}':>8}" for k in CRIB_LENGTHS)
        + f"{'Min.gap':>9}"
    )
    lines = [headers, "-" * len(headers)]
    for label, s in rows:
        lines.append(
            f"{label:<26}{s.period_main:>8}{s.period_min:>7}{s.pair_period:>6}"
            f"{s.presses_per_middle_move:>12.2f}{s.longest_middle_still:>11}"
            f"{s.double_steps_per_1000:>14.1f}"
            + "".join(f"{100 * s.crib_still[k]:>7.1f}%" for k in CRIB_LENGTHS)
            + f"{s.min_gap:>9}"
        )
    return "\n".join(lines)


LEGEND = """
Syklus       : lengden pa hovedsyklusen til de tre rotorene som gar rundt
Min          : korteste syklus maskinen kan havne i
M+H          : syklus for midt- og hoyrerotor alene
Trykk/midt   : gjennomsnittlig antall tastetrykk per bevegelse av midtrotoren
Lengst ro    : flest tastetrykk midtrotoren star stille (hovedsyklusen)
Dobbelt/1000 : dobbeltsteg per 1000 trykk (= steg pa venstre rotor)
Ro N         : sjanse for at midtrotoren ikke beveger seg i en crib pa N bokstaver
Min.gap      : minste avstand mellom to hakk (1 = rett ved siden av hverandre)
""".rstrip()


def main() -> int:
    sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    commands = parser.add_subparsers(dest="command", required=True)

    commands.add_parser("compare", help="sammenlign ferdige hakkmonstre")

    analyze_cmd = commands.add_parser("analyze", help="analyser ett hakkmonster")
    analyze_cmd.add_argument("--right", required=True)
    analyze_cmd.add_argument("--middle", required=True)

    encrypt_cmd = commands.add_parser("encrypt", help="krypter eller dekrypter tekst")
    encrypt_cmd.add_argument("--rotors", default="Beta,I,II,III")
    encrypt_cmd.add_argument("--reflector", default="B")
    encrypt_cmd.add_argument("--rings", default="AAAA")
    encrypt_cmd.add_argument("--start", default="AAAA")
    encrypt_cmd.add_argument("--plugs", default="")
    encrypt_cmd.add_argument("--right")
    encrypt_cmd.add_argument("--middle")
    encrypt_cmd.add_argument("text")

    args = parser.parse_args()
    if args.command == "compare":
        rows = [(label, analyze(r, m)) for label, r, m in presets()]
        print(format_table(rows))
        print(LEGEND)
    elif args.command == "analyze":
        print(format_table([("Valgt", analyze(args.right, args.middle))]))
        print(LEGEND)
    else:
        machine = M4(
            rotors=tuple(args.rotors.split(",")),
            reflector=args.reflector,
            rings=args.rings,
            start=args.start,
            plugs=args.plugs,
            right_notches=args.right,
            middle_notches=args.middle,
        )
        print(machine.encrypt(args.text))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
