PEANUT BUTTER AVATAR — PC GPU FLUID PROTOTYPE

The sections after HOW IT RUNS are a history in the order the work was done. Where a later
section contradicts an earlier one, the later one is current. SMEARING ON ANY SURFACE
replaces the board-only coating; BLADE FACE CONTACT below updates the face handling.

Unity 2022.3.22f1, Built-in Render Pipeline, VRChat Avatars SDK.
The installed sample is a separate Eku Peanut Butter avatar in AstraAva:
Assets/PeanutButterAvatar/Generated/Integration/Avatar Demo.unity
The original Eku avatar, FX controller and expression assets are preserved.

USE
Open the avatar's Peanut Butter expression submenu and enable Show barrel and knife.
The barrel and board follow the left hand; the knife follows the right hand.
The installed props use half scale for hand reach, matching the recorded demo.
Keep station and knife at the same scale when resizing them.
Dip the blade into the barrel, lift slowly and wipe the underside of the blade across the
board or any other surface: world geometry, another player, your own body.
Enable Scoop from board, put the blade against the coating, sweep and lift.
Disable Scoop from board to spread again. Refill / clear board resets the simulation.
Refill also clears persistent knife impressions in the barrel.
Firmness controls plastic springs and viscosity. Oiliness controls surface gloss.
The added parameters consume 19 synced bits; the installed Eku copy totals 91/256.

INSTALL ON ANOTHER AVATAR
Import PeanutButterAvatar-BladeContact-Fixed.unitypackage into a PC Avatars SDK project.
Select a humanoid avatar, then Tools > Peanut Butter > Install Avatar Copy.
The installer creates a separate avatar and copies its FX/menu/parameter assets.
The package contains no Eku model, Eku animations, SDK, research PDFs or third-party
repository source. The local sample prefab and scene remain in AstraAva.
The installer currently supports one generated integration per project; use a fresh
folder/project for a second installation. Do not run it over an existing integration.

HOW IT RUNS
256 3D particles with density relaxation, plastic springs, viscous drag and blade
adhesion. A double-buffered 512x256 CustomRenderTexture executes two solver substeps
per rendered frame. A skinned mesh encodes the knife and station bone positions into
a 16x1 floating-point camera target. This supplies hand motion to the shader.
No Udon, custom runtime C# component, compute dispatch or external process is needed.
All supplied C# is Editor-only installation/validation code.

The bulk uses a 48-cubed density atlas. A separate 256x192 field and displaced mesh
render the thin coating. A continuous per-particle film fraction lets deposits become
3D paste again when re-scooped. Film reconstruction is an artistic approximation and
does not conserve exact rendered volume; see THICK SPREAD AND SURFACE below.

SMEAR AND ELASTICITY UPDATE
Deposits retain eight path samples, so a wipe produces a continuous swept ribbon instead
of circular stamps. The footprint follows blade-driven parcel motion and becomes thinner
as its area grows. Motion under the blade overcomes board friction; the film stops after
the blade passes. Long or repeated strokes exceed the bounded per-parcel history (roughly
0.25 m), and re-scooping is still resolved at parcel granularity, not per film texel.
The 48-cubed bulk field uses deformed particle kernels with volume-preserving ellipsoid
metrics. Shapes follow spring strain and relax over time. Blade attachment is a strongly damped
elastic tether; plastic bonds yield under pressure, and viscosity decreases under shear.
These are artistic approximations; the actual constitutive model is not calibrated.

BUTTERY CONTACT
Collision/adhesion displacement is excluded from velocity reconstruction so geometric
depenetration cannot create an artificial bounce impulse. Blade contact has zero normal
restitution and viscous tangential damping. Tool drag, plastic relaxation and film
transfer evolve over time. Very fast hand movement can still tunnel or overwhelm the
coarse particle representation. This is not a calibrated food rheology model.

SYNC AND PLATFORM LIMITS
The expression controls are synced. Knife/board poses use normal avatar hand tracking.
Every viewer integrates their own GPU state: particles, spring history and coating
textures are NOT networked. Latency, frame rate and late joining can produce different
coating patterns. Refill together to return to the same seed. This is approximate sync.

VRChat removes remote avatar cameras unless the viewer is a friend or explicitly
selects Show Avatar. Allowed remote cameras start disabled; the FX clips enable this
one. The effect cannot operate normally for a viewer whose camera has been removed.
Custom-shader/avatar safety settings also apply. PC only; no Quest shader fallback.
https://creators.vrchat.com/avatars/whitelisted-avatar-components/whitelisted-avatar-components/

