"""Quasi-static simulation of a full key press and return.

Each pawl is a spring-loaded fork with one prong on a slot track and one on a
ratchet. The stepping comes out of contact, not out of the cipher rule: a pawl
that meets a steep face on the forward stroke drags that rotor; one that meets a
steep face on the return stroke, or a fixed wall at any time, is a jam.
"""
from __future__ import annotations

import math
import random
from dataclasses import dataclass

from enigma_m4 import notch_set, step  # needs notch_ring imported first for the path

PITCH_DEG = 360 / 26
STEP_DEG = 0.1
TABLE_RESOLUTION_DEG = 0.05
TABLE_SIZE = round(360 / TABLE_RESOLUTION_DEG)
PRONG_SAMPLES = 9
MAX_CLIMB_SLOPE = math.tan(math.radians(60))  # anything steeper blocks instead of lifting the pawl
SETTLE_PASSES = 4
DETENT_CAPTURE_LETTERS = 0.25
LEFT, MIDDLE, RIGHT = 0, 1, 2


@dataclass(frozen=True)
class MotionResult:
    presses: int
    failure: str | None
    largest_detent_correction: float
    double_steps: int


def _wrap(angle: float) -> float:
    return (angle + 180) % 360 - 180


def _table(height_at) -> list[float]:
    return [height_at(i * TABLE_RESOLUTION_DEG) for i in range(TABLE_SIZE)]


def track_table(d, open_letters: str, ramp_length: float) -> list[float]:
    mean_radius = (d.floor_radius + d.track_radius) / 2
    half = d.slot_top_width / 2
    centres = [(ord(c) - 65 + d.pawl_offset_letters) % 26 * PITCH_DEG for c in open_letters]

    def height(angle: float) -> float:
        for centre in centres:
            t = math.radians(_wrap(angle - centre)) * mean_radius
            if -half <= t < half:
                return d.floor_radius
            if ramp_length > 0 and half <= t < half + ramp_length:
                return d.floor_radius + (t - half) * d.notch_depth / ramp_length
        return d.track_radius

    return _table(height)


def collar_table(d, m) -> list[float]:
    centre = d.pawl_offset_letters * PITCH_DEG
    start = centre - PITCH_DEG - m.groove_margin_deg
    stop = centre + m.groove_margin_deg

    def height(angle: float) -> float:
        return d.floor_radius if start <= angle % 360 <= stop else d.track_radius

    return _table(height)


def ratchet_table(m) -> list[float]:
    def height(angle: float) -> float:
        fraction = ((angle + m.ratchet_lead_deg) % PITCH_DEG) / PITCH_DEG
        return m.ratchet_root_radius + fraction * (m.ratchet_tip_radius - m.ratchet_root_radius)

    return _table(height)


def simulate_presses(d, m, right_open: str, middle_open: str, presses: int, seed: int, ramp_length: float | None = None) -> MotionResult:
    ramp = d.slot_ramp_length if ramp_length is None else ramp_length
    mean_radius = (d.floor_radius + d.track_radius) / 2
    collar = collar_table(d, m)
    ratchet = ratchet_table(m)
    right_track = track_table(d, right_open, ramp)
    middle_track = track_table(d, middle_open, ramp)
    # Each pawl: (track surface, rotor owning the track or None if fixed, rotor owning the ratchet).
    pawls = [(collar, None, RIGHT), (right_track, RIGHT, MIDDLE), (middle_track, MIDDLE, LEFT)]

    half = m.prong_tangent_width / 2
    samples = []
    for i in range(PRONG_SAMPLES):
        t = -half + 2 * half * i / (PRONG_SAMPLES - 1)
        relief = max(0.0, t - (half - m.prong_chamfer))
        samples.append((math.degrees(t / mean_radius), relief))

    pawl_angle = d.pawl_offset_letters * PITCH_DEG
    climb_limit = MAX_CLIMB_SLOPE * math.radians(STEP_DEG) * mean_radius
    steps_per_stroke = round(PITCH_DEG / STEP_DEG)
    step_deg = PITCH_DEG / steps_per_stroke

    rng = random.Random(seed)
    windows = [float(rng.randrange(26)) for _ in range(3)]
    right_set, middle_set = notch_set(right_open), notch_set(middle_open)
    yoke = 0.0

    def required(table, rotor) -> float:
        base = pawl_angle - yoke + (windows[rotor] * PITCH_DEG if rotor is not None else 0.0)
        best = 0.0
        for offset, relief in samples:
            height = table[round((base + offset) / TABLE_RESOLUTION_DEG) % TABLE_SIZE] - relief
            best = max(best, height)
        return best

    def bottom_for(pawl) -> float:
        track, track_rotor, ratchet_rotor = pawl
        return max(required(track, track_rotor), required(ratchet, ratchet_rotor))

    bottoms = [bottom_for(p) for p in pawls]
    largest_correction = 0.0
    double_steps = 0

    for press in range(presses):
        before = tuple(int(w) % 26 for w in windows)
        expected = step(before[LEFT], before[MIDDLE], before[RIGHT], middle_set, right_set)

        for index in range(steps_per_stroke):
            yoke += step_deg
            moved = set()
            for _ in range(SETTLE_PASSES):
                changed = False
                for number, (track, track_rotor, ratchet_rotor) in enumerate(pawls):
                    for table, rotor in ((track, track_rotor), (ratchet, ratchet_rotor)):
                        if required(table, rotor) - bottoms[number] <= climb_limit:
                            continue
                        if rotor is None:
                            return MotionResult(press, f"press {press}: pawl {number + 1} hit a fixed wall on the forward stroke", largest_correction, double_steps)
                        if rotor in moved:
                            return MotionResult(press, f"press {press}: pawl {number + 1} is blocked on rotor {rotor} on the forward stroke", largest_correction, double_steps)
                        windows[rotor] += step_deg / PITCH_DEG
                        moved.add(rotor)
                        changed = True
                if not changed:
                    break
            bottoms = [bottom_for(p) for p in pawls]

        for rotor in range(3):
            target = round(windows[rotor])
            correction = abs(windows[rotor] - target)
            largest_correction = max(largest_correction, correction)
            if correction > DETENT_CAPTURE_LETTERS:
                return MotionResult(press, f"press {press}: rotor {rotor} stopped {correction:.2f} letters off", largest_correction, double_steps)
            windows[rotor] = float(target)
        bottoms = [bottom_for(p) for p in pawls]

        for index in range(steps_per_stroke):
            yoke -= step_deg
            for number, pawl in enumerate(pawls):
                track, track_rotor, ratchet_rotor = pawl
                for table, rotor in ((track, track_rotor), (ratchet, ratchet_rotor)):
                    if required(table, rotor) - bottoms[number] > climb_limit:
                        where = "fixed track" if rotor is None else f"rotor {rotor}"
                        return MotionResult(press, f"press {press}: pawl {number + 1} jammed on {where} on the return stroke", largest_correction, double_steps)
            bottoms = [bottom_for(p) for p in pawls]

        actual = tuple(int(w) % 26 for w in windows)
        if actual != expected:
            return MotionResult(press, f"press {press}: from {before} the mechanism gave {actual}, the cipher rule gives {expected}", largest_correction, double_steps)
        if (actual[LEFT] - before[LEFT]) % 26:
            double_steps += 1

    return MotionResult(presses, None, largest_correction, double_steps)
