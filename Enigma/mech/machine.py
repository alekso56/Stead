#!/usr/bin/env python3
"""Parametric layout of an Enigma M4 replica built around the settable notch ring.

Needs build123d (pip install -r requirements.txt). Run from this folder:
    python machine.py

World axes: X to the operator's right, Y away from the operator, Z up. Rotor
parts are modelled in the ring's local frame (+Z towards the machine's left).

Springs are drawn as solid envelopes (outer diameter and length), not coils.
Wiring is not modelled.
"""
from __future__ import annotations

import math
import random
from dataclasses import dataclass
from pathlib import Path

from build123d import (
    Align,
    Box,
    Compound,
    Cylinder,
    Location,
    Pos,
    Rot,
    Vector,
    export_step,
    export_stl,
)

from notch_ring import (  # also puts the parent folder, with enigma_m4, on the import path
    OUTPUT_DIR,
    Z_MIN,
    RingDimensions,
    annulus,
    build_ring,
    prism,
    slot_letters,
)
from enigma_m4 import letter, notch_set, step  # noqa: E402
from motion import simulate_presses  # noqa: E402

PITCH_DEG = 360 / 26
KEY_ROWS = ("QWERTZUIO", "ASDFGHJK", "PYXCVBNML")
KEY_ROW_Y = (88.0, 58.0, 28.0)
LAMP_ROW_Y = (140.0, 120.0, 100.0)
ROW_X_START = (-120.0, -105.0, -112.5)  # distinct offsets keep all 26 levers side by side
KEY_PITCH = 30.0
PLUG_ROW_Z = (86.0, 62.0, 38.0)
LINK_X = (82.5, -97.5)  # the only lever-free gaps near the frames
LAMP_POST_POSITIONS = ((-127.5, 104.0), (-127.5, 144.0), (112.5, 104.0), (112.5, 144.0))
MAIN_SPRING_X = (-45.0, 45.0)
DEMO_ROTORS = ("I", "II", "III")  # left, middle, right
STATIC_PRESSES = 40000
MOTION_PRESSES = 800
Z_CENTER_ALIGN = (Align.CENTER, Align.CENTER, Align.CENTER)

# Force estimate inputs. These are engineering guesses, not measurements.
CONTACT_PIN_FORCE_N = 0.3
CONTACT_FRICTION = 0.25
DETENT_FORCE_N = 3.0
DETENT_RAMP_TANGENT = 0.6
MAIN_SPRING_PRELOAD_N = 8.0
KEY_SPRING_FORCE_N = 1.0


@dataclass(frozen=True)
class MachineLayout:
    """Sizes in mm. Everything here is ASSUMED until checked against a real machine."""

    ratchet_width: float = 6.0
    ratchet_tip_radius: float = 46.0
    ratchet_root_radius: float = 42.5
    ratchet_lead_deg: float = 2.3  # drive face sits this far ahead of the pawl
    thumb_width: float = 5.0
    thumb_radius: float = 52.0
    knurl_radius: float = 1.6
    spindle_diameter: float = 8.0
    spindle_clearance: float = 0.2
    contact_circle_radius: float = 31.0
    contact_hole_diameter: float = 3.0
    contact_pin_diameter: float = 2.8
    cavity_inner_radius: float = 12.0
    cavity_outer_radius: float = 35.0
    stack_gap: float = 0.5
    entry_width: float = 18.0
    collar_inner_z: float = -2.0  # keeps pawl spacing the same as between rotors
    collar_width: float = 6.0
    groove_margin_deg: float = 3.0
    greek_width: float = 16.0
    reflector_width: float = 12.0
    reflector_radius: float = 44.0

    catch_radius: float = 43.0
    catch_pocket_radius: float = 1.25
    catch_pin_radius: float = 1.2

    prong_tangent_width: float = 3.0
    prong_axial_width: float = 5.0
    prong_chamfer: float = 0.6
    bridge_clearance: float = 0.5
    bridge_height: float = 4.5
    arm_axial_width: float = 5.0
    arm_width: float = 6.0
    pawl_pivot_radial: float = 46.0
    pawl_pivot_tangent: float = 34.0
    pawl_pin_diameter: float = 4.0
    pawl_boss_radius: float = 6.0
    ride_clearance: float = 0.1
    pawl_spring_tangent: float = 14.0
    pawl_spring_radius: float = 3.5
    spring_bar_inner_radius: float = 64.0
    spring_bar_size: float = 6.0
    yoke_thickness: float = 4.0
    yoke_arm_width: float = 12.0
    yoke_hole_radius: float = 6.2
    sleeve_radius: float = 6.0
    crank_radius: float = 20.0
    crank_below_horizontal_deg: float = 20.0
    crank_pin_radius: float = 2.0
    stop_pin_radius: float = 1.5
    stop_pin_radial: float = 14.0
    stop_clearance: float = 0.1
    frame_thickness: float = 6.0
    frame_front_y: float = 192.0  # the crank pin reaches y = 190.4 at the end of the stroke
    frame_back_y: float = 220.0
    clamp_spring_length: float = 18.0
    clamp_spring_radius: float = 7.0

    detent_letters_from_top: float = -7.5  # lands in a knurl notch when a letter is at the window
    detent_rod_radius: float = 1.5
    detent_spring_start: float = 56.0
    detent_rail_radial: float = 68.0

    axis_y: float = 205.0
    axis_z: float = 95.0
    case_width: float = 340.0  # ASSUMED: M4 case size is not published
    case_depth: float = 280.0
    case_height: float = 160.0
    case_wall: float = 10.0
    deck_top_z: float = 110.0
    deck_thickness: float = 3.0
    hump_top_z: float = 155.0
    key_cap_radius: float = 9.0
    key_cap_top_z: float = 132.0
    key_stem_radius: float = 2.5
    key_collar_radius: float = 4.0
    key_collar_height: float = 4.0
    key_spring_radius: float = 3.8
    guide_plate_z: float = 62.0
    guide_plate_thickness: float = 3.0
    guide_plate_front_y: float = 23.0
    guide_plate_back_y: float = 98.0
    guide_hole_radius: float = 3.5
    foot_top_z: float = 38.0
    foot_bottom_z: float = 27.0
    foot_cheek_thickness: float = 1.2
    lever_z: tuple[float, float] = (30.0, 36.0)
    lever_width: float = 5.0
    drive_bar_y: float = 130.0
    drive_bar_height: float = 6.0
    drive_bar_gap: float = 0.05
    key_to_bar_ratio: float = 3.0
    main_spring_radius: float = 5.0
    lamp_bulb_radius: float = 6.0
    lamp_bulb_length: float = 15.0
    lamp_board_z: float = 87.0
    lamp_board_thickness: float = 3.0
    lamp_board_front_y: float = 92.5
    lamp_board_back_y: float = 148.0
    lamp_socket_radius: float = 7.5
    lamp_socket_height: float = 8.0
    plug_hole_diameter: float = 4.0
    plug_hole_spacing: float = 10.0
    switch_offset_y: float = 12.0

    @property
    def rotor_right_z(self) -> float:
        return -(self.ratchet_width + self.thumb_width)

    @property
    def bar_travel(self) -> float:
        return self.crank_radius * math.radians(PITCH_DEG)

    @property
    def key_stroke(self) -> float:
        return self.bar_travel * self.key_to_bar_ratio

    @property
    def pivot_radial(self) -> float:
        return self.pawl_pivot_radial + 6.0

    @property
    def spindle_bore(self) -> float:
        return (self.spindle_diameter + self.spindle_clearance) / 2

    def pawl_angle_deg(self, d: RingDimensions) -> float:
        return d.pawl_offset_letters * PITCH_DEG


