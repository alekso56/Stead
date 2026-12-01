#!/usr/bin/env python3
"""Parametric settable notch ring for an Enigma M4 style rotor.

Needs build123d (pip install -r requirements.txt). Run from this folder:
    python notch_ring.py --rotors I II III IV V

The ring replaces the alphabet tyre, so the rotor core, ratchet and wiring stay
stock. Each slot is a dovetail notch with its own floor: empty, it is a working
notch; with a shim slid in, the rim is continuous and the notch is gone. One
screwed cover plate captures all shims.
"""
from __future__ import annotations

import argparse
import itertools
import math
import sys
from dataclasses import dataclass
from pathlib import Path

from build123d import (
    Align,
    Compound,
    Cone,
    Cylinder,
    Face,
    Plane,
    Pos,
    Rot,
    Solid,
    Text,
    Vector,
    Wire,
    export_step,
    export_stl,
    extrude,
)

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from enigma_m4 import ROTORS, analyze, letter, min_circular_gap, notch_set  # noqa: E402

OUTPUT_DIR = Path(__file__).resolve().parent / "out"
LETTER_COUNT = 26
LETTER_PITCH_DEG = 360 / LETTER_COUNT
Z_MIN = (Align.CENTER, Align.CENTER, Align.MIN)
BASE_SLOT_OFFSETS = (0, 2, 5, 8, 11, 14, 17, 20, 23)
FULL_PERIOD = 16900
# Between letters, so the screws always miss the shim keyways; uneven so the plate fits only one way.
COVER_SCREW_ANGLES_DEG = (0.5 * LETTER_PITCH_DEG, 8.5 * LETTER_PITCH_DEG, 17.5 * LETTER_PITCH_DEG)
COUPON_CLEARANCES = (0.05, 0.10, 0.20)
COUPON_SLOT_SPACING = 14.0
COUPON_MARGIN = 7.0
COUPON_BODY_BELOW_FLOOR = 5.0
COUPON_LABEL_HEIGHT = 2.6
COUPON_LABEL_DEPTH = 0.4
PLATE_LABEL_SIZE = 3.0
PLATE_LABEL_DEPTH = 0.3
LETTER_ENGRAVE_DEPTH = 0.5
LETTER_FONT_SIZE = 8.0
OVERCUT = 1.0
MIN_LIGAMENT_MM = 2.0
MIN_WALL_MM = 3.0


@dataclass(frozen=True)
class RingDimensions:
    """All sizes in mm. Fields marked ASSUMED must be measured before cutting metal."""

    letter_radius: float = 50.0  # ASSUMED: only an unverified ~100 mm rotor size was found
    letter_width: float = 12.0  # ASSUMED
    track_radius: float = 47.0  # ASSUMED: radius the pawl rides on
    track_width: float = 8.0  # ASSUMED: includes the recessed cover plate
    hub_diameter: float = 76.0  # ASSUMED: rotor core the ring sits on
    bore_clearance: float = 0.3  # diametral
    notch_depth: float = 3.0  # ASSUMED: how far the pawl must drop
    slot_top_width: float = 4.0  # ASSUMED: flat seat for the pawl tip, must exceed the tip
    slot_ramp_length: float = 4.5  # the pawl climbs this on the return stroke
    key_width: float = 1.8  # shim keyway at the floor, narrower than the pawl tip so it bridges it
    key_undercut_width: float = 2.6
    key_depth: float = 1.5
    edge_chamfer: float = 0.3
    pawl_offset_letters: int = 8  # slot sits 8 letters past the window letter
    detent_radius: float = 43.0  # ASSUMED: ring-setting spring catch
    detent_diameter: float = 2.5  # ASSUMED
    detent_depth: float = 2.0  # ASSUMED
    plate_thickness: float = 2.0
    plate_inner_radius: float = 40.0
    screw_radius: float = 42.0
    screw_tap_diameter: float = 1.6  # M2 tapping drill
    screw_clear_diameter: float = 2.2
    screw_head_diameter: float = 3.8
    screw_depth: float = 6.0
    shim_side_clearance: float = 0.10  # per side; set from the fit coupon
    shim_floor_clearance: float = 0.05
    shim_axial_clearance: float = 0.10
    shim_pull_hole_diameter: float = 1.2
    shim_pull_hole_depth: float = 3.0
    shim_tip_land: float = 0.15

    @property
    def total_width(self) -> float:
        return self.letter_width + self.track_width

    @property
    def bore_radius(self) -> float:
        return (self.hub_diameter + self.bore_clearance) / 2

    @property
    def floor_radius(self) -> float:
        return self.track_radius - self.notch_depth

    @property
    def plate_seat_z(self) -> float:
        return self.total_width - self.plate_thickness


