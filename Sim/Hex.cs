namespace BreadAndPowder.Sim;

/// <summary>
/// Axial hex coordinate. Pointy-top layout, six neighbours.
/// The simulation never stores offset coordinates; offset is only used by the
/// JSON map format and by the UI for human-readable labels.
/// </summary>
public readonly record struct Hex(int Q, int R) : IComparable<Hex>
{
    public static readonly Hex[] Directions =
    {
        new(1, 0),   // east
        new(1, -1),  // north-east
        new(0, -1),  // north-west
        new(-1, 0),  // west
        new(-1, 1),  // south-west
        new(0, 1),   // south-east
    };

    public static Hex operator +(Hex a, Hex b) => new(a.Q + b.Q, a.R + b.R);
    public static Hex operator -(Hex a, Hex b) => new(a.Q - b.Q, a.R - b.R);

    public Hex Neighbor(int direction) => this + Directions[direction];

    public int DistanceTo(Hex other)
    {
        int dq = Q - other.Q;
        int dr = R - other.R;
        return (Math.Abs(dq) + Math.Abs(dr) + Math.Abs(dq + dr)) / 2;
    }

    public int CompareTo(Hex other)
    {
        int q = Q.CompareTo(other.Q);
        return q != 0 ? q : R.CompareTo(other.R);
    }

    /// <summary>Converts an odd-r offset coordinate (the JSON row format) to axial.</summary>
    public static Hex FromOddROffset(int col, int row)
    {
        return new Hex(col - (row - (row & 1)) / 2, row);
    }

    /// <summary>Converts axial to odd-r offset. Rows are non-negative on our maps.</summary>
    public (int Col, int Row) ToOddROffset()
    {
        return (Q + (R - (R & 1)) / 2, R);
    }

    public override string ToString() => $"({Q},{R})";

    /// <summary>
    /// Hexes along the straight line from a to b (inclusive), deterministic.
    /// Used to fill gaps when a road or waypoint drag jumps several hexes.
    /// </summary>
    public static List<Hex> Line(Hex a, Hex b)
    {
        int distance = a.DistanceTo(b);
        var result = new List<Hex>(distance + 1);
        if (distance == 0)
        {
            result.Add(a);
            return result;
        }

        for (int i = 0; i <= distance; i++)
        {
            double t = (double)i / distance;
            double fq = Lerp(a.Q + 1e-6, b.Q + 1e-6, t);
            double fr = Lerp(a.R + 2e-6, b.R + 2e-6, t);
            result.Add(CubeRound(fq, fr));
        }
        return result;
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    private static Hex CubeRound(double fq, double fr)
    {
        double fs = -fq - fr;
        int rq = (int)Math.Round(fq, MidpointRounding.AwayFromZero);
        int rr = (int)Math.Round(fr, MidpointRounding.AwayFromZero);
        int rs = (int)Math.Round(fs, MidpointRounding.AwayFromZero);
        double dq = Math.Abs(rq - fq);
        double dr = Math.Abs(rr - fr);
        double ds = Math.Abs(rs - fs);
        if (dq > dr && dq > ds)
            rq = -rr - rs;
        else if (dr > ds)
            rr = -rq - rs;
        return new Hex(rq, rr);
    }
}

/// <summary>
/// An undirected connection between two adjacent hexes. Used for roads.
/// Endpoints are normalized so equality is independent of direction.
/// </summary>
public readonly record struct HexEdge
{
    public Hex A { get; }
    public Hex B { get; }

    public HexEdge(Hex a, Hex b)
    {
        if (a.CompareTo(b) <= 0)
        {
            A = a;
            B = b;
        }
        else
        {
            A = b;
            B = a;
        }
    }
}