@dataclass(frozen=True)
class StackPositions:
    """World X of each part's local Z=0 plane."""

    entry: float
    right: float
    middle: float
    left: float
    greek_right_end: float
    reflector_right_end: float
    half_length: float


def stack_positions(d: RingDimensions, m: MachineLayout) -> StackPositions:
    rotor_body = -m.rotor_right_z + d.total_width
    half = (m.entry_width + 3 * rotor_body + m.greek_width + m.reflector_width + 5 * m.stack_gap) / 2
    entry = half - m.entry_width
    right = entry - m.stack_gap + m.rotor_right_z
    middle = right - d.total_width - m.stack_gap + m.rotor_right_z
    left = middle - d.total_width - m.stack_gap + m.rotor_right_z
    greek_right = left - d.total_width - m.stack_gap
    reflector_right = greek_right - m.greek_width - m.stack_gap
    return StackPositions(entry, right, middle, left, greek_right, reflector_right, half)


def stack_location(x_local_zero: float, m: MachineLayout, window: int = 0) -> Location:
    """Local +Z maps to world -X and local +X to world +Z (the window at top)."""
    return Pos(x_local_zero, m.axis_y, m.axis_z) * Rot(0, -90, 0) * Rot(0, 0, -window * PITCH_DEG)


def radial_location(m: MachineLayout, angle_deg: float, radial: float, tangent: float, world_x: float) -> Location:
    """Frame at a point near the rotor axis whose +Z points radially outward."""
    return stack_location(0.0, m) * Rot(0, 0, angle_deg) * Pos(radial, tangent, -world_x) * Rot(0, 90, 0)


def ratchet_outline(m: MachineLayout) -> list[tuple[float, float]]:
    """Sawtooth: drive faces look towards +theta, because the rotor steps towards -theta."""
    points = []
    for tooth in range(26):
        tip = math.radians(tooth * PITCH_DEG - m.ratchet_lead_deg)
        root = tip + math.radians(0.1)
        points.append((m.ratchet_tip_radius * math.cos(tip), m.ratchet_tip_radius * math.sin(tip)))
        points.append((m.ratchet_root_radius * math.cos(root), m.ratchet_root_radius * math.sin(root)))
    return points


def contact_holes(m: MachineLayout, z_start: float, length: float) -> list[object]:
    hole = Pos(m.contact_circle_radius, 0, z_start) * Cylinder(m.contact_hole_diameter / 2, length, align=Z_MIN)
    return [Rot(Z=i * PITCH_DEG) * hole for i in range(26)]


def cut_knurl(body: object, radius: float, z_start: float, length: float, m: MachineLayout) -> object:
    knurl = Pos(radius, 0, z_start - 1) * Cylinder(m.knurl_radius, length + 2, align=Z_MIN)
    for i in range(26):
        body -= Rot(Z=(i + 0.5) * PITCH_DEG) * knurl
    return body


def build_rotor_core(d: RingDimensions, m: MachineLayout) -> object:
    right_z = m.rotor_right_z
    thumb_z = -m.thumb_width
    body = prism(ratchet_outline(m), right_z, m.ratchet_width)
    body += Pos(Z=thumb_z) * Cylinder(m.thumb_radius, m.thumb_width, align=Z_MIN)
    body += Cylinder(d.hub_diameter / 2, d.total_width, align=Z_MIN)
    body -= Pos(Z=right_z - 1) * Cylinder(m.spindle_bore, d.total_width - right_z + 2, align=Z_MIN)

    cavity_start = right_z + 4
    cavity_length = d.total_width - 4 - cavity_start
    body -= Pos(Z=cavity_start) * annulus(m.cavity_outer_radius, m.cavity_inner_radius, cavity_length)

    body = cut_knurl(body, m.thumb_radius, thumb_z, m.thumb_width, m)
    for hole in contact_holes(m, right_z - 1, 7) + contact_holes(m, d.total_width - 6, 7):
        body -= hole

    body -= Pos(m.catch_radius, 0, thumb_z) * Cylinder(m.catch_pocket_radius, m.thumb_width + 0.1, align=Z_MIN)
    handle_slot = [(m.catch_radius, -1.0), (m.thumb_radius + 1, -1.0), (m.thumb_radius + 1, 1.0), (m.catch_radius, 1.0)]
    body -= prism(handle_slot, -3.5, 3.6)
    return body


def build_ring_catch(m: MachineLayout) -> list[object]:
    """Spring-loaded pin locking the ring to the rotor; the handle pulls it back."""
    pin = Pos(m.catch_radius, 0, -2.5) * Cylinder(m.catch_pin_radius, 4.0, align=Z_MIN)
    handle_length = m.thumb_radius + 1.5 - m.catch_radius
    handle = Pos(m.catch_radius, 0, -2.0) * Rot(0, 90, 0) * Cylinder(0.9, handle_length, align=Z_MIN)
    return [pin, handle]


def split_rotor_core(core: object, d: RingDimensions, m: MachineLayout) -> tuple[object, object]:
    """Two halves meeting inside the wiring cavity, so the rotor can be wired."""
    split_z = (m.rotor_right_z + d.total_width) / 2
    span = d.total_width - m.rotor_right_z + 10
    keep = Pos(Z=split_z - span) * Cylinder(m.thumb_radius + 5, span, align=Z_MIN)
    return core & keep, core - keep


