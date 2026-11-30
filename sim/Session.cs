namespace Crows.Sim;

public enum CommandKind : byte
{
    Missions = 1,
    Deploy,
    /// <summary>Planning: ready for battle. Draft: done drafting. Args[0] is 1 or 0.</summary>
    Ready,
    Order,
    Formation,
    Pick,
    Reroll,
    Exchange,
    /// <summary>From the host only: close planning and fight.</summary>
    StartBattle,
    /// <summary>From the host only: close the draft and open the next round.</summary>
    EndDraft,
    /// <summary>From the host only: advance the battle by Args[0] ticks.</summary>
    Ticks,
}

/// <summary>
/// One input to a match. A match is fully decided by its data, its seed and the commands
/// applied to it in order, so this is all that has to cross the network, and a list of them
/// is a replay.
/// </summary>
public sealed record Command(CommandKind Kind, int Player, int[] Args, string[] Texts)
{
    /// <summary>The player number commands from the host itself carry.</summary>
    public const int Host = 255;

    private static readonly int[] NoArgs = Array.Empty<int>();
    private static readonly string[] NoTexts = Array.Empty<string>();

    public static Command Missions(int player, IReadOnlyList<MissionChoice> choices) =>
        new(CommandKind.Missions, player, choices.Select(c => (int)c.Direction).ToArray(), choices.Select(c => c.MissionId).ToArray());

    public static Command Deploy(int player, DeployPlan plan)
    {
        var args = new List<int> { plan.Banners.Length };
        args.AddRange(plan.Banners);
        args.AddRange(plan.Orders.Select(o => (int)o));
        args.AddRange(plan.Directions.Select(d => (int)d));
        args.AddRange(plan.Formations.Select(f => (int)f));
        args.AddRange(plan.Slots);
        args.Add(plan.HeroBanner);
        return new Command(CommandKind.Deploy, player, args.ToArray(), NoTexts);
    }

    public static Command Ready(int player, bool ready = true) => new(CommandKind.Ready, player, new[] { ready ? 1 : 0 }, NoTexts);
    public static Command Order(int player, int banner, Order order, Direction direction) =>
        new(CommandKind.Order, player, new[] { banner, (int)order, (int)direction }, NoTexts);
    public static Command Formation(int player, int banner, Formation formation) =>
        new(CommandKind.Formation, player, new[] { banner, (int)formation }, NoTexts);
    public static Command Pick(int player, int offer, int replaceSquad = -1) =>
        new(CommandKind.Pick, player, new[] { offer, replaceSquad }, NoTexts);
    public static Command Reroll(int player) => new(CommandKind.Reroll, player, NoArgs, NoTexts);
    public static Command Exchange(int player, int from, int to) => new(CommandKind.Exchange, player, new[] { from, to }, NoTexts);
    public static Command StartBattle() => new(CommandKind.StartBattle, Host, NoArgs, NoTexts);
    public static Command EndDraft() => new(CommandKind.EndDraft, Host, NoArgs, NoTexts);
    public static Command Ticks(int count) => new(CommandKind.Ticks, Host, new[] { count }, NoTexts);

    /// <summary>True for the commands only a host may issue.</summary>
    public bool FromHostOnly => Kind is CommandKind.StartBattle or CommandKind.EndDraft or CommandKind.Ticks;

    public void Write(BinaryWriter writer)
    {
        writer.Write((byte)Kind);
        writer.Write((byte)Player);
        writer.Write((byte)Args.Length);
        foreach (int arg in Args) writer.Write(arg);
        writer.Write((byte)Texts.Length);
        foreach (string text in Texts) writer.Write(text);
    }

    public static Command Read(BinaryReader reader)
    {
        var kind = (CommandKind)reader.ReadByte();
        int player = reader.ReadByte();
        var args = new int[reader.ReadByte()];
        for (int i = 0; i < args.Length; i++) args[i] = reader.ReadInt32();
        var texts = new string[reader.ReadByte()];
        for (int i = 0; i < texts.Length; i++) texts[i] = reader.ReadString();
        return new Command(kind, player, args, texts);
    }
}

/// <summary>
/// A match driven by commands. Every machine in a game holds one, applies the same commands in
/// the same order, and so holds the same match. Bad commands are refused the same way
/// everywhere, so even a misbehaving client cannot split the game.
/// </summary>
public sealed class MatchSession
{
    private readonly bool[] _ready;

    public Match Match { get; }
    /// <summary>Commands applied so far, refused ones included. Machines compare hashes at the same count.</summary>
    public long Applied { get; private set; }

    /// <summary>Raised after each battle tick, so a host can draw it.</summary>
    public event Action? Stepped;
    /// <summary>Raised when the match moves to another phase.</summary>
    public event Action? PhaseChanged;

