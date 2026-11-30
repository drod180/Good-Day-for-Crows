# A Good Day for Crows

A multiplayer semi-auto battler: draft a medieval-fantasy army, pick a mission, give
army-level orders, and watch it fight to the last man.

The simulation plays a whole match without a screen: battles with banners, orders on the
command beat, the closing ring and four formations; missions scored into seals; a draft
after every battle; base health; and a simple bot to play against.

Not built yet: unit abilities, area damage, charges, faction rules, relics, heroes, and
the upgrades and doctrines that depend on them (the draft only deals cards that work).
There is no Godot project yet, so nothing is drawn.

## Layout

| Folder | Holds |
| --- | --- |
| `data/` | `units.json`, `missions.json`, `offers.json`: the game's content as data |
| `sim/` | The simulation: a plain C# library with no engine code. `Battle` is one fight, `Match` is the rounds around it, `SimpleBot` is the opponent |
| `sim.tests/` | Tests for the simulation and the data files |
| `tools/botrunner/` | Headless runner: times a full battle, or plays bot-versus-bot matches to CSV |

Still to come: `game/`, the Godot 4 project that draws the simulation.

## Running the tests

Needs the .NET 8 SDK.

```
dotnet test
```

## Timing a full battle

```
dotnet run -c Release --project tools/botrunner
```

Optional arguments: players, units per player, seed.

## Playing bot matches

```
dotnet run -c Release --project tools/botrunner -- match 2 20 1
```

Arguments: players, number of matches, first seed. Writes one CSV line per match.

## Rules for code in `sim/`

The simulation must give the same result on every machine, so that lockstep
multiplayer and replays work. The rules below are for `Battle`, which runs every tick;
`Match` runs between battles and only has to be deterministic.

- No `float` or `double` in game state. Use `Fix` and `FixVec2`.
- No randomness except `DetRandom`, seeded at match start. No clock, no `System.Random`.
- Iterate units in id order. No hash sets or dictionaries in the tick.
- Anything added to game state must also be added to `Battle.StateHash()`.
