using System.Diagnostics;
using Crows.Sim;

// Headless battle runner. For now it answers one question: how long does a tick take
// with a full lobby? Usage: botrunner [players=8] [unitsPerPlayer=312] [seed=1] [dataDir]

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

static string FindData()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "data", "units.json"))) dir = dir.Parent;
    return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("data folder not found"), "data");
}