def build_entry_disc(d: RingDimensions, m: MachineLayout) -> object:
    """Fixed disc; its grooved collar lets the first pawl drop on every key press."""
    body_z = -m.entry_width
    collar_z = m.collar_inner_z - m.collar_width
    body = Pos(Z=body_z) * Cylinder(d.floor_radius - 1, m.entry_width, align=Z_MIN)
    body += Pos(Z=collar_z) * Cylinder(d.track_radius, m.collar_width, align=Z_MIN)
    centre = m.pawl_angle_deg(d)
    start, stop = centre - PITCH_DEG - m.groove_margin_deg, centre + m.groove_margin_deg
    steps = 24
    angles = [math.radians(start + (stop - start) * i / steps) for i in range(steps + 1)]
    outer = d.track_radius + 2
    groove = [(d.floor_radius * math.cos(a), d.floor_radius * math.sin(a)) for a in angles]
    groove += [(outer * math.cos(a), outer * math.sin(a)) for a in reversed(angles)]
    body -= prism(groove, collar_z - 1, m.collar_width + 2)
    body -= Pos(Z=body_z - 1) * Cylinder(m.spindle_bore, m.entry_width + 2, align=Z_MIN)
    for hole in contact_holes(m, -6, 7):
        body -= hole
    return body


def build_disc(radius: float, width: float, m: MachineLayout) -> object:
    return Cylinder(radius, width, align=Z_MIN) - Pos(Z=-1) * Cylinder(m.spindle_bore, width + 2, align=Z_MIN)


def build_greek_wheel(d: RingDimensions, m: MachineLayout) -> object:
    wheel = cut_knurl(build_disc(d.letter_radius, m.greek_width, m), d.letter_radius, 0.0, m.greek_width, m)
    for hole in contact_holes(m, -1, 7) + contact_holes(m, m.greek_width - 6, 7):
        wheel -= hole
    return wheel


def contact_pin(m: MachineLayout, tip_z: float, inward: float) -> object:
    """A pin whose tip is at tip_z and whose body runs towards +inward."""
    z_start = tip_z if inward > 0 else tip_z - 3.0
    return Pos(m.contact_circle_radius, 0, z_start) * Cylinder(m.contact_pin_diameter / 2, 3.0, align=Z_MIN)


def strip(start: tuple[float, float], end: tuple[float, float], width: float) -> list[tuple[float, float]]:
    length = math.dist(start, end)
    nx, ny = -(end[1] - start[1]) / length * width / 2, (end[0] - start[0]) / length * width / 2
    return [(start[0] + nx, start[1] + ny), (end[0] + nx, end[1] + ny), (end[0] - nx, end[1] - ny), (start[0] - nx, start[1] - ny)]


def pawl_prong_centres(d: RingDimensions, m: MachineLayout) -> tuple[float, float]:
    """Axial centres (rotor-local Z) of the notch prong and the ratchet prong."""
    usable_track_centre = d.letter_width + (d.track_width - d.plate_thickness) / 2
    ratchet_centre = d.total_width + m.stack_gap + m.ratchet_width / 2
    return usable_track_centre, ratchet_centre


def pawl_arm_centre_z(d: RingDimensions, m: MachineLayout) -> float:
    return sum(pawl_prong_centres(d, m)) / 2


def build_pawl(d: RingDimensions, m: MachineLayout) -> object:
    """Pawl at rotor angle 0, dropped to the slot floor.

    It is forked because the cover plate is as tall as the rim: a single nose
    spanning both tracks could never drop into a slot. The chamfered +tangent
    corner climbs the slot ramp and the ratchet ramp on the return stroke.
    """
    notch_centre, ratchet_centre = pawl_prong_centres(d, m)
    half_t = m.prong_tangent_width / 2
    half_z = m.prong_axial_width / 2
    floor = d.floor_radius
    bridge_bottom = d.track_radius + m.bridge_clearance
    bridge_top = bridge_bottom + m.bridge_height
    top = bridge_bottom + 0.1
    prong = [(floor, -half_t), (top, -half_t), (top, half_t), (floor + m.prong_chamfer, half_t), (floor, half_t - m.prong_chamfer)]
    pawl = prism(prong, notch_centre - half_z, m.prong_axial_width)
    pawl += prism(prong, ratchet_centre - half_z, m.prong_axial_width)
    bridge = [(bridge_bottom, half_t + 0.5), (bridge_top, half_t + 0.5), (bridge_top, -half_t - 0.5), (bridge_bottom, -half_t - 0.5)]
    pawl += prism(bridge, notch_centre - half_z, ratchet_centre - notch_centre + m.prong_axial_width)
    arm_z = pawl_arm_centre_z(d, m) - m.arm_axial_width / 2
    arm_start = (bridge_bottom + m.arm_width / 2, 0.0)  # underside must stay above the plate when dropped
    arm_end = (m.pivot_radial, m.pawl_pivot_tangent)
    pawl += prism(strip(arm_start, arm_end, m.arm_width), arm_z, m.arm_axial_width)
    pivot = Pos(m.pivot_radial, m.pawl_pivot_tangent, arm_z)
    pawl += pivot * Cylinder(m.pawl_boss_radius, m.arm_axial_width, align=Z_MIN)
    pawl -= pivot * Pos(Z=-1) * Cylinder(m.pawl_pin_diameter / 2, m.arm_axial_width + 2, align=Z_MIN)
    return pawl


def pawl_location(anchor_x: float, d: RingDimensions, m: MachineLayout, lift: float) -> Location:
    """Pawl pose: `lift` swings it about its pivot, away from the slot floor."""
    pivot_r = m.pivot_radial
    tangent = m.pawl_pivot_tangent
    swing_deg = math.degrees(lift / tangent)
    around_pivot = Pos(pivot_r, tangent, 0) * Rot(Z=swing_deg) * Pos(-pivot_r, -tangent, 0)
    return stack_location(anchor_x, m) * Rot(Z=m.pawl_angle_deg(d)) * around_pivot


def pawl_arm_top(d: RingDimensions, m: MachineLayout, lift: float) -> float:
    """Radius of the arm's outer face above the pawl spring seat."""
    start_r = d.track_radius + m.bridge_clearance + m.arm_width / 2
    fraction = m.pawl_spring_tangent / m.pawl_pivot_tangent
    centre = start_r + (m.pivot_radial - start_r) * fraction
    return centre + m.arm_width / 2 + lift * (1 - fraction)


def world_yz(m: MachineLayout, angle_deg: float, radial: float, tangent: float) -> tuple[float, float]:
    a = math.radians(angle_deg)
    local_x = radial * math.cos(a) - tangent * math.sin(a)
    local_y = radial * math.sin(a) + tangent * math.cos(a)
    return m.axis_y + local_y, m.axis_z + local_x


def prism_along_x(section: list[tuple[float, float]], x_start: float, length: float) -> object:
    """Extrude a (Y, Z) outline along world +X."""
    solid = prism([(-z, y) for y, z in section], 0.0, length)  # Rot Y+90 sends local +X to world -Z
    return Pos(x_start, 0, 0) * Rot(0, 90, 0) * solid


def x_cylinder(radius: float, x_start: float, length: float, y: float, z: float) -> object:
    return Pos(x_start, y, z) * Rot(0, 90, 0) * Cylinder(radius, length, align=Z_MIN)


