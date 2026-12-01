using System.Diagnostics;
using Crows.Sim;

// Headless runner with two jobs.
//
//   botrunner [players=8] [unitsPerPlayer=312] [seed=1] [dataDir]
//       Times one full battle: how long does a tick take with a full lobby?
//
//   botrunner match [players=2] [matches=20] [seed=1] [dataDir]
//       Plays whole matches between bots and writes one CSV line per match.
//
//   botrunner mirror [battles=200] [unit,unit,...]
//       Fights the same army against itself from both seats. A fair field splits the wins evenly.
//
//   botrunner stats [players=4] [matches=40] [seed=1]
//       Plays whole matches between bots and reports what a balance pass needs: match and
//       battle length, seals by round, how each mission pays, which units and allegiances win.
//
//   botrunner duels [battles=20] [supply=12]
//       Fights every unit against every other at equal supply and prints the win rates.

if (args.Length > 0 && args[0] == "match")
{
    RunMatches(args);
    return;
}
if (args.Length > 0 && args[0] == "mirror")
{
    RunMirror(args);
    return;
}
if (args.Length > 0 && args[0] == "stats")
{
    RunStats(args);
    return;
}
if (args.Length > 0 && args[0] == "duels")
{
    RunDuels(args);
    return;
}

int players = args.Length > 0 ? int.Parse(args[0]) : 8;
int unitsPerPlayer = args.Length > 1 ? int.Parse(args[1]) : 312;
ulong seed = args.Length > 2 ? ulong.Parse(args[2]) : 1;
string dataDir = args.Length > 3 ? args[3] : FindData();

var game = GameData.Load(dataDir);
string[] mix =
{
    "levy_spearmen", "bone_thralls", "goblin_rabble", "men_at_arms", "orc_warriors",
    "longbowmen", "goblin_slingers", "grave_guard", "knights", "wolf_riders", "troll",
};

var battle = new Battle(game.Units, seed, players);
for (int p = 0; p < players; p++)
{
    FixVec2 home = battle.Home(p);
    int placed = 0;
    for (int s = 0; placed < unitsPerPlayer; s++)
    {
        var def = game.Unit(mix[s % mix.Length]);
        var offset = FixVec2.FromInts((s % 5 - 2) * 7, (s / 5 % 4) * 6 - 9);
        battle.AddSquad(p, s % Battle.BannersPerPlayer, game.UnitIndex(def.Id), home + offset);
        placed += def.SquadSize;
    }
    battle.QueueOrder(p, 0, Order.Advance, Direction.Left);
    battle.QueueOrder(p, 1, Order.Advance, Direction.Ahead);
    battle.QueueOrder(p, 2, Order.Advance, Direction.Right);
}

int startUnits = battle.UnitCount;
var clock = new Stopwatch();
double worst = 0, total = 0, firstTenSeconds = 0;
int limit = 240 * Battle.TicksPerSecond;

while (battle.Winner is null && battle.Tick < limit)
{
    clock.Restart();
    battle.Step();
    double ms = clock.Elapsed.TotalMilliseconds;
    total += ms;
    if (battle.Tick > 20 && ms > worst) worst = ms; // skip warm-up ticks
    if (battle.Tick <= 10 * Battle.TicksPerSecond) firstTenSeconds += ms;
}

Console.WriteLine($"players           {players}");
Console.WriteLine($"units at start    {startUnits}");
Console.WriteLine($"battle length     {battle.Tick / (double)Battle.TicksPerSecond:0.0} s ({battle.Tick} ticks)");
Console.WriteLine($"winner            {(battle.Winner is int w ? (w < 0 ? "nobody" : $"player {w}") : "undecided")}");
Console.WriteLine($"mean tick         {total / battle.Tick:0.000} ms");
Console.WriteLine($"mean, first 10 s  {firstTenSeconds / Math.Min(battle.Tick, 200):0.000} ms (all units alive)");
Console.WriteLine($"worst tick        {worst:0.000} ms");
Console.WriteLine($"state hash        {battle.StateHash():x16}");
for (int p = 0; p < players; p++)
    Console.WriteLine($"  player {p}: kills {battle.Kills(p),4}, out at {(battle.EliminatedAtTick(p) < 0 ? "-" : (battle.EliminatedAtTick(p) / 20.0).ToString("0.0") + " s")}");

