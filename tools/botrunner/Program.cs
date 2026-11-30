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

static string FindData()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "data", "units.json"))) dir = dir.Parent;
    return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("data folder not found"), "data");
}