def x_annulus(outer: float, inner: float, x_start: float, length: float, y: float, z: float) -> object:
    return Pos(x_start, y, z) * Rot(0, 90, 0) * annulus(outer, inner, length)


def crank_local(m: MachineLayout) -> tuple[float, float]:
    drop = math.radians(m.crank_below_horizontal_deg)
    return (-m.crank_radius * math.sin(drop), -m.crank_radius * math.cos(drop))


def rotated_local(point: tuple[float, float], degrees: float) -> tuple[float, float]:
    a = math.radians(degrees)
    return (point[0] * math.cos(a) - point[1] * math.sin(a), point[0] * math.sin(a) + point[1] * math.cos(a))


def build_stepping_drive(d: RingDimensions, m: MachineLayout, s: StackPositions) -> dict[str, list[object]]:
    angle = m.pawl_angle_deg(d)
    pin = world_yz(m, angle, m.pivot_radial, m.pawl_pivot_tangent)
    bar_mid_radial = m.spring_bar_inner_radius + m.spring_bar_size / 2
    bar_point = world_yz(m, angle, bar_mid_radial, m.pawl_spring_tangent)
    axis = (m.axis_y, m.axis_z)
    crank_l = crank_local(m)
    crank = (m.axis_y + crank_l[1], m.axis_z + crank_l[0])
    half = s.half_length
    yoke_right_x = half + m.stack_gap
    yoke_left_x = -half - m.stack_gap - m.yoke_thickness
    yokes = []
    for x in (yoke_right_x, yoke_left_x):
        plate = prism_along_x(strip(axis, pin, m.yoke_arm_width), x, m.yoke_thickness)
        plate += prism_along_x(strip(axis, crank, m.yoke_arm_width), x, m.yoke_thickness)
        plate += prism_along_x(strip(pin, bar_point, 8.0), x, m.yoke_thickness)
        plate -= x_cylinder(m.yoke_hole_radius, x - 1, m.yoke_thickness + 2, *axis)
        yokes.append(plate)
    span = 2 * (half + m.stack_gap + m.yoke_thickness)
    pin_rod = x_cylinder(m.pawl_pin_diameter / 2, -span / 2, span, *pin)
    half_bar = m.spring_bar_size / 2
    bar_corners = [world_yz(m, angle, bar_mid_radial + r, m.pawl_spring_tangent + t) for r, t in ((-half_bar, -half_bar), (-half_bar, half_bar), (half_bar, half_bar), (half_bar, -half_bar))]
    spring_bar = prism_along_x(bar_corners, -span / 2, span)

    frame_inner = half + m.stack_gap + m.yoke_thickness + m.stack_gap
    frame_top = m.axis_z + 14
    front = m.frame_front_y
    frame_section = [
        (front, m.case_wall), (front, 72.0), (135.0, 72.0), (135.0, 84.0), (176.0, 78.0), (front, 78.0),
        (front, frame_top), (m.frame_back_y, frame_top), (m.frame_back_y, m.case_wall),
    ]
    frames = []
    spindle_hole = m.spindle_diameter / 2 + 0.1
    for x in (frame_inner, -frame_inner - m.frame_thickness):
        frame = prism_along_x(frame_section, x, m.frame_thickness)
        frame -= x_cylinder(spindle_hole, x - 1, m.frame_thickness + 2, *axis)
        frames.append(frame)

    right_outer = frame_inner + m.frame_thickness
    nut_x = right_outer + m.clamp_spring_length
    spindle_start = -right_outer
    spindle = x_cylinder(m.spindle_diameter / 2, spindle_start, nut_x + 4 - spindle_start, *axis)
    nut = x_annulus(m.clamp_spring_radius, m.spindle_diameter / 2, nut_x, 4.0, *axis)
    sleeve = x_annulus(m.sleeve_radius, m.spindle_diameter / 2, half, frame_inner - half, *axis)
    collar = x_annulus(m.sleeve_radius, m.spindle_diameter / 2, -half - m.stack_gap - m.yoke_thickness, m.stack_gap + m.yoke_thickness, *axis)
    clamp_spring = x_annulus(m.clamp_spring_radius, m.clamp_spring_radius - 1.5, right_outer, m.clamp_spring_length, *axis)

    u_len = math.hypot(*crank_l)
    u = (crank_l[0] / u_len, crank_l[1] / u_len)
    n = (-u[1], u[0])  # +theta side of the crank
    offset = m.yoke_arm_width / 2 + m.stop_pin_radius + m.stop_clearance
    rest_stop = (m.stop_pin_radial * u[0] + offset * n[0], m.stop_pin_radial * u[1] + offset * n[1])
    forward_stop = rotated_local((m.stop_pin_radial * u[0] - offset * n[0], m.stop_pin_radial * u[1] - offset * n[1]), -PITCH_DEG)
    stops = [x_cylinder(m.stop_pin_radius, yoke_right_x, frame_inner - yoke_right_x, m.axis_y + p[1], m.axis_z + p[0]) for p in (rest_stop, forward_stop)]

    bar_top = m.lever_z[0] - m.drive_bar_gap
    bar_mid_z = bar_top - m.drive_bar_height / 2
    bar_half = KEY_PITCH * 4.5
    drive_bar = Pos(0, m.drive_bar_y, bar_mid_z) * Box(2 * bar_half, 5, m.drive_bar_height)
    links = [prism_along_x(strip((m.drive_bar_y, bar_mid_z), crank, 5.0), x - 1.5, 3.0) for x in LINK_X]
    crank_pins = [
        x_cylinder(m.crank_pin_radius, yoke_right_x + m.yoke_thickness, LINK_X[0] + 1.5 - (yoke_right_x + m.yoke_thickness), *crank),
        x_cylinder(m.crank_pin_radius, LINK_X[1] - 1.5, yoke_left_x - (LINK_X[1] - 1.5), *crank),
    ]
    main_springs = [Pos(x, m.drive_bar_y, m.case_wall) * annulus(m.main_spring_radius, m.main_spring_radius - 1.5, bar_mid_z - m.drive_bar_height / 2 - m.case_wall) for x in MAIN_SPRING_X]

    rail_y, rail_z = world_yz(m, m.detent_letters_from_top * PITCH_DEG, m.detent_rail_radial, 0.0)
    rail = Pos(0, rail_y, rail_z) * Box(2 * frame_inner, 6, 6)

    return {
        "yoke": [*yokes, pin_rod, spring_bar, *crank_pins],
        "yoke_parts_moving": [*yokes, pin_rod, spring_bar, *crank_pins],
        "drive": [drive_bar, *links],
        "bar": [drive_bar],
        "links": links,
        "frame": [*frames, rail],
        "frames_only": frames,
        "spindle": [spindle, nut, sleeve, collar],
        "stops": stops,
        "springs": [clamp_spring, *main_springs],
    }