def slot_letters(rotor: str) -> str:
    """Nine well-spaced window letters that include the rotor's stock notch."""
    stock = ROTORS[rotor][1]
    if len(stock) != 1:
        raise ValueError(f"rotor {rotor} has two stock notches; give it its own slot pattern")
    stock_index = ord(stock) - ord("A")
    for shift in range(LETTER_COUNT):
        indexes = sorted((offset + shift) % LETTER_COUNT for offset in BASE_SLOT_OFFSETS)
        if stock_index in indexes:
            return "".join(letter(i) for i in indexes)
    raise AssertionError("unreachable: the shifts cover all 26 positions")


def slot_angle_deg(window_letter: str, d: RingDimensions) -> float:
    index = ord(window_letter) - ord("A")
    return ((index + d.pawl_offset_letters) % LETTER_COUNT) * LETTER_PITCH_DEG


def prism(section: list[tuple[float, float]], z_start: float, length: float) -> Solid:
    """Extrude a closed (radius, tangent) outline along Z."""
    wire = Wire.make_polygon([Vector(r, t, z_start) for r, t in section], close=True)
    return Solid.extrude(Face(wire), Vector(0, 0, length))


def slot_section(d: RingDimensions, side_allowance: float = 0.0) -> list[tuple[float, float]]:
    """Slot outline in (radius, tangent) with +tangent the way the rotor does not turn.

    The -tangent wall is steep because it takes the drive load. The +tangent side
    is a ramp the pawl climbs on the return stroke. The dovetail keyway below the
    floor holds the shim; it is narrower than the pawl tip, so the tip bridges it.
    """
    half = d.slot_top_width / 2 + side_allowance
    key = d.key_width / 2 + side_allowance
    undercut = d.key_undercut_width / 2 + side_allowance
    floor = d.floor_radius
    above_rim = d.track_radius + OVERCUT
    ramp_end = half + d.slot_ramp_length * (above_rim - floor) / d.notch_depth
    return [
        (above_rim, -(half + d.edge_chamfer + OVERCUT)),
        (d.track_radius - d.edge_chamfer, -half),
        (floor, -half),
        (floor, -key),
        (floor - d.key_depth, -undercut),
        (floor - d.key_depth, undercut),
        (floor, key),
        (floor, half),
        (above_rim, ramp_end),
    ]


def annulus(outer: float, inner: float, height: float) -> object:
    return Cylinder(outer, height, align=Z_MIN) - Cylinder(inner, height, align=Z_MIN)


