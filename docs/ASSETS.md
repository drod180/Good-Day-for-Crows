# Free art and sound: a shortlist

Nothing here has been downloaded. The game today draws its models and icons in code and
works out its sound effects from sine waves and noise (`game/Sound.cs`), so it ships with no
third-party files at all. These are the packs worth pulling in next, all listed as CC0
(public domain, no credit required, commercial use allowed). Check the licence text inside
each download before committing it; a listing page is not the licence.

## Models

| Use | Pack | Why it fits | Link |
|---|---|---|---|
| Grave units | KayKit Character Pack: Skeletons | Four rigged, animated low-poly skeletons with weapons and shields. Covers thralls, grave guard, archers and the necromancer in one style. Also in the Godot asset library. | https://kaylousberg.itch.io/kaykit-skeletons |
| Crown units | KayKit Character Pack: Adventurers | Knight, mage, rogue, barbarian in the same style and rig as the skeletons, so one animation set drives both. Licence not confirmed from the listing: check the download. | https://kaylousberg.itch.io/kaykit |
| Crown units, second choice | Quaternius LowPoly Animated Knight / RPG Characters | Rigged and animated knight, wizard, ranger. | https://quaternius.itch.io/lowpoly-animated-knight |
| Horde units and the giants | Quaternius Ultimate Monsters | Fifty animated monsters (orc, goblin and troll shapes among them) with attack, walk and death. | https://sketchfab.com/3d-models/ultimate-monsters-pack-fd72e114d119488da71fe3a16f216c4f |
| Weapons, props | Quaternius LowPoly Medieval Weapons, and the rest of the collection | Swords, bows, shields and a trebuchet-sized pile of props. | https://opengameart.org/content/all-cc0-uploader-quaternius |

The catch with real models: a battle shows up to a few thousand soldiers, drawn today as
instanced meshes. Skinned, animated characters do not instance the same way. The cheap route
is to bake three or four poses per unit to plain meshes (stand, walk, strike, fall) and keep
the instancing; that is a day of work on its own and the reason the models are not in yet.

## Sound

| Use | Pack | Link |
|---|---|---|
| Blades, shields, blunt hits | Kenney Impact Sounds (130 files) | https://kenney.nl/assets/impact-sounds |
| Cloth, footsteps, drawing a blade, coins | Kenney RPG Audio (50 files) | https://kenney.nl/assets/rpg-audio |
| Buttons and menus | Kenney Interface Sounds | https://kenney.nl/assets/interface-sounds |
| Sword clashes by weapon type | OpenGameArt, medieval weapon impacts | https://opengameart.org/content/medieval-sound-effects-weapon-textures |

Not found as CC0: a good war horn, an arrow volley, and real crows. Freesound has all three
but mostly under CC-BY, which needs a credits screen. Until then the synthesised ones stand in.

## Bringing a pack in

1. Download it by hand and unzip it under `game/assets/<pack name>/`, keeping its licence file.
2. Add a line to this file saying which pack, which version and where it came from.
3. Sounds: load them in `Sound.cs` in place of the synthesised take for that cue; the rest of
   the game only knows the cue names.
