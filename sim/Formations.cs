namespace Crows.Sim;

/// <summary>How the soldiers of a banner arrange themselves. One per banner, changed on the command beat.</summary>
public enum Formation : byte { Line, Wedge, ShieldWall, Loose }

// Formations: the shape squads march and stand in, and what each shape costs.
// Every number here is a first guess to tune in playtests.
public sealed partial class Battle
{
    /// <summary>How far ahead of its own centre a marching squad aims, in field units.</summary>
    private static readonly Fix MarchLead = Fix.FromInt(2);
    private static readonly Fix ShieldWallSpacing = Fix.FromRatio(3, 4);
    private static readonly Fix LooseSpacing = Fix.FromInt(2);
    private static readonly Fix ShieldWallSpeed = Fix.FromRatio(3, 4);

    // Per squad, fixed when the squad is added.
    private int[] _squadOwner = new int[32];
    private int[] _squadBanner = new int[32];
    private int[] _squadType = new int[32];

    // Per squad, rebuilt every tick from unit positions and banner orders. Not game state.
    private long[] _squadSumX = new long[32];
    private long[] _squadSumY = new long[32];
    private int[] _squadSeen = new int[32];
    private FixVec2[] _squadAnchor = new FixVec2[32];
    private FixVec2[] _squadFacing = new FixVec2[32];
    private bool[] _squadHasFrame = new bool[32];
    private Fix[] _squadDepthBias = new Fix[32];

    /// <summary>Each living soldier's place in its squad this tick, counted in id order.</summary>
    private int[] _rank = new int[256];

    /// <summary>
    /// Queues a formation for a banner. Like an order, it takes effect on the next command
    /// beat, and a later one queued before that beat replaces it.
    /// </summary>
    public void QueueFormation(int owner, int banner, Formation formation)
    {
        ref BannerState state = ref _banners[owner * BannersPerPlayer + banner];
        state.HasPendingFormation = true;
        state.PendingFormation = formation;
    }

    /// <summary>Share of normal speed a banner moves at in this formation.</summary>
    public static Fix SpeedFactor(Formation formation) =>
        formation == Formation.ShieldWall ? ShieldWallSpeed : Fix.One;

    /// <summary>
    /// Percent of normal damage a soldier deals in this formation.
    /// A shield wall hits softly with everything; a wedge hits hard and loose order weakly, in melee only.
    /// </summary>
    public static int DamageDealtPercent(Formation formation, bool melee) => formation switch
    {
        Formation.ShieldWall => 75,
        Formation.Wedge => melee ? 125 : 100,
        Formation.Loose => melee ? 75 : 100,
        _ => 100,
    };

    /// <summary>
    /// Percent of normal damage a soldier takes in this formation.
    /// A shield wall shrugs off missiles; a wedge pays for its open flanks in melee.
    /// </summary>
    public static int DamageTakenPercent(Formation formation, bool melee) => formation switch
    {
        Formation.ShieldWall => melee ? 75 : 50,
        Formation.Wedge => melee ? 125 : 100,
        _ => 100,
    };

    /// <summary>
    /// Where soldier number <paramref name="rank"/> of <paramref name="count"/> stands, relative
    /// to the squad's centre: <paramref name="lateral"/> across the front and
    /// <paramref name="depth"/> toward the enemy (the front rank has the largest depth).
    /// </summary>
    internal static void SlotOffset(Formation formation, int rank, int count, out Fix lateral, out Fix depth)
    {
        int row, rows, first, inRow;
        Fix spacing = Fix.One;

        if (formation == Formation.Wedge)
        {
            // Rows of 1, 3, 5...: a point at the front widening to the rear.
            row = 0;
            while ((row + 1) * (row + 1) <= rank) row++;
            rows = 0;
            while (rows * rows < count) rows++;
            first = row * row;
            inRow = Math.Min(2 * row + 1, count - first);
        }
        else
        {
            int ranks = formation switch { Formation.Line => 2, Formation.ShieldWall => 4, _ => 3 };
            if (formation == Formation.ShieldWall) spacing = ShieldWallSpacing;
            else if (formation == Formation.Loose) spacing = LooseSpacing;

            int columns = (count + ranks - 1) / ranks;
            row = rank / columns;
            rows = (count + columns - 1) / columns;
            first = row * columns;
            inRow = Math.Min(columns, count - first);
        }

        lateral = Fix.FromRatio(2 * (rank - first) - (inRow - 1), 2) * spacing;
        depth = Fix.FromRatio(rows - 1 - 2 * row, 2) * spacing;
    }

