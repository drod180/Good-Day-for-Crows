using Crows.Sim;

namespace Crows.Net;

public enum SlotKind : byte { Open, Human, Bot }

/// <summary>One place in the lobby. Team 0 means no team.</summary>
public sealed class LobbySlot
{
    public SlotKind Kind { get; set; }
    public string Name { get; set; } = "";
    public int Team { get; set; }
}

/// <summary>One player of a running match.</summary>
public sealed class PlayerInfo
{
    public string Name { get; set; } = "";
    public int Team { get; set; }
    public bool Bot { get; set; }
}

public enum LinkState { Connecting, Lobby, Playing, Closed }

/// <summary>
/// What a game screen talks to: the lobby, then a match session that stays in step with
/// everybody else's. The host and the clients offer the same thing, and playing alone is
/// simply hosting with nobody connected.
/// </summary>
public abstract class GameLink : IDisposable
{
    public const int MaxPlayers = Battle.MaxPlayers;

    protected readonly GameData Data;
    protected readonly ulong DataHash;

    public LinkState State { get; protected set; }
    /// <summary>Why the link closed, if it did.</summary>
    public string Error { get; protected set; } = "";
    public List<LobbySlot> Slots { get; } = new();
    public int LocalSlot { get; protected set; }

    public MatchSession? Session { get; protected set; }
    public PlayerInfo[] Players { get; protected set; } = Array.Empty<PlayerInfo>();
    public int LocalPlayer { get; protected set; }

    /// <summary>Seconds left in this phase, or 0 when there is no limit.</summary>
    public double TimeLeft { get; protected set; }
    public bool Desynced { get; protected set; }
    /// <summary>Lines to show the player: who left, what went wrong.</summary>
    public Queue<string> Notices { get; } = new();

    public abstract bool IsHost { get; }
    /// <summary>True when other people are playing, so the game may not be paused or sped up.</summary>
    public abstract bool HasRemotePlayers { get; }

    protected GameLink(GameData data, ulong dataHash)
    {
        Data = data;
        DataHash = dataHash;
    }

    /// <summary>Issues a command for the local player.</summary>
    public abstract void Send(Command command);

    /// <summary>Call every frame with the time since the last call.</summary>
    public abstract void Poll(double deltaSeconds);

    public abstract void Close();
    public void Dispose() => Close();

    /// <summary>Builds the session every machine must build identically from the start message.</summary>
    protected void Begin(ulong seed, PlayerInfo[] players, int localPlayer)
    {
        Players = players;
        LocalPlayer = localPlayer;
        bool teams = players.Any(p => p.Team > 0);
        var rules = new MatchRules
        {
            // Players without a team in a team match stand alone.
            Teams = teams ? players.Select((p, i) => p.Team > 0 ? p.Team : 100 + i).ToArray() : null,
        };
        Session = new MatchSession(Data, players.Length, seed, rules);
        State = LinkState.Playing;
    }

    /// <summary>Hashes are compared at these points: every so many commands, and at each change of phase.</summary>
    protected static bool HashPoint(MatchSession session, bool phaseChanged) =>
        phaseChanged || session.Applied % 128 == 0;

    protected static void WriteSlots(BinaryWriter writer, List<LobbySlot> slots)
    {
        writer.Write((byte)slots.Count);
        foreach (LobbySlot slot in slots)
        {
            writer.Write((byte)slot.Kind);
            writer.Write(slot.Name);
            writer.Write((byte)slot.Team);
        }
    }

    protected static BinaryReader Reader(byte[] payload) => new(new MemoryStream(payload));
}
