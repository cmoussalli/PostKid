namespace PostKid.App.Controls;

/// <summary>
/// The animated header of the welcome dialog: the Claude and Codex marks linked to the PostKid
/// logo, with requests and responses travelling along the links. Everything is drawn from
/// <see cref="Time"/> (seconds since the dialog opened), so the owner only has to advance it and
/// invalidate the view.
/// </summary>
public sealed class AssistantHeroDrawable : IDrawable
{
    private static readonly Color ClaudeOrange = Color.FromArgb("#D97757");
    private static readonly Color Indigo = Color.FromArgb("#6366F1");
    private static readonly Color Green = Color.FromArgb("#22C55E");

    // PostKid logo, in its 512×512 design space (same paths as Resources/Images/logo.svg).
    private static readonly PathF BraceLeft = PathBuilder.Build("M190 136 C150 136 138 154 138 190 L138 226 C138 248 126 256 104 256 C126 256 138 264 138 286 L138 322 C138 358 150 376 190 376");
    private static readonly PathF BraceRight = PathBuilder.Build("M322 136 C362 136 374 154 374 190 L374 226 C374 248 386 256 408 256 C386 256 374 264 374 286 L374 322 C374 358 362 376 322 376");
    private static readonly PathF Smile = PathBuilder.Build("M216 296 Q256 330 296 296");

    // Claude spark: ray lengths (fraction of the tile) and small angle offsets, slightly irregular like the mark.
    private static readonly float[] RayLength = [0.36f, 0.27f, 0.33f, 0.25f, 0.35f, 0.28f, 0.37f, 0.26f, 0.32f, 0.24f, 0.34f, 0.29f];
    private static readonly float[] RayJitter = [0f, 4f, -3f, 5f, -2f, 3f, 0f, -4f, 2f, -5f, 3f, -2f];

    private float _tileAlpha = 1;

    public double Time { get; set; }
    public bool Dark { get; set; }

    public void Draw(ICanvas canvas, RectF rect)
    {
        var t = (float)Time;
        var tile = Math.Clamp(rect.Height - 64, 48, 92);
        var cy = rect.Top + 24 + tile / 2;
        var gap = Math.Min(180, rect.Width / 2 - tile / 2 - 24);
        var postKid = new PointF(rect.Center.X, cy);
        var claude = new PointF(rect.Center.X - gap, cy);
        var codex = new PointF(rect.Center.X + gap, cy);

        // Links grow out of PostKid once the tiles have landed, then carry traffic.
        var grow = EaseInOut(Clamp01((t - 0.7f) / 0.5f));
        DrawLink(canvas, claude, postKid, tile, grow, t, 0f);
        DrawLink(canvas, codex, postKid, tile, grow, t, 0.37f);

        DrawPulse(canvas, postKid, tile, t);

        DrawTile(canvas, claude, tile, t, 0.15f, "Claude", DrawClaude);
        DrawTile(canvas, codex, tile, t, 0.3f, "Codex", DrawCodex);
        DrawTile(canvas, postKid, tile, t, 0f, "PostKid", DrawPostKid);
    }

    // ───────────── Building blocks ─────────────

    private void DrawTile(ICanvas canvas, PointF center, float tile, float t, float delay, string caption, Action<ICanvas, float, float> drawMark)
    {
        var p = Clamp01((t - delay) / 0.55f);
        if (p <= 0)
            return;

        canvas.SaveState();
        canvas.Alpha = _tileAlpha = Clamp01(p * 2.5f);
        canvas.Translate(center.X, center.Y);
        canvas.Scale(EaseOutBack(p), EaseOutBack(p));
        drawMark(canvas, tile, t - delay);
        canvas.RestoreState();

        canvas.SaveState();
        canvas.Alpha = Clamp01((p - 0.4f) / 0.6f);
        canvas.FontSize = 12;
        canvas.FontColor = Dark ? Color.FromArgb("#A1A1AA") : Color.FromArgb("#6B6B76");
        canvas.DrawString(caption, center.X - 60, center.Y + tile / 2 + 10, 120, 18, HorizontalAlignment.Center, VerticalAlignment.Top);
        canvas.RestoreState();
    }

