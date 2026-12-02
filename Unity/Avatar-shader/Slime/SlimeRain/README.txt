WaterHit
========

Water that lands on a VRChat avatar, runs down the skin, soaks into clothes, crosses onto neighbouring surfaces and
drips off undersides. No scripts or colliders at runtime. PC only.

Install: Tools > AstraAva > WaterHit Installer, pick the avatar root, press Install / Update.
The avatar gets 'Shower' and 'Water Shooter' menu toggles (off by default).

Needs
-----
- lilToon (2.3.x). Skin and clothes must use the included shader 'lilToonSlime / Slime Transparent'.
- VRCFury for the menu toggles (optional: without it, hook up the generated toggle clips yourself).

Optional: Skin Touch
--------------------
Tick 'Also set up Skin Touch' in the installer. This needs VRChat SDK 3.10.6 or newer and NDMF.
Skin Touch by DocMe is included in Assets/DocMe/SkinTouch, unchanged, under its own license
(Assets/DocMe/SkinTouch/LICENSE.txt). Credit: Skin Touch by DocMe, https://docme.booth.pm
'SkinTouchProperties.lilblock' in the slime shader folder is a copy of DocMe's lilToon property list:
copy it again after updating Skin Touch.

Settings
--------
Flow: Water.mat. Nozzles: Marker_*.mat and Stream_*.mat. All in Assets/SlimeRain/Generated/<avatar>/WaterHitProbe.
Look (colour, bead height, gloss): the WaterHit section of each slime material.