def build_ring(d: RingDimensions, slots: str) -> object:
    body = Cylinder(d.letter_radius, d.letter_width, align=Z_MIN)
    body += Pos(Z=d.letter_width) * Cylinder(d.track_radius, d.track_width, align=Z_MIN)
    body -= Pos(Z=-OVERCUT) * Cylinder(d.bore_radius, d.total_width + 2 * OVERCUT, align=Z_MIN)
    body -= Pos(Z=d.plate_seat_z) * annulus(d.track_radius + OVERCUT, d.plate_inner_radius, d.plate_thickness + OVERCUT)

    slot_length = d.track_width + OVERCUT
    for window_letter in slots:
        cutter = prism(slot_section(d), d.letter_width, slot_length)
        body -= Rot(Z=slot_angle_deg(window_letter, d)) * cutter

    tap_radius = d.screw_tap_diameter / 2
    for angle in COVER_SCREW_ANGLES_DEG:
        hole = Pos(d.screw_radius, 0, d.plate_seat_z - d.screw_depth) * Cylinder(tap_radius, d.screw_depth + OVERCUT, align=Z_MIN)
        body -= Rot(Z=angle) * hole

    for index in range(LETTER_COUNT):
        angle = index * LETTER_PITCH_DEG
        detent = Pos(d.detent_radius, 0, -OVERCUT) * Cylinder(d.detent_diameter / 2, d.detent_depth + OVERCUT, align=Z_MIN)
        glyph = extrude(Text(letter(index), font_size=LETTER_FONT_SIZE), amount=LETTER_ENGRAVE_DEPTH + OVERCUT)
        placement = Plane(origin=(d.letter_radius - LETTER_ENGRAVE_DEPTH, 0, d.letter_width / 2), x_dir=(0, 0, -1), z_dir=(1, 0, 0))
        body -= Rot(Z=angle) * detent
        body -= Rot(Z=angle) * (placement * glyph)
    return body


def build_shim(d: RingDimensions) -> object:
    """Shim at slot angle 0, in its fitted position on the ring."""
    side = d.shim_side_clearance
    seat = d.floor_radius + d.shim_floor_clearance
    tail_bottom = d.floor_radius - d.key_depth + d.shim_floor_clearance
    crown = d.track_radius + OVERCUT
    half = d.slot_top_width / 2
    key = d.key_width / 2 - side
    undercut = d.key_undercut_width / 2 - side
    tip_radius = d.track_radius - d.shim_tip_land
    tip = half + (tip_radius - seat) * d.slot_ramp_length / d.notch_depth
    section = [
        (tail_bottom, -undercut),
        (seat, -key),
        (seat, -(half - side)),
        (crown, -(half - side)),
        (crown, tip),
        (tip_radius, tip),
        (seat, half),
        (seat, key),
        (tail_bottom, undercut),
    ]
    length = d.track_width - d.plate_thickness - 2 * d.shim_axial_clearance
    z_start = d.letter_width + d.shim_axial_clearance
    blank = prism(section, z_start, length)
    shim = blank & Cylinder(d.track_radius, d.total_width, align=Z_MIN)
    pull_hole_z = z_start + length - d.shim_pull_hole_depth
    pull_hole = Pos((seat + d.track_radius) / 2, 0, pull_hole_z) * Cylinder(d.shim_pull_hole_diameter / 2, d.shim_pull_hole_depth + OVERCUT, align=Z_MIN)
    return shim - pull_hole


def build_cover_plate(d: RingDimensions, slots: str) -> object:
    plate = Pos(Z=d.plate_seat_z) * annulus(d.track_radius, d.plate_inner_radius + d.shim_axial_clearance, d.plate_thickness)
    head_radius = d.screw_head_diameter / 2
    clear_radius = d.screw_clear_diameter / 2
    sink_height = head_radius - clear_radius
    for angle in COVER_SCREW_ANGLES_DEG:
        through = Pos(d.screw_radius, 0, d.plate_seat_z - OVERCUT) * Cylinder(clear_radius, d.plate_thickness + 2 * OVERCUT, align=Z_MIN)
        sink = Pos(d.screw_radius, 0, d.total_width - sink_height) * Cone(clear_radius, head_radius, sink_height, align=Z_MIN)
        plate -= Rot(Z=angle) * through
        plate -= Rot(Z=angle) * sink

    label_radius = (d.floor_radius + d.track_radius) / 2
    for window_letter in slots:
        glyph = extrude(Text(window_letter, font_size=PLATE_LABEL_SIZE, rotation=-90), amount=PLATE_LABEL_DEPTH + OVERCUT)
        plate -= Rot(Z=slot_angle_deg(window_letter, d)) * (Pos(label_radius, 0, d.total_width - PLATE_LABEL_DEPTH) * glyph)
    return plate