    private void DrawLink(ICanvas canvas, PointF assistant, PointF postKid, float tile, float grow, float t, float offset)
    {
        if (grow <= 0)
            return;

        var dir = assistant.X < postKid.X ? -1 : 1;
        var from = postKid.X + dir * (tile / 2 + 12);
        var to = assistant.X - dir * (tile / 2 + 12);
        var end = from + (to - from) * grow;

        // Dotted track (drawn as dots so it looks the same on every platform).
        canvas.FillColor = Dark ? Color.FromArgb("#3F3F48") : Color.FromArgb("#D4D4DC");
        var length = Math.Abs(end - from);
        for (float d = 0; d <= length; d += 8)
            canvas.FillCircle(from + dir * d, postKid.Y, 1.4f);

        if (grow < 1)
            return;

        // A request travels from the assistant to PostKid, the response comes back on a lower lane.
        var span = to - from;
        var request = Frac(t * 0.45f + offset);
        DrawPacket(canvas, to - span * request, postKid.Y - 4, Indigo, request);
        var response = Frac(t * 0.45f + offset + 0.5f);
        DrawPacket(canvas, from + span * response, postKid.Y + 4, Green, response);
    }

    private static void DrawPacket(ICanvas canvas, float x, float y, Color color, float phase)
    {
        var alpha = MathF.Sin(MathF.PI * phase);
        canvas.FillColor = color.WithAlpha(0.22f * alpha);
        canvas.FillCircle(x, y, 7);
        canvas.FillColor = color.WithAlpha(alpha);
        canvas.FillCircle(x, y, 3.2f);
    }

    private static void DrawPulse(ICanvas canvas, PointF center, float tile, float t)
    {
        if (t < 1.1f)
            return;
        for (var k = 0; k < 2; k++)
        {
            var p = Frac((t - 1.1f) / 2.4f + k * 0.5f);
            var grow = tile * 0.5f + p * tile * 0.2f;
            canvas.StrokeColor = Indigo.WithAlpha(0.35f * (1 - p));
            canvas.StrokeSize = 2;
            canvas.DrawRoundedRectangle(center.X - grow, center.Y - grow, grow * 2, grow * 2, grow * 0.48f);
        }
    }

    private void TileBackground(ICanvas canvas, float tile, Paint fill, Color? stroke)
    {
        var half = tile / 2;
        canvas.SaveState();
        canvas.SetShadow(new SizeF(0, 6), 16, Color.FromRgba(0, 0, 0, Dark ? 0.55 : 0.16));
        canvas.SetFillPaint(fill, new RectF(-half, -half, tile, tile));
        canvas.FillRoundedRectangle(-half, -half, tile, tile, tile * 0.24f);
        canvas.RestoreState();
        if (stroke is not null)
        {
            canvas.StrokeColor = stroke;
            canvas.StrokeSize = 1;
            canvas.DrawRoundedRectangle(-half, -half, tile, tile, tile * 0.24f);
        }
    }

    // ───────────── Marks ─────────────

    private void DrawClaude(ICanvas canvas, float tile, float t)
    {
        TileBackground(canvas, tile,
            new SolidPaint(Dark ? Color.FromArgb("#2B2723") : Color.FromArgb("#F6F1E9")),
            Dark ? Color.FromArgb("#3A342E") : Color.FromArgb("#E9E1D4"));

        // A twelve-ray spark that grows ray by ray, then slowly turns and breathes.
        canvas.StrokeColor = ClaudeOrange;
        canvas.StrokeLineCap = LineCap.Round;
        canvas.StrokeSize = tile * 0.078f;
        var spin = t * 9f;
        for (var i = 0; i < RayLength.Length; i++)
        {
            var grow = EaseOutBack(Clamp01((t - 0.2f - i * 0.04f) / 0.4f));
            if (grow <= 0)
                continue;
            var breathe = 1 + 0.07f * MathF.Sin(t * 2.3f + i * 1.7f);
            var angle = (i * 30 + RayJitter[i] + spin) * MathF.PI / 180;
            var inner = tile * 0.035f;
            var outer = tile * RayLength[i] * grow * breathe;
            canvas.DrawLine(MathF.Cos(angle) * inner, MathF.Sin(angle) * inner, MathF.Cos(angle) * outer, MathF.Sin(angle) * outer);
        }
    }