def build_detents(d: RingDimensions, m: MachineLayout, s: StackPositions) -> dict[str, list[object]]:
    angle = m.detent_letters_from_top * PITCH_DEG
    rail_face = m.detent_rail_radial - 3.0
    sites = [
        (s.right + m.thumb_width / 2, m.thumb_radius),
        (s.middle + m.thumb_width / 2, m.thumb_radius),
        (s.left + m.thumb_width / 2, m.thumb_radius),
        (s.greek_right_end - m.greek_width / 2, d.letter_radius),
    ]
    tip_drop = math.sqrt(m.knurl_radius**2 - m.detent_rod_radius**2)
    rods, springs = [], []
    for x, radius in sites:
        tip = radius - tip_drop + 0.02
        rods.append(radial_location(m, angle, tip, 0.0, x) * Cylinder(m.detent_rod_radius, rail_face - tip, align=Z_MIN))
        rods.append(radial_location(m, angle, m.detent_spring_start - 1.0, 0.0, x) * Cylinder(3.0, 1.0, align=Z_MIN))
        springs.append(radial_location(m, angle, m.detent_spring_start, 0.0, x) * annulus(3.0, m.detent_rod_radius + 0.05, rail_face - m.detent_spring_start))
    return {"rods": rods, "springs": springs}


def lever_pivot_y(key_y: float, m: MachineLayout) -> float:
    """Pivot position that gives every key row the same stroke."""
    r = m.key_to_bar_ratio
    return (r * m.drive_bar_y - key_y) / (r - 1)


def key_xy() -> list[tuple[str, float, float, float, float, float]]:
    """letter, x, key y, lamp y, plug z, row index."""
    sites = []
    for row_index, row in enumerate(KEY_ROWS):
        for i, ch in enumerate(row):
            sites.append((ch, ROW_X_START[row_index] + i * KEY_PITCH, KEY_ROW_Y[row_index], LAMP_ROW_Y[row_index], PLUG_ROW_Z[row_index], row_index))
    return sites


def build_keyboard_and_lamps(m: MachineLayout) -> dict[str, list[object]]:
    keys, front_row_keys, levers, lamps, sockets, plug_blocks, switches, springs = [], [], [], [], [], [], [], []
    guide_length = m.guide_plate_back_y - m.guide_plate_front_y
    guide_width = m.case_width - 2 * m.case_wall
    guide = Pos(0, (m.guide_plate_front_y + m.guide_plate_back_y) / 2, m.guide_plate_z + m.guide_plate_thickness / 2) * Box(guide_width, guide_length, m.guide_plate_thickness)
    board_length = m.lamp_board_back_y - m.lamp_board_front_y
    board = Pos(0, (m.lamp_board_front_y + m.lamp_board_back_y) / 2, m.lamp_board_z + m.lamp_board_thickness / 2) * Box(280, board_length, m.lamp_board_thickness)
    posts = [Pos(x, y, m.case_wall) * Cylinder(3.0, m.lamp_board_z - m.case_wall, align=Z_MIN) for x, y in LAMP_POST_POSITIONS]
    lever_height = m.lever_z[1] - m.lever_z[0]
    spring_base = m.guide_plate_z + m.guide_plate_thickness
    collar_bottom = m.deck_top_z - m.deck_thickness - m.key_collar_height - 0.05

    for ch, x, key_y, lamp_y, plug_z, row in key_xy():
        guide -= Pos(x, key_y, m.guide_plate_z - 1) * Cylinder(m.guide_hole_radius, m.guide_plate_thickness + 2, align=Z_MIN)
        pivot_y = lever_pivot_y(key_y, m)
        cap_bottom = m.key_cap_top_z - 6
        cheek_x = m.lever_width / 2 + 0.05 + m.foot_cheek_thickness / 2
        parts = [
            Pos(x, key_y, m.foot_top_z) * Cylinder(m.key_stem_radius, cap_bottom - m.foot_top_z, align=Z_MIN),
            Pos(x, key_y, cap_bottom) * Cylinder(m.key_cap_radius, 6, align=Z_MIN),
            Pos(x, key_y, collar_bottom) * (Cylinder(m.key_collar_radius, m.key_collar_height, align=Z_MIN) - Cylinder(m.key_stem_radius, m.key_collar_height, align=Z_MIN)),
            Pos(x, key_y, (m.lever_z[1] + 0.05 + m.foot_top_z) / 2) * Box(m.lever_width + 2 * (0.05 + m.foot_cheek_thickness), 8, m.foot_top_z - m.lever_z[1] - 0.05),
            Pos(x - cheek_x, key_y, (m.foot_bottom_z + m.foot_top_z) / 2) * Box(m.foot_cheek_thickness, 8, m.foot_top_z - m.foot_bottom_z),
            Pos(x + cheek_x, key_y, (m.foot_bottom_z + m.foot_top_z) / 2) * Box(m.foot_cheek_thickness, 8, m.foot_top_z - m.foot_bottom_z),
        ]
        keys += parts
        if row == 0:
            front_row_keys += parts[1:3]
        springs.append(Pos(x, key_y, spring_base) * annulus(m.key_spring_radius, m.key_stem_radius + 0.05, collar_bottom - spring_base))

        lever_length = pivot_y - key_y + 8
        levers.append(Pos(x, key_y - 4 + lever_length / 2, m.lever_z[0] + lever_height / 2) * Box(m.lever_width, lever_length, lever_height))
        levers.append(Pos(x, pivot_y, (m.case_wall + m.lever_z[0]) / 2) * Box(m.lever_width + 2, 8, m.lever_z[0] - m.case_wall))

        lamps.append(Pos(x, lamp_y, m.deck_top_z - m.lamp_bulb_length) * Cylinder(m.lamp_bulb_radius, m.lamp_bulb_length, align=Z_MIN))
        sockets.append(Pos(x, lamp_y, m.lamp_board_z + m.lamp_board_thickness) * annulus(m.lamp_socket_radius, m.lamp_bulb_radius + 0.05, m.lamp_socket_height))
        plug_blocks.append(Pos(x, 16.0, plug_z) * Box(20, 11.9, 8))
        switches.append(Pos(x, key_y + m.switch_offset_y, m.case_wall + 2) * Box(6, 8, 4))
    return {
        "key": keys, "front_row_keys": front_row_keys, "lever": levers, "lamp": lamps,
        "lamp_sockets": sockets, "lamp_board": [board], "lamp_posts": posts,
        "guide": [guide], "plug_blocks": plug_blocks, "switches": switches, "springs": springs,
    }


