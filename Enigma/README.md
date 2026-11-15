# Enigma M4 notch workshop

An Enigma M4 simulator, a parametric CAD design and an interactive 3D page for a replica whose rotors take settable
turnover notches. Original M4 rotors I–V have one notch each. Here each alphabet ring gets nine slots that small shims open
or close, so the machine can step exactly like the original or with more turnovers. The rotor core, ratchet and wiring stay
stock.

![The whole replica layout with the case shown transparent](images/machine.png)

*The full layout: rotor stack at the back, stepping mechanism behind it, keyboard and lamps in front. All sizes are still
estimates.*

## What's here

| Part | What it is | Needs |
| ---- | ---------- | ----- |
| `web/m4-hakkverksted-3d.html` | A virtual M4 you can type on, with the notch rings and an animated 3D machine | A browser with WebGL and internet access |
| `enigma_m4.py` | The cipher with configurable notches, plus analysis of how often each rotor moves | Python 3.10 or newer, nothing else |
| `mech/` | The CAD model and a simulation of a full key press | `build123d` |

## The web page

Open `web/m4-hakkverksted-3d.html` in a browser. It loads Three.js and two fonts from the internet. The page itself is in
Norwegian.

- Type on your keyboard, click the on-screen keys, or click the key caps in 3D.
- Set notches by clicking letters on the two rings, by typing them, or by clicking a slot on the 3D rotors.
- The cycle length, double steps and how long the middle rotor stays still update as you change anything.
- **Spill av teksten** plays the whole text through the 3D machine.
- **Last inn ekte U-264-melding** loads a real 1942 U-boat message, which decrypts to readable German.

## Choosing how many slots to open

With one notch on the middle rotor, the right rotor keeps the full 16,900-step cycle only when the number of open slots is
odd and shares no factor with 25. The double step gives the middle rotor one free step per turn, so the right rotor only
has to drive the other 25.

| Open slots on the right rotor | Cycle | Middle rotor moves every |
| ----------------------------- | ----- | ------------------------ |
| 1 (original) | 16,900 | 25 key presses |
| 3 | 16,900 | 8.3 key presses |
| 5 | 3,380 | 5 key presses |
| **7 (recommended)** | **16,900** | **3.6 key presses** |
| 9 | 16,900 | 2.8 key presses |

Rings for rotors I–V always include the rotor's original notch, so shimming the other eight slots gives the original
behaviour. The middle rotor should have one slot open. Run `python enigma_m4.py compare` for the full table.

## The simulator

```powershell
python enigma_m4.py compare
python enigma_m4.py analyze --right ADHLPTW --middle E
python enigma_m4.py encrypt --rotors Beta,II,IV,I --reflector B --rings AAAV --start VJNA --plugs "AT BL DF GJ HM NW OP QY RZ VX" NCZWVUSXPNYMINHZXMQX
python -m unittest test_enigma_m4
```

The tests include the standard M3-compatible test vector, the double-step sequence, and the U-264 message.

## The CAD model

```powershell
cd mech
pip install -r requirements.txt
python notch_ring.py --rotors I II III IV V
python machine.py
```

Output goes to `mech/out/`: STEP and STL files for every part, a report for each ring, and `machine_report.txt` with every
check. Building takes about a minute.

![A ring with one slot shimmed and the next one open](images/slot-and-shim.png)

*A shim (blue) fitted in one slot, and an open slot to its right. The steep wall takes the drive, the ramp lets the pawl
climb out on the return stroke, and the dovetail keyway under the floor holds the shim.*

- **Rings:** nine slots per ring, a shim that slides in from the side, a cover plate with three screws, and a fit coupon
  with three clearances to print first.
- **Machine:** rotor cores in two halves for wiring, the entry disc, Greek wheel, reflector, forked pawls on a swinging
  yoke, drive bar, key levers, lamp board, case and the springs.
- **Placement detail:** the pawl senses a notch 8 letters past the window, as on a real machine, so each slot sits 8
  letters further round the ring than the letter it acts on.

![The rotor stack, forked pawls, yoke and springs](images/stepping-mechanism.png)

*The stepping mechanism. Springs are green and the rotor detents are purple.*

`machine.py` runs 41 checks: parts don't collide at rest or at the end of a stroke, the pawls sense the right slots in
the solid model, and the key, bar and yoke strokes line up. It also simulates full key presses, where the pawls push
and climb the actual slot and ratchet shapes. That simulation matched the cipher rule over 800 presses each for all slots
open, seven open, and the original notches. As a self-test it must jam on a slot without the return ramp, which it does.

## Status

This is a design study. Nothing has been built.

- **Every dimension is an estimate.** No published M4 rotor drawings were found. The values marked `ASSUMED` in
  `notch_ring.py` and `machine.py` need measuring from a real rotor and pawl before anything is cut.
- **Spring forces are guesses.** The estimate of about 10 N per key comes from guessed values. In the CAD files the
  springs are solid shapes of the right size, not coils.
- **The press simulation is simplified.** It treats the parts as rigid and ignores friction and speed.
- **Not modelled:** wiring, a quick release for changing rotors, and the small slot each key stem needs where it pins to
  its lever.
- **The 3D page doesn't read the CAD files.** It builds the parts from a copy of the dimensions, so a changed value has to
  be copied into the `CAD` constant in the page as well.

Printing a ring, a pawl and `fit_coupon` and trying them against a real pawl is the next step.

## Project layout

| File | Responsibility |
| ---- | -------------- |
| `enigma_m4.py` | Cipher, notch configuration, cycle and stepping analysis, command line |
| `test_enigma_m4.py` | Known test vectors and cycle-length rules |
| `mech/notch_ring.py` | Ring, shim, cover plate and fit coupon, with geometry checks and the shim combinations table |
| `mech/machine.py` | Rotor stack, stepping mechanism, keyboard, lamps, case, springs, and all machine checks |
| `mech/motion.py` | Full key press and return, with stepping that comes from contact between the parts |
| `web/m4-hakkverksted-3d.html` | The interactive page and 3D model |
| `images/` | Pictures for this README, rendered from the CAD output |
