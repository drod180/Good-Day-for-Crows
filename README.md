# A Good Day for Crows

A multiplayer semi-auto battler: draft a medieval-fantasy army, pick a mission, give
army-level orders, and watch it fight to the last man.

Version 0.1 is playable from start to finish, alone against bots or with 2 to 8 people over
a network, with bots filling any empty seats:

- battles with three banners a side, orders on the 8-second command beat, four formations,
  and the ring of crows that closes the field;
- all 18 units with their abilities, the three faction rules, 14 upgrades, 15 doctrines,
  6 relics and 6 heroes;
- 30 missions scored into seals, a draft after every battle, base health, team matches;
- a lobby, timers for planning and drafting, and a bot that takes over when someone leaves.

It has not been balanced. What is known to be rough, and every rule that had to be read
one way or another, is in [docs/NOTES.md](docs/NOTES.md).

## Playing

Needs the .NET 8 SDK and the .NET build of Godot 4.7. Run `play.cmd`; it builds the game
and starts it. If either tool lives somewhere other than the paths at the top of that
file, set `DOTNET_ROOT` (the SDK folder) and `GODOT` (the Godot executable) first.

From the menu:

- **Play against bots**: choose how many players, then start. You can pause and speed up.
- **Host a game**: opens a lobby on a TCP port (27015 unless changed). Add open places for
  people and bots for the rest, set teams if you want them, and start.
- **Join a game**: type the host's address and port.

Everyone needs the same copy of the game: a guest whose data files differ is turned away.
To play across the internet the host has to be reachable on that port, by forwarding it on
their router or by everyone joining one virtual LAN.

Each round is planned in three steps: take a mission, give each squad a banner, then give
each banner a place and its opening orders and press **Ready**. The battle starts when
everyone is ready or the clock runs out. During the battle the three cards along the bottom
change a banner's order, direction and formation; changes land on the next command beat.
Afterwards you see what the battle cost and what your missions paid, then spend the seals
you earned in the draft.

| Key | Does |
| --- | --- |
| Space | Pause (only when playing alone) |
| W A S D or arrows | Move the camera |
| Mouse wheel | Zoom |
| Tab (held) | Everyone's standing during a battle |
| Esc | The corner menu: speed, controls, leaving the match |

## Checking it without hands

- `dotnet test` runs the simulation and network tests, including whole matches played over
  local sockets.
- `tools\selftest.ps1` builds the game, plays two rounds through the real buttons and saves
  a screenshot of every screen.
- `tools\nettest.ps1` starts a host and guests as separate copies of the game on this
  machine, lets bots play them, and checks that every copy ends on the same state hash.

## Layout

| Folder | Holds |
| --- | --- |
| `data/` | `units.json`, `missions.json`, `offers.json`: the game's content as data |
| `sim/` | The simulation: a plain C# library with no engine code. `Battle` is one fight, `Match` is the rounds around it, `MatchSession` drives a match from a list of commands, `SimpleBot` is the opponent |
| `net/` | Hosting and joining: a plain C# library over TCP sockets, no engine code |
| `sim.tests/` | Tests for the simulation, the data files and the network code |
| `tools/botrunner/` | Headless runner: times a full battle, plays bot matches to CSV, checks seat fairness, reports balance |
| `game/` | The Godot 4 project (C#). Draws the simulation and holds the screens; no rules live here. `Look.cs` is the theme, `Models.cs` the figures, `art/` the icons |
| `docs/NOTES.md` | Running list of things to address: balance, open rules, what is not built |
| `docs/ASSETS.md` | Shortlist of free art and sound packs, none of them downloaded yet |

## The bot runner

```
dotnet run -c Release --project tools/botrunner
dotnet run -c Release --project tools/botrunner -- match 4 20 1
dotnet run -c Release --project tools/botrunner -- mirror 200
dotnet run -c Release --project tools/botrunner -- stats 4 100 1
dotnet run -c Release --project tools/botrunner -- duels 10
```

The first times a full eight-player battle. `match` takes players, number of matches and
first seed, and writes one CSV line per match. `mirror` fights identical armies against
each other to show whether any seat has an edge.

`stats` and `duels` are for balancing. `stats` plays whole matches and reports how long
they run, how many seals each round pays, how often each mission pays, and which units and
allegiances end up in winning armies. `duels` fights every unit against every other at
equal supply. Change a number in `data/`, run both, compare. Use a few different first
seeds before believing a difference of less than ten points.

## Sound and art

The game ships with no asset files. Models and icons are drawn in code, and every sound
effect is worked out from sine waves and noise when the game starts (`game/Sound.cs`).
Sound can be switched off from the corner menu. `docs/ASSETS.md` lists the free (CC0)
model and sound packs worth bringing in, and how.

## How multiplayer stays in step

A match is fully decided by its data, its seed and the commands applied to it, in order.
The host applies each command to its own copy and sends it to everyone; every other machine
applies the same commands in the same order and so holds the same match. Time itself is a
command: the host issues the battle's ticks. Bots run on the host and act only by issuing
commands, exactly as a player does. Machines compare a hash of their whole state as they go.

That only works if the simulation gives the same result on every machine, so code in `sim/`
follows these rules:

- No `float` or `double` in game state. Use `Fix` and `FixVec2`.
- No randomness except `DetRandom`, seeded at match start. No clock, no `System.Random`.
- Iterate units in id order. No hash sets or dictionaries in the tick.
- Anything added to game state must also be added to the state hash (`Battle.StateHash()`
  or `Match.StateHash()`).
- Nothing outside a `Command` may change a match. Screens read it and send commands.
