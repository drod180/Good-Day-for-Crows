# Things to address

Running notes kept while building. Each entry says what was seen, where, and what would
settle it. Version 0.1 is feature-complete and playable; none of this stops a game, it is
the list to work through next. Newest findings go at the end of each section.

## Balance

A first pass has been made with numbers from bot matches (`botrunner stats` and
`botrunner duels`, 100 to 200 four-player matches a run). What it found and changed:

- **Missiles decided everything.** Every archer hit every shot from 16 units away, so a
  line of infantry was dead before it arrived. Missile troops now loose every 1.5 s instead
  of every second, longbows and skeleton archers do 1 less damage, and skirmishers back away
  at half speed so cavalry can catch them. In equal-supply duels each unit now beats some
  and loses to others; before, the four ranged units beat nearly everything.
- **Cavalry and the troll were not worth their supply.** Knights 6 to 8 a squad, wraith
  riders 5 to 8 with more health and damage, wolf riders 8 to 12 and harder hitting. The
  troll now hits an area. The trebuchet (30 to 14 damage) and the colossus (300 to 220
  health, 25 to 18 damage) came down. Orcs, thralls and the shaman went up a little.
- **Matches ran short.** Base health is 120 (was 100), and a winner's surviving supply adds
  at most 6 to the damage. Bot matches now last 8.7 rounds on average, 7 to 11, against 7.4
  before. The design wants 8 to 12.
- **Longer matches, second pass.** Flat base damage per lost battle went from 5 to 2. Bot
  matches now average 9.6 rounds (8 to 11) with four players.