    public MatchSession(GameData data, int players, ulong seed, MatchRules? rules = null)
    {
        Match = new Match(data, players, seed, rules);
        _ready = new bool[players];
    }

    public bool IsReady(int player) => _ready[player];

    /// <summary>What machines compare to prove they hold the same match.</summary>
    public ulong StateHash()
    {
        ulong hash = Match.StateHash();
        for (int p = 0; p < _ready.Length; p++)
            hash = unchecked((hash ^ (_ready[p] ? 1UL : 0UL)) * 1099511628211UL);
        return hash;
    }

    /// <summary>Applies one command. Returns false if it was refused; the match is then unchanged in any way that matters.</summary>
    public bool Apply(Command command)
    {
        Applied++;
        MatchPhase before = Match.Phase;
        int round = Match.Round;
        bool done;
        try
        {
            done = ApplyUnchecked(command);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IndexOutOfRangeException or KeyNotFoundException)
        {
            done = false;
        }

        if (Match.Phase != before || Match.Round != round)
        {
            Array.Clear(_ready);
            PhaseChanged?.Invoke();
        }
        return done;
    }

    private bool ApplyUnchecked(Command c)
    {
        Match match = Match;
        if (c.FromHostOnly)
        {
            if (c.Player != Command.Host) return false;
            switch (c.Kind)
            {
                case CommandKind.StartBattle:
                    if (match.Phase != MatchPhase.Planning) return false;
                    match.StartBattle();
                    return true;

                case CommandKind.EndDraft:
                    if (match.Phase != MatchPhase.Draft) return false;
                    match.EndRound();
                    return true;

                default:
                    if (match.Phase != MatchPhase.Battle || c.Args.Length != 1 || c.Args[0] < 1 || c.Args[0] > 1000) return false;
                    for (int i = 0; i < c.Args[0] && match.Phase == MatchPhase.Battle; i++)
                    {
                        match.Step();
                        Stepped?.Invoke();
                    }
                    return true;
            }
        }

        int p = c.Player;
        if (p < 0 || p >= match.PlayerCount || match.Player(p).IsOut) return false;
        int[] a = c.Args;

        switch (c.Kind)
        {
            case CommandKind.Missions:
            {
                if (match.Phase != MatchPhase.Planning || a.Length != c.Texts.Length) return false;
                var choices = new MissionChoice[a.Length];
                for (int i = 0; i < a.Length; i++)
                {
                    if (!InRange(a[i], 4)) return false;
                    choices[i] = new MissionChoice(c.Texts[i], (Direction)a[i]);
                }
                match.ChooseMissions(p, choices);
                return true;
            }

            case CommandKind.Deploy:
            {
                int banners = Battle.BannersPerPlayer;
                if (match.Phase != MatchPhase.Planning || a.Length < 1 || a[0] < 0 || a.Length != 1 + a[0] + banners * 4 + 1) return false;
                int at = 1 + a[0];
                for (int b = 0; b < banners; b++)
                    if (!InRange(a[at + b], 3) || !InRange(a[at + banners + b], 4) || !InRange(a[at + banners * 2 + b], 4)) return false;

                match.SetDeployment(p, new DeployPlan
                {
                    Banners = a.AsSpan(1, a[0]).ToArray(),
                    Orders = a.AsSpan(at, banners).ToArray().Select(v => (Order)v).ToArray(),
                    Directions = a.AsSpan(at + banners, banners).ToArray().Select(v => (Direction)v).ToArray(),
                    Formations = a.AsSpan(at + banners * 2, banners).ToArray().Select(v => (Formation)v).ToArray(),
                    Slots = a.AsSpan(at + banners * 3, banners).ToArray(),
                    HeroBanner = a[^1],
                });
                return true;
            }

            case CommandKind.Ready:
                if (match.Phase is not (MatchPhase.Planning or MatchPhase.Draft) || a.Length != 1) return false;
                _ready[p] = a[0] != 0;
                return true;

            case CommandKind.Order:
                if (match.Phase != MatchPhase.Battle || a.Length != 3 || !InRange(a[1], 3) || !InRange(a[2], 4)) return false;
                return match.QueueOrder(p, a[0], (Order)a[1], (Direction)a[2]);

            case CommandKind.Formation:
                if (match.Phase != MatchPhase.Battle || a.Length != 2 || !InRange(a[1], 4)) return false;
                return match.QueueFormation(p, a[0], (Formation)a[1]);

            case CommandKind.Pick:
                return match.Phase == MatchPhase.Draft && a.Length == 2 && match.Pick(p, a[0], a[1]);

            case CommandKind.Reroll:
                return match.Phase == MatchPhase.Draft && match.Reroll(p);

            case CommandKind.Exchange:
                return a.Length == 2 && match.ExchangeAllegiance(p, a[0], a[1]);

            default:
                return false;
        }
    }

    private static bool InRange(int value, int count) => value >= 0 && value < count;
}
