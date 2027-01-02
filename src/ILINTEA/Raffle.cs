using System.Security.Cryptography;

namespace ILINTEA;

internal sealed record RaffleRosterReview(Guid RosterId, string? FileName, IEnumerable<string> Names);

// Accessed under the BoardStore lock. Only the public snapshot is broadcast.
internal sealed class Raffle
{
    internal const string Countdown = "countdown";
    internal const string FullShuffle = "shuffle-full";
    internal const int DefaultDurationSeconds = 3;

    internal static bool IsDurationValid(int seconds) => seconds is >= 1 and <= 15;

    private RaffleCsv? roster;
    private (string[] Winners, RaffleHintRange[]? HintRanges)? result;
    public RaffleSnapshot? Snapshot { get; private set; }
    public RaffleRosterReview? Review() =>
        roster is { } current && Snapshot is { } state
            ? new(state.RosterId, current.FileName, current.Entries.Select(entry => entry.Name))
            : null;

    public bool Configure(Guid? expectedId, RaffleCsv? newRoster, int? requestedCount)
    {
        var candidates = newRoster ?? roster;
        var winnerCount = requestedCount ?? Snapshot?.WinnerCount ?? 1;
        if (Snapshot?.Id != expectedId || Snapshot?.Phase is "shuffling" or "stopped" ||
            candidates is null || winnerCount < 1)
            return false;

        var rosterId = newRoster is null ? Snapshot!.RosterId : Guid.NewGuid();
        roster = candidates;
        Reset(winnerCount, rosterId);
        return true;
    }

    public TimeSpan? Control(Guid id, string action, DateTimeOffset now, string? presentation, int durationSeconds)
    {
        if (Snapshot is not { } current || current.Id != id) return null;

        switch (current.Phase, action)
        {
            case ("revealed", "next"):
                Reset(current.WinnerCount, current.RosterId);
                return TimeSpan.Zero;
            case ("ready", "start"):
                var delay = TimeSpan.FromSeconds(durationSeconds);
                var drawId = Guid.NewGuid();
                var countdown = presentation == Countdown;
                Snapshot = current with
                {
                    Id = drawId, DrawId = drawId, Phase = "shuffling", IsCountdown = countdown,
                    IsFullShuffle = presentation == FullShuffle,
                    Characters = countdown ? null : current.Characters,
                    StartsAt = now.ToUnixTimeMilliseconds(),
                    StopsAt = (now + delay).ToUnixTimeMilliseconds()
                };
                return delay;
            case ("stopped", "reveal") when result is { } draw:
                Snapshot = current with
                {
                    Id = Guid.NewGuid(), Phase = "revealed",
                    Labels = draw.Winners, HintRanges = draw.HintRanges
                };
                return TimeSpan.Zero;
            default:
                return null;
        }
    }

    private void Reset(int winnerCount, Guid rosterId)
    {
        result = null;
        Snapshot = new(Guid.NewGuid(), "ready", roster!.Entries.Length, winnerCount,
            Characters: roster.Characters, RosterId: rosterId);
    }

    public bool Finish(Guid id)
    {
        if (Snapshot is not { Phase: "shuffling" } current || current.Id != id) return false;

        // Select distinct rows with a partial Fisher–Yates shuffle; animation never supplies the winner.
        var candidates = (RaffleEntry[])roster!.Entries.Clone();
        var winners = new string[current.EffectiveWinnerCount];
        var showHint = !current.IsCountdown && !current.IsFullShuffle;
        var hintRanges = showHint ? new RaffleHintRange[winners.Length] : null;
        var hints = showHint ? new string[winners.Length] : null;
        for (var i = 0; i < winners.Length; i++)
        {
            var selected = RandomNumberGenerator.GetInt32(i, candidates.Length);
            (candidates[i], candidates[selected]) = (candidates[selected], candidates[i]);
            var entry = candidates[i];
            winners[i] = entry.Name;
            if (hintRanges is null || hints is null) continue;
            var hint = entry.Characters[RandomNumberGenerator.GetInt32(entry.Characters.Length)];
            hints[i] = hint.Text;
            hintRanges[i] = new(hint.Start, hint.Text.Length);
        }

        result = current.IsFullShuffle ? null : (winners, hintRanges);
        Snapshot = current with
        {
            Id = Guid.NewGuid(), Phase = current.IsFullShuffle ? "revealed" : "stopped",
            Characters = null, Labels = current.IsFullShuffle ? winners : hints, StartsAt = null, StopsAt = null
        };
        return true;
    }
}
