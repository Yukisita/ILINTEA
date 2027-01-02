using System.Text.RegularExpressions;

namespace ILINTEA;

public record ScriptControl(string Action, double? Speed)
{
    public bool IsValid() => Action is "play" or "pause" or "reset" ||
        (Action == "speed" && Speed is >= 5 and <= 300);
}

public record ScheduleDisplay(int DelaySeconds, DateTimeOffset? AlarmAt = null);
public record ScheduleAlarm(DateTimeOffset At);
public record CreateElement(string Kind, string? Text = null, string? CountdownText = null, Guid? SceneId = null);
public record MoveElement(int Offset);

public record CanvasPatch(string? AspectRatio, string? BackgroundColor)
{
    public bool IsValid() => (AspectRatio is null || CanvasSettings.GetSize(AspectRatio) is not null) &&
        PatchValidation.IsColorValid(BackgroundColor);
}

public record ElementPatch(double? X, double? Y, double? Width, double? Height, string? Text,
    int? FontSize, string? Color, string? Align, bool? Visible, string? CountdownText = null,
    int? ClockHourFormat = null, bool? ClockShowSeconds = null, bool? AutoFit = null,
    double? RaffleButtonX = null, double? RaffleButtonY = null,
    double? RaffleButtonWidth = null, double? RaffleButtonHeight = null, string? BackgroundColor = null,
    string? RaffleButtonBackgroundColor = null, BorderSettings? Border = null, BorderSettings? RaffleButtonBorder = null,
    PaddingSettings? Padding = null, PaddingSettings? RaffleButtonPadding = null, bool? ShowOnEntry = null, string? FontId = null,
    double? FontWeight = null)
{
    public bool IsValid() =>
        new[] { X, Y, Width, Height, RaffleButtonX, RaffleButtonY, RaffleButtonWidth, RaffleButtonHeight }
            .All(value => value is null || double.IsFinite(value.Value)) &&
        (Text is null || UploadLimits.TextFits(Text)) &&
        (CountdownText is null || UploadLimits.TextFits(CountdownText)) &&
        (FontId is null || FontCatalog.IsValidId(FontId)) &&
        (FontWeight is null or 0 or >= 1 and <= 1000) &&
        (FontSize is null or >= 12 and <= 240) &&
        PatchValidation.IsColorValid(Color) &&
        PatchValidation.IsBackgroundColorValid(BackgroundColor) &&
        PatchValidation.IsBackgroundColorValid(RaffleButtonBackgroundColor) &&
        (Padding?.IsValid() ?? true) && (RaffleButtonPadding?.IsValid() ?? true) &&
        (Border?.IsValid() ?? true) && (RaffleButtonBorder?.IsValid() ?? true) &&
        (Align is null or "left" or "center" or "right") &&
        (ClockHourFormat is null or 12 or 24);
}

internal static class PatchValidation
{
    public static bool IsBackgroundColorValid(string? color) => color == "transparent" || IsColorValid(color);

    public static bool IsColorValid(string? color) =>
        color is null || Regex.IsMatch(color, @"\A#[0-9a-fA-F]{6}\z");
}