- **More cards (28 upgrades, 25 doctrines, 12 relics).** Every unit has a second or third
  upgrade, and the rare ones change how it fights: trolls that throw boulders, knights that
  re-charge after a one-second run, longbows that fire slow area volleys, orcs frenzied
  from the start. Rare doctrines point at a build (Death March, Red Mist, Levy en Masse,
  King's Archers); supply doctrines (Siege Train, Horse Lords) reward going deep on a role.
  Role doctrines are only offered to a roster that fields the role. The new cards' numbers
  are first guesses: only match length was measured after adding them.
- **A battered base rallies.** Every 20 base health lost gives +1 supply cap, to +4
  (`MatchRules.BaseLossPerRallySupply`). It made no measurable difference to who wins: the
  player with the healthiest base still wins about 40% of four-way battles where even odds
  are 25%, and 65% of duels. That is mostly the better army winning again rather than a
  lead feeding itself, since armies return at full strength and seals do not depend on
  winning. Extra cap also only helps a player who has squads left to field.
- **Three 4-seal missions were close to free.** Not One Step Back now needs half the field
  outlasted, All In needs you to outlive the target, Shield Ring needs 25% of your supply
  in kills. They pay 45 to 70% of the time, down from 70 to 80%.
- **Six missions almost never paid.** Hold the Line, Stand Fast and Vanguard's Glory have
  lower tiers; Perfect Formation is judged when the crows start to close, not at the end;
  Die Well needs 60% kills; Untouched Reserve 35%; Veteran Company 4 battles. Every mission
  the bots take now pays at least a fifth of the time.
- **Zero seals was the usual result early.** Half of all round 1 to 3 results were blank;
  now a third are, and one in seven later on. Most of that is the bot choosing missions it
  can do, so a new player will still see blanks.
- **Crown's Discipline outweighed Horde's Bloodlust.** Discipline is +3% a level (was 5),
  Bloodlust +10% damage a stack (was 3). Sworn-Crown bots still win more matches than
  sworn-Horde ones (about 35% against 15%), but that figure is mostly which bots get there:
  the Crown oath is finished by bots that hold, and the hold missions pay best. It needs a
  test that fixes the missions and varies only the allegiance.
- **A battle with no survivors hung the match.** If the last two armies fell on the same
  tick while someone held Last Man Standing, scoring threw, the session swallowed it and the
  battle ran for ever. Fixed, with a test.

Still open:

- **The leader stays ahead.** See above. If it should be closed further the lever is the
  draft, not the base: pay the battle's loser a seal, or offer them one more card.
- **Rare units look strongest in matches** (colossus, trebuchet and troll armies win 40 to
  50%). Some of that is real and some is that players who earn more seals are offered more
  rares. The duel table is the fairer measure and has them at 59 to 71%.
- **Trolls could outlast the crows.** A troll mended a tenth of its health every second it
  went unhit, and the crows did not count as a hit, so three trolls left in a closed ring ran
  the battle to the 300 s limit. The crows now interrupt mending, and trolls and the colossus
  mend a twentieth at a time. No battle in the last 1,400 has passed 150 s.
- **Every upgrade, doctrine, relic and hero number is still a guess.** The bot now knows
  which ones fit its army but not what they are worth.
- **Small damage numbers make percentages coarse.** A unit with 2 damage cannot lose 25%:
  2 x 0.75 rounds back to 2. Chaff ignores armour, the shield wall and loose-order penalties
  where the arithmetic rounds away. Either multiply all health and damage in `units.json`
  by 10, or carry fractional damage.
- **Mission tiers do not scale with the table.** They were tuned on four-player matches.
  In an 8-player battle "destroy N squads" tiers are easier and "be the last standing"
  harder. `botrunner stats 8` shows how each one pays at that size.
- **Round 1 is one clash in the centre.** Everyone starts with the same three chaff squads
  and the default orders send everything straight ahead. Orders start to matter once the
  armies differ, from round 2 or 3. A more varied starting army, or a draft before the
  first battle, would help.
- **Small battles end before the crows matter.** Two-player fights end at 30 to 40 seconds;
  the ring starts closing at 45. With four or more armies the ring does come into play.
- **Seats are fair.** Mirror battles between identical armies split close to 50/50 after
  the fixes to movement order and spawn facing. Worth re-checking whenever `Battle.Step`
  changes: `botrunner mirror` does it.
- **In free-for-alls, neighbours matter more than armies.** A player between two aggressive
  neighbours is ground down first, and seats are fixed for the whole match (players sit in
  join order, closing up as bases fall), so the same player has the same neighbours every
  round. Shuffling seats each round would spread this out.

## Rules read one way where the design was open

Missions and the field:

- **Two Fronts, "kill to your left / right":** counted as kills by banners ordered left or
  right, not kills of the left or right neighbour's soldiers.
- **All In, direction "ahead":** the target is the seat across the ring. With an odd number
  of players that is the nearer seat on the right.
- **"Alive when the field has closed"** (Shield Ring, Three Acts): also granted if the
  battle ended before 90 s with the army still standing.
- **"Holding formation while in contact":** a banner under Hold with any enemy within 3
  field units of one of its soldiers. Missile fire from further away does not count.
- **Deployment zone and centre:** both a radius of 10. Banners form up on a 3 x 3 grid of
  places inside the zone (front, middle, rear by left, centre, right). Players place
  banners, not single squads.
- **Fall back "fight worse":** half damage. Speed is +25%.
- **Raised and returned soldiers** (Harvest thralls, dark craft, deathless, the surgeon's
  squad) and heroes never count for missions, surviving supply or "squads alive".

Fighting:

- **Armour:** "armoured" units take 25% less from everything. Plate Harness makes that 50%
  and costs 10% speed. Bodkin arrows ignore it. Armour never exceeds 75%.
- **Charge** (knights): a soldier that has not struck for 3 seconds deals triple damage on
  its next blow, four times against a line formation and one and a half against a shield
  wall.
- **Area damage:** a blast hits everything within 2.5 field units in melee and 3 at range.
  Loose order is what protects against it.
- **Trebuchet:** fires every 4 seconds, cannot hit anything within 8 field units.
- **Aegis** (court wizard): the shielded squad takes no missile damage at all for the beat.
- **Ethereal** (wraith riders): they ignore enemies in the way and make for the rearmost
  enemy squad.
- **Pack hunters / backstabbers:** +50% / double damage to a squad already fighting someone
  else.
- **Nets and grasping hands:** slowed for 2 seconds.
- **Powder Keg:** 40 damage to everything close by.
- **Heroes:** one soldier with 160 health and 12 damage, costing no supply, who rides with
  a banner the player picks. The aura covers that banner only. A new hero replaces the old.

Faction rules (allegiance at 3 points; "sworn" is one allegiance, "split" is two):

- **Discipline** (Crown): each beat a banner keeps its formation it gains a level, to 5
  sworn or 2 split. Each level is +3% damage and +3% armour. Lost on a formation change, or
  once half the banner's squads are gone.
- **Harvest** (Grave): each beat up to 6 corpses (3 split) within 6 field units of your
  soldiers rise as bone thralls.
- **Bloodlust** (Horde): a banner gains a stack per enemy squad it destroys, to 10 sworn or
  4 split; each is +3% speed and +10% damage. A banner under Hold loses 2 a beat.

The match:

- **A recruit can always be taken,** even over the supply cap; squads over the cap are left
  behind at deployment. A recruit may instead replace a common squad.
- **Kingmaker** pays a choice of relics, dealt as a separate row in the next draft.
- **Teams:** team-mates' soldiers ignore each other; a battle ends when one team is left;
  every losing army's base takes damage; the match ends when one team has bases standing.
- **Timers** (multiplayer only): 90 seconds to plan, 75 to draft. When planning runs out
  the game sends whatever is on your screen; when the draft runs out the bot takes your
  remaining picks. With nobody else connected there are no timers.

## Not built, and what is waiting on it

- **Facing.** Soldiers have no facing, so there are no flank or rear attacks; the wedge's
  "exposed flanks" is a flat penalty instead.
- **Formation in a melee.** Squads keep formation marching and holding, then dissolve into a
  brawl on contact. "Hold: keep formation" is only true until the enemy arrives.
- **Placing single squads.** Deployment places the three banners; squads line up inside.
- **Rejoining and host migration.** A player who drops is replaced by a bot for good. If
  the host drops the match is over.
- **Playing over the internet without set-up.** The host must be reachable on one TCP port
  (default 27015): same network, a forwarded port, or a virtual LAN. No matchmaking, no
  relay, no NAT punch-through.
- **Saved replays.** A match is its seed plus its list of commands, and the session can
  replay one exactly (there is a test), but nothing writes the list to disk or plays it back.
- **A match-end summary** beyond who won: no graphs, no per-round history.
- **Sound, settings, key rebinding, an exported build.** The game runs from the repository,
  finds `data/` by walking up from the project folder, and needs the .NET SDK to build.

## Technical

- **TCP, not ENet.** The design named ENet. The game sends an ordered stream of small
  commands, which is what TCP is for, and plain sockets kept the network code out of the
  engine so it can be tested headless. The cost is that a lost packet stalls every later
  one until it is re-sent. Revisit if play over bad links feels sticky.
- **The host decides the order of everything.** Clients ask; the host applies and
  broadcasts. A client therefore sees its own orders after one round trip. Orders only land
  on the 8-second beat, so this is invisible unless the click comes in the last moments
  before a beat. There is no input delay scheduling: a late click simply makes the next beat.
- **Clients apply ticks as they arrive.** There is no jitter buffer, so on an uneven
  connection the battle will run in small bursts. A buffer of a few ticks would smooth it.
- **Out-of-step games are detected, not repaired.** Machines compare state hashes every 128
  commands and at each change of phase. A mismatch shows a warning and nothing else.
  Same-machine tests stay in step; two different CPUs or operating systems have not been
  tried. The simulation uses integers only, so they should.
- **A client trusts the host completely,** and the host trusts each client only to speak
  for its own seat. Mission choices are sent to everyone as they are made; they are hidden
  by the screens, not by the protocol, so a modified client could read them.
- **The worst tick is over budget in big battles.** Eight players, 2,640 soldiers: 0.7 ms
  on average, 3.1 ms through the first ten seconds, 8.8 ms at worst. The budget is 4 ms.
  The cause of the spike has not been looked for.
- **The test suite takes about two minutes**, most of it whole bot matches in a debug build.
- **The .NET SDK is not on PATH on the development machine.** It lives at
  `D:\Coding Tools\dotnet8`; the scripts set it.

## The game on screen

- **The enemy's banners and orders are not shown,** only its soldiers. Decide whether a
  player should be able to see which enemy banner is which.
- **Mission progress is not shown during the battle,** only the mission's text. A live
  count ("vanguard kills: 3 of 6 supply") would tell the player whether to push on.
- **The art is a first pass, all of it made in code.** Figures (`game/Models.cs`) are built
  from a few solids each: spearman, archer, rider, monster, trebuchet, caster, hero, keep,
  crow, dead tree. Every unit of one kind shares one figure, so levy, thralls and goblins
  look alike apart from colour and size, as do troll and colossus. Nothing is animated:
  figures slide, the dead tip over at once, and arrows, blasts, raisings and charges are
  still plain lines. Icons (`game/art/*.svg`) are hand-written shapes. Headings use whichever
  book serif the machine has (Palatino, Georgia, ...), so the look varies a little by
  machine until a font ships with the game.
- **The icons are not imported assets.** They are read and rasterised when first shown,
  which works when run from the project folder. An exported build would need them imported
  or packed.
- **Eight armies fit on screen but are small.** The camera can pan and zoom; there is no
  minimap and no way to jump to a banner.
- **A draft pick cannot be undone,** and "Recruits replace" always swaps the first squad of
  the chosen common type.
- **Someone watching after their base has fallen** sees battles and the standings, but when
  only bots are left drafting the results screen passes too quickly to read.
- **The bot is a sparring partner, not a test of balance.** It shapes its opening to its
  mission, recalls raids, advances when the crows close, and drafts by rarity. It never
  uses formations in battle, never places banners, and does not understand its own cards.
- **Bots do not pick a team's side well.** In team games they play exactly as in a
  free-for-all; they simply never attack team-mates.