The barrel and board define a local simulation workspace. Gravity is board-local;
rotating the whole station does not simulate world gravity or inertial acceleration.
Do not attach multiple copies sharing these texture assets to one avatar. Multiple
users wearing the exact same generated avatar, stereo, mirrors, client performance
and two-client behavior still require VRChat testing. No avatar upload was performed.

VALIDATION AND RESEARCH
Artifacts contains numerical test logs and actual Unity renders. The test drives only
the knife pose, not particle positions. Play mode + PeanutAvatarValidation.Start()
runs the integration path; its optional timestep argument selects the substep duration.
The test harness is local development tooling, excluded from the portable package.
Shader compilation and numerical tests do not establish a headset frame-rate guarantee.
Research/Avatar-method.txt maps the method to papers and lists departures.
Research/World-research-history.txt retains the earlier, broader literature review;
its world/Udon networking and earlier no-re-scoop limitation describe that older build.

REFERENCE TARGET
The user-provided finger indentation and reversed spoon GIFs guide the appearance and
motion: smooth folds, persistent tool marks, yielding under pressure and little rebound.
The preset limits tensile liquid pressure that otherwise rounds marks into blobs, uses
faster plastic rest-length adaptation after yielding, and stronger attachment damping.
These videos are qualitative references, not measurements used to calibrate rheology.
They and their extracted frames are excluded from the distributable package.

CREAMIER TOOTHPASTE-BASED PRESET
The current viscosity curve uses a graphical fit to Brookfield toothpaste Sample A.
This calibrates shear-thinning shape, not the whole particle solver or peanut butter.
See Research/Avatar-method.txt for values, mapping and limitations. Rendering now
uses neighborhood-smoothed, flattened kernels and gently tapered smear ribbons.
The temporary transfer ridge joins the knife load to the board coating.

FOLDS AND DENTS
The knife load now uses a thin mesh with thickness, tapered edges and a curved peel
onto the board, driven by the fluid's attached and transferring parcels. It favors
the lower long edge of the knife. This adds visible thin folds that the coarse bulk
particle surface could not resolve. It is a geometric approximation, not simulated
sheet buckling. The toothpaste curve and bulk fluid solver remain in use.
The barrel records a persistent surface constraint from the knife. Impressions no
longer vanish under smoothing; they remain until Refill. They are not automatically
healed by newly deposited material. Rendering and transfer are not volume-conserving.

THICK SPREAD AND SURFACE
The board coating is now up to 7.5 mm thick in simulation coordinates (3.75 mm at the
installed half scale) where strokes overlap, thinner along long single strokes, with
knife ridges of up to 1 mm following the stroke direction. The layer is pressed down
under the blade while the knife is over it and returns to its stroke thickness when
the knife leaves; a scraped channel is not remembered. The previous 0.9 mm film kept
about a twentieth of a knife load's volume; the thicker layer keeps well under half.
The coating is lit per pixel from its height field. Grain, roasted flecks and oil
gloss variation are stronger and stay visible to about arm's length, and the bulk
paste has a warm scattered-light term. These are appearance changes only: the
solver, the toothpaste viscosity curve and the particle count are unchanged.

THICKER, MORE COHESIVE MOTION
The toothpaste curve still sets the shape of shear thinning, but stirred paste now
keeps at least 35% of its rest viscosity instead of falling to about 2%. Plastic
bonds are stiffer (700-1300 instead of 450-900) and creep half as fast (7-4 /s
instead of 14-8 /s), and the tensile pressure limit is -9 instead of -3, so a lifted
load holds together. A cap on the per-bond correction keeps long substeps stable;
below about 100 rendered frames per second the bonds are therefore softer than set.
These are artistic values, not peanut-butter measurements.
At 120 Hz substeps the standard path lifts 41 parcels (25 before) with no invalid
states and settles to rest. At 60 Hz substeps it stays valid and lifts 30, but one
parcel keeps a 0.10 m/s residual speed; no 60 Hz log of the earlier solver exists to
say whether that is new. A deep dip dragged over the barrel rim still sheds paste.
Paste that drops past the rim or beside the board has no floor under a hand-held
station, so it returns to the top of the barrel instead of hovering at the barrel's
base. Paste that drops onto the board stays there as an unspread lump.

HEAPED KNIFE LOAD
The knife load is no longer a slab of one thickness. Its height follows the amount
of attached paste up to 50 mm in simulation coordinates (25 mm at the installed half
scale), domes down toward the blade edges, and carries irregular lumps. It is lit from
the heaped surface itself. Height still follows a bounded kernel sum of attached
parcels, so a row of parcels along the blade reads as a row of dollops, and the
rendered volume is not conserved.