def build_case(d: RingDimensions, m: MachineLayout, s: StackPositions) -> dict[str, object]:
    w, depth, h, wall = m.case_width, m.case_depth, m.case_height, m.case_wall
    case = Pos(0, depth / 2, h / 2) * Box(w, depth, h)
    case -= Pos(0, depth / 2, h / 2 + wall) * Box(w - 2 * wall, depth - 2 * wall, h)
    plug_cut = Rot(90, 0, 0) * Cylinder(m.plug_hole_diameter / 2, 2 * wall + 2, align=Z_CENTER_ALIGN)
    for ch, x, key_y, lamp_y, plug_z, row in key_xy():
        for side in (-1, 1):
            case -= Pos(x + side * m.plug_hole_spacing / 2, wall / 2, plug_z) * plug_cut

    deck = Pos(0, depth / 2, m.deck_top_z - m.deck_thickness / 2) * Box(w - 2 * wall, depth - 2 * wall, m.deck_thickness)
    bay_half = s.half_length + 16
    bay_front, bay_back = 150.0, depth - wall - 4
    deck -= Pos(0, (bay_front + bay_back) / 2, m.deck_top_z) * Box(2 * bay_half, bay_back - bay_front, 20)
    for ch, x, key_y, lamp_y, plug_z, row in key_xy():
        deck -= Pos(x, key_y, m.deck_top_z - 5) * Cylinder(m.guide_hole_radius, 10, align=Z_MIN)
        deck -= Pos(x, lamp_y, m.deck_top_z - 5) * Cylinder(m.lamp_bulb_radius + 1, 10, align=Z_MIN)

    hump_centre = (0, (bay_front + bay_back) / 2, (m.deck_top_z + m.hump_top_z) / 2)
    hump_size = (2 * bay_half + 6, bay_back - bay_front + 6, m.hump_top_z - m.deck_top_z)
    hump = Pos(*hump_centre) * Box(*hump_size)
    hump -= Pos(hump_centre[0], hump_centre[1], hump_centre[2] - 3) * Box(hump_size[0] - 6, hump_size[1] - 6, hump_size[2])
    window_xs = [x - d.letter_width / 2 for x in (s.right, s.middle, s.left)] + [s.greek_right_end - m.greek_width / 2]
    for x in window_xs:
        hump -= Pos(x, m.axis_y, m.hump_top_z) * Box(12, 14, 12)

    battery = Pos(-(w / 2 - wall - 40), 205, wall + 33.5) * Box(62, 22, 67)  # flat 4.5 V (3R12) cell
    return {"case": case, "deck": deck, "hump": hump, "battery": battery}


def static_sense_check(rings: dict[str, object], d: RingDimensions, m: MachineLayout, s: StackPositions) -> tuple[bool, str]:
    """Probe the ring solids where each pawl really sits and compare with the cipher logic."""
    probe_radius = (d.floor_radius + d.track_radius) / 2
    notch_z, _ = pawl_prong_centres(d, m)
    y, z = world_yz(m, m.pawl_angle_deg(d), probe_radius, 0.0)

    def open_positions(name: str, anchor: float) -> list[bool]:
        solid = rings[name].solids()[0]
        probe_x = anchor - notch_z
        return [
            not solid.is_inside((stack_location(anchor, m, window).inverse() * Location(Vector(probe_x, y, z))).position)
            for window in range(26)
        ]

    right_open = open_positions("right", s.right)
    middle_open = open_positions("middle", s.middle)
    right_expected = slot_letters(DEMO_ROTORS[2])
    middle_expected = slot_letters(DEMO_ROTORS[1])
    right_letters = "".join(letter(i) for i, v in enumerate(right_open) if v)
    middle_letters = "".join(letter(i) for i, v in enumerate(middle_open) if v)
    if right_letters != right_expected or middle_letters != middle_expected:
        return False, f"sensed slots {right_letters}/{middle_letters}, expected {right_expected}/{middle_expected}"

    rng = random.Random(264)
    right_set, middle_set = notch_set(right_expected), notch_set(middle_expected)
    left_w, middle_w, right_w = rng.randrange(26), rng.randrange(26), rng.randrange(26)
    for press in range(STATIC_PRESSES):
        second = right_open[right_w]
        third = middle_open[middle_w]
        physical = ((left_w + third) % 26, (middle_w + (second or third)) % 26, (right_w + 1) % 26)
        logical = step(left_w, middle_w, right_w, middle_set, right_set)
        if physical != logical:
            return False, f"press {press}: pawls give {physical}, cipher logic gives {logical}"
        left_w, middle_w, right_w = physical
    return True, f"{STATIC_PRESSES} presses identical; pawls sense {right_letters} and {middle_letters}"


def overlap(first: list[object], second: list[object]) -> float:
    total = 0.0
    for a in first:
        a_box = a.bounding_box()
        for b in second:
            b_box = b.bounding_box()
            if (a_box.max.X < b_box.min.X or b_box.max.X < a_box.min.X
                    or a_box.max.Y < b_box.min.Y or b_box.max.Y < a_box.min.Y
                    or a_box.max.Z < b_box.min.Z or b_box.max.Z < a_box.min.Z):
                continue
            common = a.intersect(b)
            if common is None:
                continue
            shapes = common if isinstance(common, list) else [common]
            total += sum(shape.volume for shape in shapes)
    return total


def force_estimate(m: MachineLayout) -> list[str]:
    interface = 26 * CONTACT_PIN_FORCE_N * CONTACT_FRICTION * m.contact_circle_radius
    sliding_interfaces = 2
    detents = 3 * DETENT_FORCE_N * DETENT_RAMP_TANGENT * m.thumb_radius
    torque = sliding_interfaces * interface + detents
    bar_force = torque / m.crank_radius + MAIN_SPRING_PRELOAD_N
    key_force = bar_force / m.key_to_bar_ratio + KEY_SPRING_FORCE_N
    return [
        "Force estimate (guessed inputs, worst case all three rotors stepping):",
        f"  contact friction {sliding_interfaces * interface:.0f} N*mm + detents {detents:.0f} N*mm = {torque:.0f} N*mm at the spindle",
        f"  bar force {bar_force:.1f} N, key force about {key_force:.1f} N",
    ]