static void RunMatches(string[] args)
{
    int players = args.Length > 1 ? int.Parse(args[1]) : 2;
    int matches = args.Length > 2 ? int.Parse(args[2]) : 20;
    ulong seed = args.Length > 3 ? ulong.Parse(args[3]) : 1;
    var game = GameData.Load(args.Length > 4 ? args[4] : FindData());

    Console.WriteLine("match,seed,rounds,winner," + string.Join(",", Enumerable.Range(0, players).Select(p => $"health{p},squads{p},picks{p}")));
    var wins = new int[players + 1];
    int totalRounds = 0;
    var clock = Stopwatch.StartNew();

    for (int m = 0; m < matches; m++)
    {
        ulong matchSeed = seed + (ulong)m;
        Match match = SimpleBot.PlayMatch(game, players, matchSeed);
        int winner = match.Winner ?? -2; // -2: hit the round limit
        wins[winner < 0 ? players : winner]++;
        totalRounds += match.Round;

        var columns = Enumerable.Range(0, players).Select(p =>
        {
            PlayerState state = match.Player(p);
            int picks = state.Roster.Count - 3 + state.Upgrades.Count + state.Doctrines.Count;
            return $"{state.BaseHealth},{state.Roster.Count},{picks}";
        });
        Console.WriteLine($"{m},{matchSeed},{match.Round},{winner}," + string.Join(",", columns));
    }

    Console.Error.WriteLine($"{matches} matches in {clock.Elapsed.TotalSeconds:0.0} s, {totalRounds / (double)matches:0.0} rounds on average");
    for (int p = 0; p < players; p++) Console.Error.WriteLine($"  player {p} won {wins[p]}");
    if (wins[players] > 0) Console.Error.WriteLine($"  no winner in {wins[players]}");
}

static void RunMirror(string[] args)
{
    int battles = args.Length > 1 ? int.Parse(args[1]) : 200;
    string[] army = args.Length > 2 ? args[2].Split(',') : new[] { "levy_spearmen", "bone_thralls", "goblin_rabble" };
    var game = GameData.Load(FindData());
    var wins = new int[3];
    long ticks = 0;
    for (int n = 0; n < battles; n++)
    {
        var battle = new Battle(game.Units, (ulong)n + 1);
        bool swap = args.Length > 3;
        for (int q = 0; q < 2; q++)
        {
            int p = swap ? 1 - q : q;
            FixVec2 home = battle.Home(p);
            FixVec2 facing = (FixVec2.Zero - home) / home.Length;
            var across = new FixVec2(facing.Y, -facing.X);
            for (int s = 0; s < army.Length; s++)
                battle.AddSquad(p, s % 3, game.UnitIndex(army[s]), home + facing * Fix.FromInt((1 - s % 3) * 5) + across * Fix.FromInt((s / 3) * 6));
            for (int b = 0; b < 3; b++) battle.QueueOrder(p, b, Order.Advance, Direction.Ahead);
        }
        while (battle.Winner is null && battle.Tick < 6000) battle.Step();
        wins[battle.Winner is int w && w >= 0 ? w : 2]++;
        ticks += battle.Tick;
    }
    Console.WriteLine($"{string.Join(",", army)}: seat 0 won {wins[0]}, seat 1 won {wins[1]}, nobody {wins[2]}, mean length {ticks / battles / 20.0:0.0} s");
}

// ---- Balance reports ---------------------------------------------------------------------

