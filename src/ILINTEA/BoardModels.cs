using System.Text.Json.Serialization;

namespace ILINTEA;

public record PaddingSettings([property: JsonRequired] int Top, [property: JsonRequired] int Bottom,
    [property: JsonRequired] int Left, [property: JsonRequired] int Right)
{
    internal bool IsValid() => Top >= 0 && Bottom >= 0 && Left >= 0 && Right >= 0;
}

public record BorderSettings([property: JsonRequired] bool Enabled, [property: JsonRequired] string Color,
    [property: JsonRequired] int Width)
{
    internal static BorderSettings ForElement(string kind) =>
        kind == "alarm" ? new(true, "#ffc107", 4) : new(false, "#ffffff", 2);

    internal bool IsValid() => Color is not null && PatchValidation.IsColorValid(Color) && Width is >= 1 and <= 100;
}

public record Element(Guid Id, string Kind, double X, double Y, double Width, double Height,
    string Text = "", int FontSize = 64, string Color = "#ffffff", string Align = "left", bool Visible = true,
    ScriptPlayback? Playback = null, DisplaySchedule? DisplaySchedule = null, string CountdownText = "",
    long ImageRevision = 0, AlarmSchedule? AlarmSchedule = null,
    int ClockHourFormat = 24, bool ClockShowSeconds = true, bool AutoFit = false, RaffleSnapshot? Raffle = null,
    RaffleButtonLayout? RaffleButton = null, string? RafflePresentation = null, string BackgroundColor = "transparent",
    int? RaffleDurationSeconds = null)
{
    public PaddingSettings Padding { get; init; } = new(0, 0, 0, 0);
    public BorderSettings Border { get; init; } = BorderSettings.ForElement(Kind);
    public string? ImageUrl => Kind == "image" ? $"/api/images/{Id}?v={ImageRevision}" : null;
}

public record RaffleButtonLayout(double X, double Y, double Width, double Height, string BackgroundColor = "transparent")
{
    public PaddingSettings Padding { get; init; } = new(0, 0, 0, 0);
    public BorderSettings Border { get; init; } = new(true, "#ffffff", 1);

    internal static RaffleButtonLayout Default { get; } = new(1000, 250, 232, 112);

    internal RaffleButtonLayout Scale(double scaleX, double scaleY) =>
        this with { X = X * scaleX, Y = Y * scaleY, Width = Width * scaleX, Height = Height * scaleY };

    internal RaffleButtonLayout Clamp(CanvasSettings canvas)
    {
        var width = Math.Clamp(Width, 80, canvas.Width);
        var height = Math.Clamp(Height, 48, canvas.Height);
        return this with
        {
            X = Math.Clamp(X, 0, canvas.Width - width), Y = Math.Clamp(Y, 0, canvas.Height - height),
            Width = width, Height = height
        };
    }
}

public record ScriptPlayback(double Speed = 30, double Offset = 0, DateTimeOffset? StartedAt = null)
{
    public double PositionAt(DateTimeOffset now) => Offset +
        (StartedAt is { } start ? Math.Max(0, (now - start).TotalSeconds) * Speed : 0);
}

public record DisplaySchedule(Guid Id, DateTimeOffset At);
public record AlarmSchedule(Guid Id, DateTimeOffset At, DateTimeOffset? CreatedAt = null);
public record ScreenHighlight(Guid Id, DateTimeOffset Until);

public record CanvasSettings(string AspectRatio = "16:9", string BackgroundColor = "#000000")
{
    public double Width => AspectRatio switch { "9:16" => 720, "3:4" => 960, _ => 1280 };
    public double Height => AspectRatio switch { "16:9" => 720, "4:3" => 960, _ => 1280 };
}

public record BoardSnapshot(long Revision, long ServerTime, Element[] Elements, CanvasSettings Canvas,
    ScreenHighlight? Highlight = null);

public record RaffleSnapshot(Guid Id, string Phase, int CandidateCount, int WinnerCount,
    string[]? Characters = null, string[]? Labels = null, long? StartsAt = null, long? StopsAt = null,
    RaffleHintRange[]? HintRanges = null, Guid RosterId = default, Guid? DrawId = null, bool IsCountdown = false,
    bool IsFullShuffle = false)
{
    public int EffectiveWinnerCount => Math.Min(WinnerCount, CandidateCount);
}

public readonly record struct RaffleHintRange(int Start, int Length);