SMEARING ON ANY SURFACE
The board-only coating is gone: no film texture, no board plane in the solver, no peel
from the knife load. Paste now sticks to whatever two depth cameras on the knife see.
One 64x64 camera looks out of the blade's underside over 10 x 10 cm, up to 7.6 cm away;
paste pressed between the blade and that surface sticks to it and is dragged along it.
One 128x128 camera looks straight down over 80 x 80 cm from 10 cm to 1.5 m below the
knife; loose paste that has left the knife and the station lands on what it sees.
Sizes are world metres and do not scale with the avatar.
Stuck paste is stored in world space with its surface normal and the last eight points
of the path it was dragged along, and is drawn as a ridged bead along that path. It
stays where it was put when the wearer walks away, and Scoop mode lifts it again.
Tools > Peanut Butter > Update Installed Avatar adds the cameras, the bead mesh and the
wider pose encoder to an avatar installed by an earlier version.

Limits of this approach:
Only the underside of the blade smears. Its camera starts 3 cm along the blade so the
fingers on the handle are not mistaken for a surface; the first 3 cm do not smear.
A height map knows one surface per direction. Paste rests against rims and surfaces seen
edge-on but does not stick to them, and it does not stick inside the barrel.
Paste on something that moves (another player, the wearer's own hand) stays in the air
where it was put. It drops when the knife next comes near and sees nothing behind it.
Loose paste that falls where neither camera sees a surface returns to the barrel.
Inside the station the area camera is ignored, so dropped paste there is held by the
board and barrel shapes as before and stays a loose lump.
All 256 parcels are shared: paste left in the world is missing from the barrel until
Refill. Each stuck parcel is one bead, so a smear is overlapping beads, not one sheet.
VRChat removes cameras for viewers who are not friends and have not chosen Show Avatar;
for them paste meets only the props. Each camera re-renders nearby geometry every frame.
Tested only in the Unity editor against a table, a wall and a wall that moves away
(Artifacts/AnySurfaceDemo): 23 parcels stuck to the board, 17 to the table, 12 to the
wall, none stray; 7 of the 11 left in the air dropped when the knife returned. In that
test the knife is moved directly and the avatar's own body is hidden from the depth
cameras. Nothing here has been uploaded to or run in VRChat, and whether an avatar camera
may render into a depth texture there is unconfirmed.

BLADE FACE CONTACT (2026-11-13)
Both blade faces now have separate cream layers and 64x64 depth views. The additional
view replaces the earlier underside-only restriction. There are three surface cameras
in total, plus the pose encoder camera. Butter transfers only when its own face has
surface contact; a segment through the blade metal blocks sticking, attraction and
release. Scoop targets keep the parcel on its current blade face.
For an existing installation, import this package and run Tools > Peanut Butter >
Update Blade Contact outside Play mode. New installations use Install Avatar Copy.
Nine isolated GPU fixtures passed for correct/wrong faces, a flipped blade, a wall,
avatar scale changes and edge contact. The live Unity flip-and-spread capture retained
23 stuck parcels on the board after lifting, with no invalid particle values.
These are Unity checks, not a VRChat client or network validation.

EXISTING BARREL SETUP (2026-11-14)
Select the existing jar renderer in the scene, then Tools > Peanut Butter > Use Existing
Barrel. Choose the material slot containing the jar's fill surface and click Fit to jar
top. Inspect the green disc, radius and follow bone, then Create configured avatar copy.
The fitter supports a round, upward-facing fill on a MeshRenderer or SkinnedMeshRenderer.
It identifies the largest connected jar body and a near-horizontal filled top patch.
Only those top faces are split into an additional material slot. The rest of the jar,
including geometry sharing the selected material, retains its original material.
The chosen follow bone carries a rigid round reservoir; this does not simulate arbitrary
deforming mesh interiors. Keep the station and supplied knife at the same scale.
Enable Show barrel and knife in the Peanut Butter submenu to reveal the simulated fill
and knife. The generated barrel and board are omitted in this mode. A separate volume
renders the fluid, and the source top is restored when the effect is disabled.
An inward-facing opaque lining extends the detected opening into the reservoir,
using the source rim material and UVs, so the exposed interior does not show the sky.
Each installation has its own assets under Assets/PeanutButterAvatar/Installations.
Update commands use the selected installed avatar's own asset folder.
For Tea's PB Outfit, slot 0 (Tea_PB) contains the jar's top; slot 1 (Tea_PB 1) contains
decorative butter. The fitted top is 32 triangles, about 12.6 cm in radius, following Chest.
This portable package does not include Tea's avatar, materials, or generated installation.
Re-scooping waits for wet attachment before releasing film. A blade briefly occluding
its surface camera no longer removes the film before that attachment is established.