def build_fit_coupon(d: RingDimensions) -> object:
    """Test block: three slots with different side clearance for the same shim."""
    length = COUPON_SLOT_SPACING * (len(COUPON_CLEARANCES) - 1) + 2 * COUPON_MARGIN
    bottom = d.floor_radius - COUPON_BODY_BELOW_FLOOR
    half = length / 2
    depth = d.track_width - d.plate_thickness
    outline = [(bottom, -half), (d.track_radius, -half), (d.track_radius, half), (bottom, half)]
    block = prism(outline, 0.0, depth)
    middle = (len(COUPON_CLEARANCES) - 1) / 2
    for position, clearance in enumerate(COUPON_CLEARANCES):
        offset = (position - middle) * COUPON_SLOT_SPACING
        allowance = clearance - d.shim_side_clearance
        block -= Pos(Y=offset) * prism(slot_section(d, side_allowance=allowance), -OVERCUT, depth + 2 * OVERCUT)
        label = f"{round(clearance * 100):02d}"
        glyph = extrude(Text(label, font_size=COUPON_LABEL_HEIGHT, rotation=-90), amount=COUPON_LABEL_DEPTH + OVERCUT)
        block -= Pos(bottom + COUPON_BODY_BELOW_FLOOR / 2, offset, depth - COUPON_LABEL_DEPTH) * glyph
    return block


def overlap_volume(first: object, second: object) -> float:
    common = first.intersect(second)
    if common is None:
        return 0.0
    shapes = common if isinstance(common, list) else [common]
    return sum(shape.volume for shape in shapes)


def stepping_summary(slots: str) -> list[str]:
    """Run every shim combination through the rotor-logic simulator."""
    lines = ["Open slots | Combinations | Shortest cycle | Longest cycle | Smallest gap"]
    for open_count in range(1, len(slots) + 1):
        periods = []
        gaps = []
        for combo in itertools.combinations(slots, open_count):
            pattern = "".join(combo)
            periods.append(analyze(pattern, "E").period_main)
            gaps.append(min_circular_gap(notch_set(pattern)))
        status = "  FULL" if min(periods) >= FULL_PERIOD else ""
        lines.append(f"{open_count:>10} | {len(periods):>12} | {min(periods):>14} | {max(periods):>13} | {min(gaps):>12}{status}")
    return lines


def geometry_checks(d: RingDimensions, slots: str, ring: object, shim: object, plate: object) -> tuple[list[str], bool]:
    angles = sorted(slot_angle_deg(s, d) for s in slots)
    separation = min((b - a) % 360 for a, b in zip(angles, angles[1:] + angles[:1]))
    ligament = 2 * d.track_radius * math.sin(math.radians(separation / 2)) - (d.slot_top_width + d.slot_ramp_length + d.edge_chamfer)
    floor_wall = d.floor_radius - d.key_depth - d.bore_radius
    closest_screw_deg = min(abs((s - a + 180) % 360 - 180) for s in COVER_SCREW_ANGLES_DEG for a in angles)
    screw_wall = d.screw_radius * math.radians(closest_screw_deg) - d.screw_tap_diameter / 2 - d.key_undercut_width / 2
    undercut = (d.key_undercut_width - d.key_width) / 2
    ramp_angle = math.degrees(math.atan2(d.notch_depth, d.slot_ramp_length))
    fitted = [Rot(Z=slot_angle_deg(s, d)) * shim for s in slots]
    shim_ring = sum(overlap_volume(ring, s) for s in fitted)
    shim_plate = sum(overlap_volume(plate, s) for s in fitted)
    plate_ring = overlap_volume(ring, plate)
    checks = [
        ("Ring is a valid solid", ring.is_valid, ""),
        ("Shim is a valid solid", shim.is_valid, ""),
        ("Cover plate is a valid solid", plate.is_valid, ""),
        (f"Metal between slots at floor >= {MIN_LIGAMENT_MM} mm", ligament >= MIN_LIGAMENT_MM, f"{ligament:.2f} mm"),
        (f"Wall under shim keyway >= {MIN_WALL_MM} mm", floor_wall >= MIN_WALL_MM, f"{floor_wall:.2f} mm"),
        ("Screw holes clear the shim keyways", screw_wall > 0, f"{screw_wall:.2f} mm"),
        ("Keyway holds shim radially", undercut > d.shim_side_clearance, f"{undercut:.2f} mm undercut per side"),
        ("Keyway is narrower than the pawl tip", d.key_width < 3.0, f"{d.key_width:.2f} mm"),
        ("Return ramp is climbable", ramp_angle <= 45.0, f"{ramp_angle:.1f} deg"),
        ("Shims do not hit the ring", shim_ring < 1e-6, f"{shim_ring:.6f} mm3"),
        ("Shims do not hit the plate", shim_plate < 1e-6, f"{shim_plate:.6f} mm3"),
        ("Plate does not hit the ring", plate_ring < 1e-6, f"{plate_ring:.6f} mm3"),
    ]
    lines = [f"{'PASS' if ok else 'FAIL'}  {name}" + (f" ({detail})" if detail else "") for name, ok, detail in checks]
    return lines, all(ok for _, ok, _ in checks)