    /// <summary>
    /// Works out each squad's centre, each soldier's rank, and the frame (anchor and facing)
    /// that marching and holding squads form up on.
    /// </summary>
    private void ComputeSquads()
    {
        int squads = _nextSquad;
        Array.Clear(_squadSumX, 0, squads);
        Array.Clear(_squadSumY, 0, squads);
        Array.Clear(_squadSeen, 0, squads);

        for (int i = 0; i < UnitCount; i++)
        {
            ref readonly Unit unit = ref _units[i];
            if (!unit.Alive) continue;
            _rank[i] = _squadSeen[unit.Squad]++;
            _squadSumX[unit.Squad] += unit.Position.X.Raw;
            _squadSumY[unit.Squad] += unit.Position.Y.Raw;
        }

        for (int s = 0; s < squads; s++)
        {
            _squadHasFrame[s] = false;
            int alive = _squadSeen[s];
            if (alive == 0) continue;

            var centre = new FixVec2(Fix.FromRaw(_squadSumX[s] / alive), Fix.FromRaw(_squadSumY[s] / alive));
            int owner = _squadOwner[s];
            ref readonly BannerState banner = ref _banners[owner * BannersPerPlayer + _squadBanner[s]];

            FixVec2 toward;
            Fix lead;
            if (banner.Order == Order.Advance)
            {
                if (!TryGetGoal(owner, _squadBanner[s], banner, out toward)) continue;
                lead = MarchLead;
            }
            else if (banner.Order == Order.Hold)
            {
                toward = FacingPoint(owner, banner.Direction);
                lead = Fix.Zero;
            }
            else
            {
                continue; // falling back is a run for the gate, not a formation
            }

            FixVec2 delta = toward - centre;
            Fix distance = delta.Length;
            if (distance <= MarchLead) continue; // on top of the goal: nothing to face

            FixVec2 facing = delta / distance;
            // A wedge has more men behind its middle than ahead of it. Its places are shifted so
            // that they centre on the squad, or it would march slower than a line.
            Fix bias = Fix.Zero;
            if (banner.Formation == Formation.Wedge)
            {
                for (int rank = 0; rank < alive; rank++)
                {
                    SlotOffset(Formation.Wedge, rank, alive, out _, out Fix depth);
                    bias += depth;
                }
                bias /= Fix.FromInt(alive);
            }
            _squadDepthBias[s] = bias;
            _squadFacing[s] = facing;
            _squadAnchor[s] = centre + facing * (lead - bias);
            _squadHasFrame[s] = true;
        }
    }

    /// <summary>The point a holding banner faces: the centre, or a neighbour's base for left and right.</summary>
    private FixVec2 FacingPoint(int owner, Direction direction)
    {
        if (direction == Direction.Left) return _homes[(owner - 1 + PlayerCount) % PlayerCount];
        if (direction == Direction.Right) return _homes[(owner + 1) % PlayerCount];
        return FixVec2.Zero;
    }

    /// <summary>Where this soldier should stand in its squad's frame. Only valid when the squad has a frame.</summary>
    private FixVec2 SlotPosition(int unitIndex, Formation formation)
    {
        int squad = _units[unitIndex].Squad;
        SlotOffset(formation, _rank[unitIndex], _squadSeen[squad], out Fix lateral, out Fix depth);
        FixVec2 facing = _squadFacing[squad];
        var across = new FixVec2(facing.Y, -facing.X);
        return _squadAnchor[squad] + across * lateral + facing * depth;
    }

    private void EnsureSquadCapacity(int needed)
    {
        if (needed <= _squadOwner.Length) return;
        int size = Math.Max(needed, _squadOwner.Length * 2);
        Array.Resize(ref _squadOwner, size);
        Array.Resize(ref _squadBanner, size);
        Array.Resize(ref _squadType, size);
        Array.Resize(ref _squadSumX, size);
        Array.Resize(ref _squadSumY, size);
        Array.Resize(ref _squadSeen, size);
        Array.Resize(ref _squadAnchor, size);
        Array.Resize(ref _squadFacing, size);
        Array.Resize(ref _squadHasFrame, size);
        Array.Resize(ref _squadDepthBias, size);
        Array.Resize(ref _squadAlive, size);
        Array.Resize(ref _squadDestroyedTick, size);
        Array.Resize(ref _squadDestroyedBy, size);
        Array.Resize(ref _squadSize, size);
        Array.Resize(ref _squadExtra, size);
        Array.Resize(ref _squadDeathlessUsed, size);
        Array.Resize(ref _aegisUntil, size);
        Array.Resize(ref _fightA, size);
        Array.Resize(ref _fightATick, size);
        Array.Resize(ref _fightB, size);
        Array.Resize(ref _fightBTick, size);
        Array.Resize(ref _squadLastDeath, size);
    }
}