static void RunDuels(string[] args)
{
    int battles = args.Length > 1 ? int.Parse(args[1]) : 20;
    int supply = args.Length > 2 ? int.Parse(args[2]) : 12;
    var game = GameData.Load(FindData());
    var units = game.Units.Where(u => u.Damage > 0).ToArray();
    var score = new double[units.Length];

    Console.WriteLine($"Each cell: how often the row's {supply} supply beats the column's, out of {battles} battles (both seats).");
    Console.WriteLine("".PadRight(18) + string.Join(" ", units.Select(u => Short(u.Id))));
    for (int a = 0; a < units.Length; a++)
    {
        var cells = new List<string>();
        for (int b = 0; b < units.Length; b++)
        {
            if (a == b) { cells.Add("  -  "); continue; }
            int won = 0;
            for (int n = 0; n < battles; n++)
            {
                bool swap = n % 2 == 1;
                var battle = new Battle(game.Units, (ulong)(a * 1000 + b * 37 + n + 1));
                Field(battle, game, swap ? 1 : 0, units[a], supply);
                Field(battle, game, swap ? 0 : 1, units[b], supply);
                while (battle.Winner is null && battle.Tick < 6000) battle.Step();
                if (battle.Winner == (swap ? 1 : 0)) won++;
            }
            score[a] += won / (double)battles;
            cells.Add($"{100 * won / battles,4}%");
        }
        Console.WriteLine(units[a].Id.PadRight(18) + string.Join(" ", cells));
    }
    Console.WriteLine();
    Console.WriteLine("Mean win rate per supply, best first:");
    foreach (int i in Enumerable.Range(0, units.Length).OrderByDescending(i => score[i]))
        Console.WriteLine($"  {units[i].Id,-18} {100 * score[i] / (units.Length - 1),5:0}%   ({units[i].Faction} {units[i].Role}, {units[i].Supply} supply)");

    static string Short(string id) => (id.Length > 5 ? id[..5] : id).PadLeft(5);

    static void Field(Battle battle, GameData game, int seat, UnitDef unit, int supply)
    {
        int squads = Math.Max(1, supply / unit.Supply);
        FixVec2 home = battle.Home(seat);
        FixVec2 facing = (FixVec2.Zero - home) / home.Length;
        var across = new FixVec2(facing.Y, -facing.X);
        for (int s = 0; s < squads; s++)
            battle.AddSquad(seat, s % 3, game.UnitIndex(unit.Id), home + facing * Fix.FromInt(4 - s / 3 * 5) + across * Fix.FromInt((s % 3 - 1) * 7));
        for (int b = 0; b < 3; b++) battle.QueueOrder(seat, b, Order.Advance, Direction.Ahead);
    }
}