def main() -> int:
    OUTPUT_DIR.mkdir(exist_ok=True)
    d, m = RingDimensions(), MachineLayout()
    s = stack_positions(d, m)

    core = build_rotor_core(d, m)
    core_right, core_left = split_rotor_core(core, d, m)
    entry = build_entry_disc(d, m)
    pawl = build_pawl(d, m)
    greek_wheel = build_greek_wheel(d, m)
    rings = {
        "left": build_ring(d, slot_letters(DEMO_ROTORS[0])),
        "middle": build_ring(d, slot_letters(DEMO_ROTORS[1])),
        "right": build_ring(d, slot_letters(DEMO_ROTORS[2])),
    }
    anchors = {"left": s.left, "middle": s.middle, "right": s.right}

    placed_rings = {name: stack_location(anchors[name], m) * ring for name, ring in rings.items()}
    placed_cores = {name: stack_location(anchors[name], m) * core for name in rings}
    greek = Pos(s.greek_right_end, m.axis_y, m.axis_z) * Rot(0, -90, 0) * greek_wheel
    reflector = Pos(s.reflector_right_end, m.axis_y, m.axis_z) * Rot(0, -90, 0) * build_disc(m.reflector_radius, m.reflector_width, m)
    placed_entry = stack_location(s.entry, m) * entry

    entry_pawl_anchor = s.right + d.total_width + m.stack_gap - m.rotor_right_z
    riding_lift = d.notch_depth + m.ride_clearance
    pawl_states = [(entry_pawl_anchor, m.ride_clearance), (s.right, riding_lift), (s.middle, riding_lift)]
    placed_pawls = [pawl_location(anchor, d, m, lift) * pawl for anchor, lift in pawl_states]
    pawl_springs = []
    arm_centre = pawl_arm_centre_z(d, m)
    for anchor, lift in pawl_states:
        low = pawl_arm_top(d, m, lift) + 0.05
        seat = radial_location(m, m.pawl_angle_deg(d), low, m.pawl_spring_tangent, anchor - arm_centre)
        pawl_springs.append(seat * annulus(m.pawl_spring_radius, m.pawl_spring_radius - 1.2, m.spring_bar_inner_radius - low - 0.05))

    catch_parts = [stack_location(a, m) * part for a in anchors.values() for part in build_ring_catch(m)]
    catch_springs = [stack_location(a, m) * (Pos(m.catch_radius, 0, -m.thumb_width) * Cylinder(m.catch_pin_radius, m.thumb_width - 2.5 - 0.02, align=Z_MIN)) for a in anchors.values()]
    tip_gap = m.stack_gap - 0.05
    contact_pins = []
    pin_template_right = [Rot(Z=i * PITCH_DEG) * contact_pin(m, m.rotor_right_z - tip_gap, 1.0) for i in range(26)]
    for a in anchors.values():
        contact_pins += [stack_location(a, m) * pin for pin in pin_template_right]
    greek_frame = Pos(s.greek_right_end, m.axis_y, m.axis_z) * Rot(0, -90, 0)
    for i in range(26):
        contact_pins.append(greek_frame * (Rot(Z=i * PITCH_DEG) * contact_pin(m, -tip_gap, 1.0)))
        contact_pins.append(greek_frame * (Rot(Z=i * PITCH_DEG) * contact_pin(m, m.greek_width + tip_gap, -1.0)))

    drive = build_stepping_drive(d, m, s)
    detents = build_detents(d, m, s)
    controls = build_keyboard_and_lamps(m)
    housing = build_case(d, m, s)

    stack = [*placed_rings.values(), *placed_cores.values(), greek, reflector, placed_entry]

    right_open = ord(slot_letters(DEMO_ROTORS[2])[0]) - ord("A")
    middle_open = ord(slot_letters(DEMO_ROTORS[1])[0]) - ord("A")
    open_stack = [
        stack_location(s.right, m, right_open) * rings["right"],
        stack_location(s.right, m, right_open) * core,
        stack_location(s.middle, m, middle_open) * rings["middle"],
        stack_location(s.middle, m, middle_open) * core,
        placed_rings["left"],
        placed_cores["left"],
    ]
    dropped_pawls = [pawl_location(s.right, d, m, m.ride_clearance) * pawl, pawl_location(s.middle, d, m, m.ride_clearance) * pawl]

    swing_end = Pos(0, m.axis_y, m.axis_z) * Rot(PITCH_DEG, 0, 0) * Pos(0, -m.axis_y, -m.axis_z)
    yoke_at_end = [swing_end * part for part in drive["yoke_parts_moving"]]
    keys_pressed = [Pos(Z=-m.key_stroke) * part for part in controls["front_row_keys"]]
    bar_pressed = [Pos(Z=-m.bar_travel) * part for part in drive["bar"]]

    key_strokes = [m.bar_travel * (lever_pivot_y(y, m) - y) / (lever_pivot_y(y, m) - m.drive_bar_y) for y in KEY_ROW_Y]
    tooth_pitch = 2 * math.pi * m.ratchet_tip_radius / 26
    prong_half = m.prong_tangent_width / 2
    lost_motion_notch = d.slot_top_width / 2 - prong_half
    lost_motion_ratchet = math.radians(m.ratchet_lead_deg) * d.floor_radius - prong_half
    rim_clear = d.track_radius - m.ratchet_tip_radius
    engagement = m.ratchet_tip_radius - d.floor_radius
    cap_clear_pressed = m.key_cap_top_z - 6 - m.key_stroke - m.deck_top_z
    bar_bottom_pressed = m.lever_z[0] - m.drive_bar_gap - m.drive_bar_height - m.bar_travel - m.case_wall

    static_ok, static_detail = static_sense_check(rings, d, m, s)
    right_slots, middle_slots = slot_letters(DEMO_ROTORS[2]), slot_letters(DEMO_ROTORS[1])
    seven_open = right_slots[:3] + right_slots[5:]
    motion_cases = [
        ("all 9 slots open on both rotors", right_slots, middle_slots),
        ("7 open on right, 1 on middle", seven_open, "E"),
        ("original notches", "V", "E"),
    ]
    motion_results = [(name, simulate_presses(d, m, r, c, MOTION_PRESSES, seed)) for seed, (name, r, c) in enumerate(motion_cases)]
    no_ramp = simulate_presses(d, m, right_slots, middle_slots, MOTION_PRESSES, 9, ramp_length=0.0)

    stack_box = Compound(children=stack).bounding_box()
    case_box = housing["case"].bounding_box()
    moving_and_supports = [
        *stack, *placed_pawls, *drive["yoke"], *drive["drive"], *drive["frame"], *drive["spindle"], *drive["springs"],
        *controls["key"], *controls["lever"], *controls["lamp"], *controls["guide"], *controls["lamp_board"], housing["battery"],
    ]
    contained = all(
        case_box.min.X < p.bounding_box().min.X and p.bounding_box().max.X < case_box.max.X
        and case_box.min.Y < p.bounding_box().min.Y and p.bounding_box().max.Y < case_box.max.Y
        and p.bounding_box().max.Z < case_box.max.Z
        for p in moving_and_supports
    )
    no_collision = {
        "Pawls riding vs rotor stack": overlap(placed_pawls, stack),
        "Pawls dropped vs rotors at open slots": overlap(dropped_pawls, open_stack),
        "Pawls vs each other": overlap(placed_pawls[:1], placed_pawls[1:]) + overlap(placed_pawls[1:2], placed_pawls[2:]),
        "Pawl springs vs rotor stack": overlap(pawl_springs, stack),
        "Yoke vs rotor stack": overlap(drive["yoke"], stack),
        "Yoke vs spindle and sleeve": overlap(drive["yoke"][:2], drive["spindle"]),
        "Yoke at end of stroke vs frames": overlap(yoke_at_end, drive["frames_only"]),
        "Yoke at rest vs stop pins": overlap(drive["yoke"][:1], drive["stops"]),
        "Yoke at end of stroke vs stop pins": overlap(yoke_at_end[:1], drive["stops"]),
        "Frames vs rotor stack": overlap(drive["frame"], stack),
        "Frames vs spindle": overlap(drive["frames_only"], drive["spindle"][:1]),
        "Detent rods vs rotor stack": overlap(detents["rods"], stack),
        "Ring catches vs rotors and rings": overlap(catch_parts, stack),
        "Levers vs rotor stack": overlap(controls["lever"], stack),
        "Levers vs drive bar": overlap(controls["lever"], drive["bar"]),
        "Links vs levers": overlap(drive["links"], controls["lever"]),
        "Links vs lamp posts": overlap(drive["links"], controls["lamp_posts"]),
        "Crank pins vs battery": overlap(drive["yoke"][-2:], [housing["battery"]]),
        "Crank pins at end of stroke vs frames": overlap(yoke_at_end[-2:], drive["frames_only"]),
        "Stems vs guide plate": overlap(controls["key"], controls["guide"]),
        "Keys vs lamp board and sockets": overlap(controls["key"], [*controls["lamp_board"], *controls["lamp_sockets"]]),
        "Pressed front keys vs lamp board and sockets": overlap(keys_pressed, [*controls["lamp_board"], *controls["lamp_sockets"]]),
        "Keys vs deck": overlap(controls["key"], [housing["deck"]]),
        "Lamps vs rotor stack": overlap(controls["lamp"], stack),
        "Lamp board vs rotor stack": overlap(controls["lamp_board"], stack),
        "Pressed bar vs main springs' floor": overlap(bar_pressed, [Pos(0, 140, m.case_wall / 2) * Box(m.case_width, 280, m.case_wall)]),
    }
    checks = [
        ("Pawl on rim clears ratchet teeth", rim_clear >= 0.5, f"{rim_clear:.2f} mm"),
        ("Pawl in slot catches a ratchet tooth", engagement >= 1.0, f"{engagement:.2f} mm"),
        ("Pawl fits the slot seat", m.prong_tangent_width < d.slot_top_width, f"{d.slot_top_width - m.prong_tangent_width:.2f} mm spare"),
        ("Fork bridge clears the cover plate when dropped", m.bridge_clearance > 0, f"{m.bridge_clearance:.2f} mm"),
        ("Tooth reached before notch wall, within 0.5 mm", 0 <= lost_motion_notch - lost_motion_ratchet <= 0.5, f"ratchet {lost_motion_ratchet:.2f} mm, notch wall {lost_motion_notch:.2f} mm"),
        ("All key rows have the same stroke", max(key_strokes) - min(key_strokes) < 0.01, f"{key_strokes[0]:.2f} mm"),
        ("Pressed key cap stays above the deck", cap_clear_pressed > 0, f"{cap_clear_pressed:.2f} mm"),
        ("Pressed drive bar stays above the floor", bar_bottom_pressed > 0, f"{bar_bottom_pressed:.2f} mm"),
        ("Rotor stack is above the levers", stack_box.min.Z > m.lever_z[1], f"{stack_box.min.Z - m.lever_z[1]:.2f} mm"),
        ("All parts fit inside the case", contained, f"case {m.case_width:.0f} x {m.case_depth:.0f} x {m.case_height:.0f} mm"),
        ("Pawls sense the right slots in the solid model", static_ok, static_detail),
        ("Motion model detects a missing ramp (self-test)", no_ramp.failure is not None, no_ramp.failure or "no failure found"),
    ]
    checks += [(f"Full press and return, {name}", r.failure is None, r.failure or f"{r.presses} presses, {r.double_steps} double steps, largest detent correction {r.largest_detent_correction:.3f} letter") for name, r in motion_results]
    checks += [(f"{name}: no collision", volume < 1e-3, f"{volume:.4f} mm3") for name, volume in no_collision.items()]

    parts = {"rotor_core_right_half": core_right, "rotor_core_left_half": core_left, "entry_disc": entry, "pawl": pawl, "greek_wheel": greek_wheel}
    for name, part in parts.items():
        export_step(part, OUTPUT_DIR / f"{name}.step")
        export_stl(part, OUTPUT_DIR / f"{name}.stl")

    groups = {
        "stack": stack, "pawls": placed_pawls, "yoke": drive["yoke"], "drive": drive["drive"],
        "frame": [*drive["frame"], *drive["spindle"], *drive["stops"]],
        "detents": [*detents["rods"], *catch_parts],
        "springs": [*drive["springs"], *detents["springs"], *controls["springs"], *pawl_springs, *catch_springs],
        "contacts": [*contact_pins, *controls["switches"], *controls["plug_blocks"]],
        "keys": controls["key"], "levers": controls["lever"], "lamps": controls["lamp"],
        "mounts": [*controls["guide"], *controls["lamp_board"], *controls["lamp_sockets"], *controls["lamp_posts"]],
        "case": [housing["case"]], "deck": [housing["deck"]], "hump": [housing["hump"]], "battery": [housing["battery"]],
    }
    assembly_parts = []
    for name, solids in groups.items():
        group = Compound(children=list(solids))
        export_stl(group, OUTPUT_DIR / f"machine_{name}.stl")
        assembly_parts.append(group)
    export_step(Compound(children=assembly_parts), OUTPUT_DIR / "machine_assembly.step")

    lines = [
        f"Stack length {2 * s.half_length:.2f} mm; tooth pitch {tooth_pitch:.2f} mm; key stroke {key_strokes[0]:.2f} mm",
        f"Pawl sense point {m.pawl_angle_deg(d):.2f} deg clockwise from the window, seen from the entry disc",
        f"Springs modelled as envelopes: {len(groups['springs'])}; contact pins: {len(contact_pins)}",
        *force_estimate(m),
        "",
        *[f"{'PASS' if ok else 'FAIL'}  {name} ({detail})" for name, ok, detail in checks],
    ]
    report = "\n".join(lines)
    (OUTPUT_DIR / "machine_report.txt").write_text(report + "\n", encoding="utf-8")
    print(report, flush=True)
    return 0 if all(ok for _, ok, _ in checks) else 1


if __name__ == "__main__":
    raise SystemExit(main())
