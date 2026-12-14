using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LalaLabs;

public sealed partial class Plugin
{
    private void DrawBotTetris(Vector2 origin, float scale, float time)
    {
        var draw = ImGui.GetWindowDrawList();
        Vector2 At(float x, float y) => origin + new Vector2(x, y) * scale;
        if (time >= BotTetris.SadAt)
        {
            var alpha = Math.Clamp((time - BotTetris.SadAt) / .2f, 0, 1);
            var recovery = Math.Clamp((time - (BotTetris.Duration - .45f)) / .45f, 0, 1);
            var colour = ImGui.GetColorU32(MascotScreenColour with { W = alpha });
            foreach (var x in new[] { -14.5f, 14.5f })
                draw.AddCircleFilled(At(x, 65 - recovery), (4.3f + recovery * 1.2f) * scale, colour);
            var browAlpha = alpha * (1 - recovery);
            draw.AddLine(At(-21, 58), At(-10, 55), ImGui.GetColorU32(MascotScreenColour with { W = browAlpha }), 1.5f * scale);
            draw.AddLine(At(10, 55), At(21, 58), ImGui.GetColorU32(MascotScreenColour with { W = browAlpha }), 1.5f * scale);
            var bend = -4.5f + recovery * 9;
            draw.AddBezierCubic(At(-5, 78), At(-3, 78 + bend), At(3, 78 + bend), At(5, 78), colour, 1.6f * scale);
            return;
        }

        const float cellSize = 4;
        var fizz = Math.Clamp((time - BotTetris.FizzleAt) / BotTetris.FizzleSeconds, 0, 1);
        var boardAlpha = 1 - fizz;
        draw.AddRect(At(-22, 48), At(22, 86), ImGui.GetColorU32(MascotScreenColour with { W = .28f * boardAlpha }), 2 * scale);
        draw.PushClipRect(At(-20, 49), At(20, 85), true);
        try
        {
            for (var x = 1; x < BotTetris.Columns; x++)
                draw.AddLine(At(-20 + x * cellSize, 49), At(-20 + x * cellSize, 85), ImGui.GetColorU32(MascotScreenColour with { W = .055f * boardAlpha }), .5f * scale);
            for (var y = 1; y < BotTetris.Rows; y++)
                draw.AddLine(At(-20, 49 + y * cellSize), At(20, 49 + y * cellSize), ImGui.GetColorU32(MascotScreenColour with { W = .055f * boardAlpha }), .5f * scale);
            foreach (var cell in BotTetris.Initial) OpeningBlock(cell.X, cell.Y, cell.Colour);
            for (var index = 0; index < BotTetris.Drops.Length; index++)
            {
                var drop = BotTetris.Drops[index];
                if (time < drop.Start) break;
                var travel = Math.Clamp((time - drop.Start) / (drop.Landed - drop.Start), 0, 1);
                var y = time >= drop.Landed ? drop.Y : -4 + (drop.Y + 4) * travel * travel;
                // Correct opening placements slide neatly into their gaps. Later pieces
                // land at the same centre column, visibly piling up faster each time.
                foreach (var cell in drop.Shape)
                    if (index < 2 && time >= drop.Landed) OpeningBlock(drop.X + cell.X, y + cell.Y, cell.Colour);
                    else Block(drop.X + cell.X, y + cell.Y, cell.Colour);
            }
            if (time >= BotTetris.Drops[1].Landed && time < BotTetris.RowClearAt)
            {
                var flash = MathF.Sin((time - BotTetris.Drops[1].Landed) / (BotTetris.RowClearAt - BotTetris.Drops[1].Landed) * MathF.PI);
                draw.AddRectFilled(At(-20, 81), At(20, 85), ImGui.GetColorU32(MascotScreenColour with { W = .65f * flash }), .5f * scale);
            }
        }
        finally { draw.PopClipRect(); }

        void OpeningBlock(float x, float y, int colour)
        {
            if (time >= BotTetris.RowClearAt)
            {
                if (y >= BotTetris.Rows - 1) return;
                y += Math.Clamp((time - BotTetris.RowClearAt) / BotTetris.RowSettleSeconds, 0, 1);
            }
            Block(x, y, colour);
        }

        void Block(float x, float y, int index)
        {
            if (y < -1 || y >= BotTetris.Rows) return;
            var colour = index switch
            {
                0 => new Vector4(.52f, .82f, .98f, 1),
                1 => new Vector4(.76f, .64f, 1, 1),
                2 => new Vector4(.54f, .91f, .77f, 1),
                3 => new Vector4(1, .72f, .44f, 1),
                _ => new Vector4(1, .58f, .72f, 1),
            };
            var phase = (x * 7 + y * 13 + index * 3) * .71f;
            var fade = Math.Clamp(1 - fizz * 1.45f + .3f * MathF.Sin(phase), 0, 1);
            if (fizz == 0) fade = 1;
            var scatter = new Vector2(MathF.Sin(phase) * 7 * fizz, -8 * fizz + MathF.Cos(phase * 2) * 4 * fizz);
            var position = At(-20 + x * cellSize, 49 + y * cellSize) + scatter * scale;
            var inset = (.35f + fizz * 1.3f) * scale;
            var end = position + new Vector2(cellSize * scale);
            draw.AddRectFilled(position + new Vector2(inset), end - new Vector2(inset), ImGui.GetColorU32(colour with { W = fade }), .65f * scale);
            if (fizz == 0)
                draw.AddLine(position + new Vector2(.8f, .8f) * scale, position + new Vector2(3.1f, .8f) * scale,
                    ImGui.GetColorU32(Vector4.Lerp(colour, Vector4.One, .35f)), .55f * scale);
            else if (fizz < .8f)
                draw.AddCircleFilled(position + new Vector2(2 * scale) + scatter * .5f,
                    .45f * scale, ImGui.GetColorU32(colour with { W = fade * .7f }));
        }
    }
}