static void RunStats(string[] args)
{
    int players = args.Length > 1 ? int.Parse(args[1]) : 4;
    int matches = args.Length > 2 ? int.Parse(args[2]) : 40;
    ulong seed = args.Length > 3 ? ulong.Parse(args[3]) : 1;
    var game = GameData.Load(FindData());

    var rounds = new List<int>();
    var battleSeconds = new List<double>();
    var sealsByRound = new SortedDictionary<int, List<int>>();
    var missionTaken = new Dictionary<string, int>();
    var missionSeals = new Dictionary<string, int>();
    var missionPaid = new Dictionary<string, int>();
    var unitOwned = new Dictionary<string, int>();
    var unitWon = new Dictionary<string, int>();
    var cardOwned = new Dictionary<string, int>();
    var cardWon = new Dictionary<string, int>();
    var swornAll = new int[4];
    var swornWon = new int[4];
    var seatWins = new int[players + 1];
    var placeBySeals = new List<(int Seals, int Place)>();
    int leaderHeld = 0, leaderRounds = 0;
    var seatSeals = new long[players];
    var seatBattles = new int[players];
    var seatBattlesWon = new int[players];
    var seatDamage = new long[players];

    for (int m = 0; m < matches; m++)
    {
        var session = new MatchSession(game, players, seed + (ulong)m);
        Match match = session.Match;
        var bots = Enumerable.Range(0, players).Select(p => new SimpleBot((seed + (ulong)m) * 31 + (ulong)p + 1)).ToArray();
        var totalSeals = new int[players];
        void Send(Command command) => session.Apply(command);

        while (match.Phase != MatchPhase.Finished && match.Round <= 60)
        {
            int leader = Enumerable.Range(0, players).Where(p => !match.Player(p).IsOut).OrderByDescending(p => match.Player(p).BaseHealth).First();
            for (int p = 0; p < players; p++)
                if (!match.Player(p).IsOut) bots[p].Plan(match, p, Send);
            Send(Command.StartBattle());
            Battle battle = match.Battle!;
            while (match.Phase == MatchPhase.Battle)
            {
                for (int p = 0; p < players; p++)
                    if (!match.Player(p).IsOut) bots[p].OnTick(match, p, Send);
                Send(Command.Ticks(1));
            }
            battleSeconds.Add(battle.Tick / (double)Battle.TicksPerSecond);
            if (battle.Winner is null)
            {
                // A battle that ran to the time limit: say who was left, since it should not happen.
                var left = new List<string>();
                for (int seat = 0; seat < battle.PlayerCount; seat++)
                {
                    var alive = new Dictionary<string, int>();
                    foreach (Unit unit in battle.Units)
                        if (unit.Alive && unit.Owner == seat) alive[battle.Defs[unit.TypeIndex].Id] = alive.GetValueOrDefault(battle.Defs[unit.TypeIndex].Id) + 1;
                    if (alive.Count == 0) continue;
                    string orders = string.Join("/", Enumerable.Range(0, 3).Select(b => battle.Banner(seat, b).Order.ToString()[..1]));
                    left.Add($"seat {seat} [{orders}] " + string.Join(", ", alive.Select(a => $"{a.Value} {a.Key}")));
                }
                Console.Error.WriteLine($"stalemate: match seed {seed + (ulong)m}, round {match.Round}: " + string.Join("  |  ", left));
            }
            for (int p = 0; p < players; p++)
            {
                if (match.LastResult(p) is not { } result || result.Round != match.Round) continue;
                if (!sealsByRound.TryGetValue(match.Round, out var list)) sealsByRound[match.Round] = list = new List<int>();
                list.Add(result.Seals);
                totalSeals[p] += result.Seals;
                seatSeals[p] += result.Seals;
                seatBattles[p]++;
                seatDamage[p] += result.BaseDamage;
                if (result.WonBattle) seatBattlesWon[p]++;
                if (match.Round > 1 && players > 1) { leaderRounds += p == leader ? 1 : 0; leaderHeld += p == leader && result.WonBattle ? 1 : 0; }
                foreach (MissionResult mission in result.Missions)
                {
                    missionTaken[mission.MissionId] = missionTaken.GetValueOrDefault(mission.MissionId) + 1;
                    missionSeals[mission.MissionId] = missionSeals.GetValueOrDefault(mission.MissionId) + mission.Seals;
                    if (mission.Seals > 0) missionPaid[mission.MissionId] = missionPaid.GetValueOrDefault(mission.MissionId) + 1;
                }
            }
            if (match.Phase != MatchPhase.Draft) break;
            for (int p = 0; p < players; p++)
                if (!match.Player(p).IsOut) bots[p].Draft(match, p, Send);
            Send(Command.EndDraft());
        }

        rounds.Add(match.Round);
        int winner = match.Winner ?? -1;
        seatWins[winner < 0 ? players : winner]++;
        var order = Enumerable.Range(0, players).OrderBy(p => match.Player(p).IsOut ? 1 : 0)
            .ThenByDescending(p => match.Player(p).IsOut ? match.Player(p).OutInRound : match.Player(p).BaseHealth).ToList();
        for (int p = 0; p < players; p++)
        {
            PlayerState state = match.Player(p);
            placeBySeals.Add((totalSeals[p], order.IndexOf(p) + 1));
            foreach (string id in state.Roster.Select(s => game.Units[s.Unit].Id).Distinct())
            {
                unitOwned[id] = unitOwned.GetValueOrDefault(id) + 1;
                if (p == winner) unitWon[id] = unitWon.GetValueOrDefault(id) + 1;
            }
            foreach (string id in state.Upgrades.Concat(state.Doctrines).Concat(state.Relics).Concat(state.Hero is null ? Array.Empty<string>() : new[] { state.Hero }))
            {
                cardOwned[id] = cardOwned.GetValueOrDefault(id) + 1;
                if (p == winner) cardWon[id] = cardWon.GetValueOrDefault(id) + 1;
            }
            var held = match.Allegiances(p);
            int sworn = held.Count == 1 ? held[0] : 3;
            swornAll[sworn]++;
            if (p == winner) swornWon[sworn]++;
        }
    }

    Console.WriteLine($"{matches} matches of {players} players");
    Console.WriteLine($"rounds per match   mean {rounds.Average():0.0}, shortest {rounds.Min()}, longest {rounds.Max()}");
    Console.WriteLine($"battle length      mean {battleSeconds.Average():0} s, shortest {battleSeconds.Min():0}, longest {battleSeconds.Max():0}, over 90 s in {100 * battleSeconds.Count(s => s > 90) / battleSeconds.Count}%");
    Console.WriteLine("wins by seat       " + string.Join(" ", seatWins.Take(players)) + (seatWins[players] > 0 ? $"  (none: {seatWins[players]})" : ""));
    Console.WriteLine("by seat: battles won " + string.Join(" ", seatBattlesWon.Select((w, p) => $"{100 * w / Math.Max(1, seatBattles[p])}%"))
        + "   seals a round " + string.Join(" ", seatSeals.Select((s, p) => $"{s / (double)Math.Max(1, seatBattles[p]):0.00}"))
        + "   base lost a round " + string.Join(" ", seatDamage.Select((d, p) => $"{d / (double)Math.Max(1, seatBattles[p]):0.0}")));
    if (leaderRounds > 0) Console.WriteLine($"the base leader won their battle {100 * leaderHeld / leaderRounds}% of the time (even odds would be {100 / players}%)");

    Console.WriteLine();
    Console.WriteLine("Seals per player by round (mean, share with none):");
    foreach (var (round, list) in sealsByRound.Take(12))
        Console.WriteLine($"  round {round,2}: {list.Average(),4:0.0}   none {100 * list.Count(s => s == 0) / list.Count,3}%   ({list.Count} results)");

    Console.WriteLine();
    Console.WriteLine("Final place by seals earned over the match:");
    foreach (var group in placeBySeals.GroupBy(x => x.Place).OrderBy(g => g.Key))
        Console.WriteLine($"  place {group.Key}: {group.Average(x => x.Seals):0.0} seals");

    Console.WriteLine();
    Console.WriteLine("Missions (taken, share that paid anything, mean seals):");
    foreach (MissionDef def in game.Missions.OrderByDescending(d => missionTaken.GetValueOrDefault(d.Id) == 0 ? -1 : missionSeals.GetValueOrDefault(d.Id) / (double)missionTaken[d.Id]))
    {
        int taken = missionTaken.GetValueOrDefault(def.Id);
        if (taken == 0) { Console.WriteLine($"  {def.Id,-22} never taken"); continue; }
        Console.WriteLine($"  {def.Id,-22} {taken,5}   paid {100 * missionPaid.GetValueOrDefault(def.Id) / taken,3}%   {missionSeals.GetValueOrDefault(def.Id) / (double)taken,4:0.00}   {def.Shape}");
    }

    Console.WriteLine();
    Console.WriteLine($"Units (armies holding one at the end, share of those that won; even odds {100 / players}%):");
    foreach (UnitDef unit in game.Units.OrderByDescending(u => unitOwned.GetValueOrDefault(u.Id) == 0 ? -1 : unitWon.GetValueOrDefault(u.Id) / (double)unitOwned[u.Id]))
    {
        int owned = unitOwned.GetValueOrDefault(unit.Id);
        Console.WriteLine($"  {unit.Id,-18} {owned,5}   won {(owned == 0 ? 0 : 100 * unitWon.GetValueOrDefault(unit.Id) / owned),3}%");
    }

    Console.WriteLine();
    Console.WriteLine("Upgrades, doctrines, relics and heroes (players holding one at the end, share that won):");
    foreach (var (id, owned) in cardOwned.OrderByDescending(c => cardWon.GetValueOrDefault(c.Key) / (double)c.Value).ThenBy(c => c.Key, StringComparer.Ordinal))
        Console.WriteLine($"  {id,-24} {owned,5}   won {100 * cardWon.GetValueOrDefault(id) / owned,3}%");

    Console.WriteLine();
    Console.WriteLine("Allegiance at the end (players, share that won):");
    string[] names = { "crown", "grave", "horde", "none or split" };
    for (int f = 0; f < 4; f++)
        Console.WriteLine($"  {names[f],-14} {swornAll[f],5}   won {(swornAll[f] == 0 ? 0 : 100 * swornWon[f] / swornAll[f]),3}%");
}

static string FindData()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "data", "units.json"))) dir = dir.Parent;
    return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("data folder not found"), "data");
}