def export_rotor(rotor: str, d: RingDimensions, shim: object) -> bool:
    slots = slot_letters(rotor)
    stock = ROTORS[rotor][1]
    ring = build_ring(d, slots)
    plate = build_cover_plate(d, slots)
    check_lines, passed = geometry_checks(d, slots, ring, shim, plate)

    export_step(ring, OUTPUT_DIR / f"ring_{rotor}.step")
    export_stl(ring, OUTPUT_DIR / f"ring_{rotor}.stl")
    export_step(plate, OUTPUT_DIR / f"cover_plate_{rotor}.step")
    export_stl(plate, OUTPUT_DIR / f"cover_plate_{rotor}.stl")

    shimmed = [s for s in slots if s != stock][1:6:3]
    assembly = Compound(children=[ring, plate, *[Rot(Z=slot_angle_deg(s, d)) * shim for s in shimmed]])
    export_step(assembly, OUTPUT_DIR / f"assembly_{rotor}_example.step")

    report = [
        f"Rotor {rotor}: stock notch {stock}, slots at window letters {slots}",
        f"Physical slot offset: window letter + {d.pawl_offset_letters} on the ring",
        f"Example assembly: shims at {''.join(shimmed)}, leaving {len(slots) - len(shimmed)} open",
        f"To match the original rotor: shim every slot except {stock}",
        "",
        *check_lines,
        "",
        *stepping_summary(slots),
        "",
    ]
    (OUTPUT_DIR / f"report_{rotor}.txt").write_text("\n".join(report), encoding="utf-8")
    print("\n".join(report), flush=True)
    return passed


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--rotors", nargs="+", default=["I"], choices=["I", "II", "III", "IV", "V"])
    args = parser.parse_args()

    OUTPUT_DIR.mkdir(exist_ok=True)
    d = RingDimensions()
    shim = build_shim(d)
    print(f"Shim volume {shim.volume:.1f} mm3", flush=True)
    origin_shim = Pos(-(d.floor_radius + d.track_radius) / 2, 0, -d.letter_width) * shim
    export_step(origin_shim, OUTPUT_DIR / "shim.step")
    export_stl(origin_shim, OUTPUT_DIR / "shim.stl")
    coupon = build_fit_coupon(d)
    export_step(coupon, OUTPUT_DIR / "fit_coupon.step")
    export_stl(coupon, OUTPUT_DIR / "fit_coupon.stl")

    results = [export_rotor(rotor, d, shim) for rotor in args.rotors]
    return 0 if all(results) else 1


if __name__ == "__main__":
    raise SystemExit(main())