    private void DrawCodex(ICanvas canvas, float tile, float t)
    {
        var fill = new LinearGradientPaint([new PaintGradientStop(0, Color.FromArgb("#2E2E36")), new PaintGradientStop(1, Color.FromArgb("#0B0B0E"))], new Point(0, 0), new Point(1, 1));
        TileBackground(canvas, tile, fill, Dark ? Color.FromArgb("#3A3A44") : null);

        // A six-petal knot: interlocking capsules that fade in one by one and turn slowly.
        canvas.StrokeColor = Colors.White;
        canvas.StrokeSize = tile * 0.042f;
        var w = tile * 0.2f;
        var h = tile * 0.4f;
        var spin = -t * 14f;
        for (var i = 0; i < 6; i++)
        {
            var p = Clamp01((t - 0.3f - i * 0.09f) / 0.35f);
            if (p <= 0)
                continue;
            canvas.SaveState();
            canvas.Alpha = _tileAlpha * p; // ICanvas.Alpha is write-only
            canvas.Rotate(i * 60 + spin);
            canvas.DrawRoundedRectangle(-w / 2 + tile * 0.06f, -h + tile * 0.12f, w, h, w / 2);
            canvas.RestoreState();
        }

        // Blinking prompt cursor in the corner.
        if (t > 1 && Frac(t * 0.9f) < 0.55f)
        {
            canvas.FillColor = Colors.White.WithAlpha(0.85f);
            canvas.FillRoundedRectangle(tile * 0.22f, tile * 0.3f, tile * 0.11f, tile * 0.035f, 1);
        }
    }

    private void DrawPostKid(ICanvas canvas, float tile, float t)
    {
        var bob = MathF.Sin(t * 1.7f) * tile * 0.025f;
        var scale = tile / 512f;

        canvas.Translate(0, bob);
        var fill = new LinearGradientPaint([new PaintGradientStop(0, Color.FromArgb("#A5B4FC")), new PaintGradientStop(1, Color.FromArgb("#4F46E5"))], new Point(0, 0), new Point(1, 1));
        TileBackground(canvas, tile, fill, null);

        canvas.Scale(scale, scale);
        canvas.Translate(-256, -256);
        canvas.StrokeColor = Colors.White;
        canvas.StrokeLineCap = LineCap.Round;
        canvas.StrokeLineJoin = LineJoin.Round;
        canvas.StrokeSize = 36;
        canvas.DrawPath(BraceLeft);
        canvas.DrawPath(BraceRight);
        canvas.StrokeSize = 26;
        canvas.DrawPath(Smile);

        // Blink every few seconds.
        var phase = t % 4.2f;
        var eye = phase > 4f ? 1 - 0.9f * MathF.Sin(MathF.PI * (phase - 4f) / 0.2f) : 1;
        canvas.FillColor = Colors.White;
        canvas.FillEllipse(218 - 21, 232 - 21 * eye, 42, 42 * eye);
        canvas.FillEllipse(294 - 21, 232 - 21 * eye, 42, 42 * eye);
        canvas.FillColor = Color.FromArgb("#F9A8D4").WithAlpha(0.85f);
        canvas.FillCircle(184, 300, 15);
        canvas.FillCircle(328, 300, 15);
    }

    // ───────────── Easing ─────────────

    private static float Clamp01(float v) => Math.Clamp(v, 0, 1);
    private static float Frac(float v) => v - MathF.Floor(v);
    private static float EaseInOut(float p) => p < 0.5f ? 4 * p * p * p : 1 - MathF.Pow(-2 * p + 2, 3) / 2;

    private static float EaseOutBack(float p)
    {
        if (p <= 0) return 0;
        if (p >= 1) return 1;
        const float c1 = 1.70158f, c3 = c1 + 1;
        return 1 + c3 * MathF.Pow(p - 1, 3) + c1 * MathF.Pow(p - 1, 2);
    }
}
