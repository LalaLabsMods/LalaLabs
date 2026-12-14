namespace LalaLabs;

internal static class BotTetris
{
    internal const int Columns = 10, Rows = 9;
    internal const float FizzleAt = 6.05f, FizzleSeconds = .75f, SadAt = 6.8f, Duration = 9.2f;
    internal const float RowClearAt = 3.24f, RowSettleSeconds = .1f;
    internal readonly record struct Cell(int X, int Y, int Colour);
    internal sealed record Drop(float Start, float Landed, int X, int Y, Cell[] Shape);
    internal static readonly Cell[] Initial =
    [
        new(0, 8, 0), new(1, 8, 0), new(2, 8, 0), new(0, 7, 0),
        new(7, 8, 1), new(8, 8, 1), new(9, 8, 1), new(8, 7, 1), new(9, 7, 1),
    ];
    internal static readonly Drop[] Drops = Build();

    private static Drop[] Build()
    {
        Cell[] Square(int colour) => [new(0, 0, colour), new(1, 0, colour), new(0, 1, colour), new(1, 1, colour)];
        var plans = new (float Start, float Landed, int X, Cell[] Shape)[]
        {
            (.4f, 1.7f, 3, Square(2)),
            (1.95f, 3.1f, 5, Square(3)),
            (3.35f, 4.2f, 4, Square(1)),
            (4.35f, 4.95f, 4, [new(0, 0, 0), new(1, 0, 0), new(1, 1, 0), new(2, 1, 0)]),
            (5.03f, 5.43f, 3, [new(0, 0, 4), new(1, 0, 4), new(2, 0, 4), new(1, 1, 4)]),
            (5.48f, 5.7f, 4, [new(0, 0, 3), new(0, 1, 3), new(0, 2, 3), new(0, 3, 3)]),
        };
        var occupied = Initial.Select(cell => (cell.X, cell.Y)).ToHashSet();
        var result = new List<Drop>();
        foreach (var plan in plans)
        {
            var y = -4;
            bool Fits(int at) => plan.Shape.All(cell => at + cell.Y < Rows
                && !occupied.Contains((plan.X + cell.X, at + cell.Y)));
            while (Fits(y + 1)) y++;
            result.Add(new(plan.Start, plan.Landed, plan.X, y, plan.Shape));
            foreach (var cell in plan.Shape) occupied.Add((plan.X + cell.X, y + cell.Y));
            if (result.Count == 2)
            {
                if (Enumerable.Range(0, Columns).Any(x => !occupied.Contains((x, Rows - 1))))
                    throw new InvalidOperationException("The opening Tetris placements must complete the bottom row.");
                occupied = occupied.Where(cell => cell.Y != Rows - 1).Select(cell => (cell.X, cell.Y + 1)).ToHashSet();
            }
        }
        return result.ToArray();
    }
}
