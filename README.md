# A Good Day for Crows

A multiplayer semi-auto battler: draft a medieval-fantasy army, pick a mission, give
army-level orders, and watch it fight to the last man.

This repository is in milestone 0 (the simulation spike). The simulation has banners,
orders on the command beat, the closing ring, four formations and the counters that
missions are scored from. It does not yet have unit abilities, area damage, faction
rules, mission scoring or the match loop.

## Layout

| Folder | Holds |
| --- | --- |
| `data/` | `units.json`, `missions.json`, `offers.json`: the game's content as data |
| `sim/` | The battle simulation: a plain C# library with no engine code |
| `sim.tests/` | Tests for the simulation and the data files |
| `tools/botrunner/` | Headless battle runner; currently times a full 8-player battle |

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

## Rules for code in `sim/`

The simulation must give the same result on every machine, so that lockstep
multiplayer and replays work.

- No `float` or `double` in game state. Use `Fix` and `FixVec2`.
- No randomness except `DetRandom`, seeded at match start. No clock, no `System.Random`.
- Iterate units in id order. No hash sets or dictionaries in the tick.
- Anything added to game state must also be added to `Battle.StateHash()`.
