# Things to address

Running notes kept while building. Each entry says what was seen, where, and what would
settle it. Nothing here blocks the demo; it is the list to work through once the game can
be played. Newest findings go at the end of each section.

## Balance

- **Matches run short.** Bot-versus-bot matches last 6 to 10 rounds (average about 7.5);
  the design wants 8 to 12. Base damage is 5 + 2 per round + the winner's surviving supply.
  Lowering the flat 5 or the per-round 2 in `MatchRules` is the first thing to try.
- **The leader stays ahead in 1v1.** The winner finishes on 67 of 100 base health on
  average, so most matches are decided early. Armies return at full strength each round and
  the winner's surviving supply is added to the damage, so a stronger army hits harder and
  loses nothing. Candidates: cap the survivor term, or pay the battle's loser an extra seal.
- **Loose formation has no upside yet.** It exists to survive area damage, which is not
  built, so today it is only a 25% melee penalty. Do not judge it until area damage exists.
- **Wedge and shield wall numbers are guesses.** Wedge is +25% melee dealt and taken;
  shield wall is 75% speed, 75% damage dealt, 75% melee and 50% missile damage taken. None
  has been checked against the others in play.
- **Small damage numbers make percentages coarse.** A unit with 2 damage cannot lose 25%:
  2 x 0.75 rounds back to 2. Chaff ignores the shield wall and loose-order penalties
  entirely. Either multiply all health and damage in `units.json` by 10, or carry
  fractional damage.
- **Missions have not been tuned against real battles.** Every tier in `missions.json` is
  the paper-playtest guess. The bot runner can print how often each mission pays each level;
  that report is not written yet.
- **Ranged units out-trade melee at no cost.** There is no armour, no minimum range and no
  ammunition, and archers keep firing into a melee without hitting their own side.

## Rules read one way where the design was open

- **Two Fronts, "kill to your left / right":** counted as kills by banners ordered left or
  right, not kills of the left or right neighbour's soldiers.
- **All In, direction "ahead":** the target is the seat across the ring. With an odd number
  of players that is the nearer seat on the right.
- **"Alive when the field has closed"** (Shield Ring, Three Acts): also granted if the
  battle ended before 90 s with the army still standing.
- **Base damage with several losers:** +2 for each army that fell after yours.
- **"Holding formation while in contact":** a banner under Hold with any enemy within 3
  field units of one of its soldiers. Missile fire from further away does not count.
- **Deployment zone and centre:** both a radius of 10. The design gives no size.
- **Hold "bonus to defence":** not implemented. Hold only stops the banner moving.
- **Fall back "fight worse":** half damage, from the original spike. Speed is +25%.

## Not built, and what is waiting on it

- **Unit abilities** (all 15). Casters deal no damage without theirs, so they are kept out
  of the recruit pool, along with shock units and the two other heavies.
- **Area damage** (trebuchet, bone colossus) and **charges** (knights; "a line breaks to a
  charge").
- **Faction rules** (Discipline, Harvest, Bloodlust). Allegiance points are counted but
  switch nothing on.
- **Relics and heroes.** Kingmaker is never offered because it pays a relic.
- **Most upgrades and doctrines.** Only those that change plain numbers work: Drilled Levy,
  Thrall Tide, Barded Horses, Great Wolves; Free Company, Deep Reserves, War Council,
  Quartermaster. The draft deals nothing else, so drafts are thin and repeat.
- **Spies, Gambler's Seal, Turncoat's Purse** and the like need match-level hooks.
- **Facing.** Soldiers have no facing, so there are no flank or rear attacks; the wedge's
  "exposed flanks" is a flat penalty instead.
- **Formation in a melee.** Squads keep formation marching and holding, then dissolve into a
  brawl on contact. "Hold: keep formation" is only true until the enemy arrives.

## Technical

- **The worst tick is 2.5 times the average** (6.6 ms against 2.6 ms with 2,640 units).
  The cause has not been looked for. The budget is 4 ms.
- **The test suite takes about a minute**, most of it whole bot matches run in a debug build.
- **`Match` is not hashed.** `Battle.StateHash()` covers a battle; nothing yet lets two
  machines check they agree on rosters, seals and drafts between battles. Needed before
  online play.
- **The .NET SDK is not on PATH on the development machine.** It lives at
  `D:\Coding Tools\dotnet8`; the launcher script sets it for the game.

## Demo

Seen while building and watching the Godot demo (one player against the bot).

- **Round 1 is one clash in the centre.** Both sides start with the same three chaff squads
  and the default orders send everything straight ahead, so the first battle is decided by
  who arrives in what order. Orders start to matter once the armies differ, from round 2
  or 3. A more varied starting army, or a first draft before the first battle, would help.
- **Battles are over before the crows matter.** Fights seen ended at 30 to 40 seconds; the
  ring starts closing at 45. With today's small armies the ring and the 8-second beat
  (four or five beats a battle) give little room to change a plan. Watch this as armies grow.
- **A battle is hard to read.** Soldiers are capsules in the owner's colour; unit types look
  alike apart from size, there is no sign of a soldier's health, and nothing shows a strike
  or an arrow. Units need their own shapes and hits need a mark before balance can be
  judged by eye.
- **The enemy's banners and orders are not shown,** only its soldiers. Decide whether a
  player should be able to see which enemy banner is which.
- **Zero seals is common in early rounds.** The demo's two unattended rounds paid 0 seals to
  both sides in round 2. A draft with no seals still gives one common pick, but mission
  tiers look too steep for 12 to 14 supply armies (see Balance).
- **Mission progress is not shown during the battle,** only the mission's text. A live
  count ("vanguard kills: 3 of 6 supply") would tell the player whether to push on.
- **Locked orders look available.** Under a mission that locks orders (Not One Step Back,
  Shield Ring) the buttons stay live and a refused click only flashes a message. They
  should be greyed out with the mission named.
- **Squads cannot be placed.** Deployment is automatic by banner; the design's deploy phase
  (choosing where each squad stands) is not in the demo.
- **One opponent only.** The simulation handles 2 to 8 players; the demo seats one bot. The
  camera and labels assume the player is seat 0 facing one enemy.
- **The bot is a sparring partner, not a test of balance.** It sets orders and formation
  to suit its mission at deployment and then barely reacts during the battle (it only
  recalls a raid).
- **No sound, no menu, no settings, no save.** Esc quits without asking.
- **The demo runs from the repository only.** It finds `data/` by walking up from the
  project folder, and needs the .NET SDK to build. An exported build needs the data files
  packed in and Godot's export templates installed.
