namespace ILINTEA;

public record Scene(Guid Id, string Name, Guid[] Elements, string Mode = "manual", int Seconds = 0, int FadeMs = 0);
public record SceneCommand(long Version, string Action, Guid Id, string Name = "", string Mode = "manual",
    int Seconds = 0, int FadeMs = 0, Guid? NextId = null);
public record SceneProgress(long Version, Scene[] Items, int Current = 0, long? DueAt = null,
    bool Missed = false, Guid[]? Fading = null, long FadeUntil = 0, int FadeMs = 0, bool BackgroundOnly = false);

public sealed partial class BoardStore
{
    private const int MaxScenes = 100;
    private SceneProgress scenes = new(0, [new(Guid.NewGuid(), "", [])]);
    private long sceneGeneration;
    private ITimer? sceneTimer;
    private (Guid SceneId, HashSet<Guid> Elements)? visibleBeforeBackground;
    private (long Version, string Mode, int Seconds, long Deadline, long Remaining)? pausedAdvance;
    private Scene CurrentScene => scenes.Items[scenes.Current];

    private void ResetScenes()
    {
        CancelSceneTimer();
        visibleBeforeBackground = null;
        scenes = new(scenes.Version + 1, [new(Guid.NewGuid(), "", elements.Select(e => e.Id).ToArray())]);
    }

    private void SetMembers(Scene scene, Guid[] ids)
    {
        scenes = scenes with
        {
            Version = scenes.Version + 1,
            Items = scenes.Items.Select(s => s.Id == scene.Id ? s with { Elements = ids } : s).ToArray()
        };
    }

    private Scene SceneForElement(Guid id) => scenes.Items.First(s => s.Elements.Contains(id));

    private void RemoveSceneElement(Guid id)
    {
        var owner = SceneForElement(id);
        SetMembers(owner, owner.Elements.Where(key => key != id).ToArray());
    }

    private static bool ValidSettings(SceneCommand command) =>
        command.Name is { Length: <= 60 } && command.FadeMs is >= 0 and <= 5000 &&
        command.Mode switch
        {
            "manual" => true,
            "delay" => command.Seconds is >= 1 and <= 86400,
            "time" => command.Seconds is >= 0 and < 86400,
            _ => false
        };

    public BoardSnapshot? ControlScenes(SceneCommand command)
    {
        lock (gate)
        {
            if (command.Version != scenes.Version) return null;
            var index = Array.FindIndex(scenes.Items, s => s.Id == command.Id);
            if (index < 0) return null;

            switch (command.Action)
            {
                case "stop" or "resume" when index == scenes.Current && pausedAdvance is { } pause
                    && pause.Version == scenes.Version:
                    pausedAdvance = null;
                    if (command.Action == "stop") break;
                    scenes = scenes with
                    {
                        Items = scenes.Items.Select(s => s.Id == command.Id
                            ? s with { Mode = pause.Mode, Seconds = pause.Seconds } : s).ToArray()
                    };
                    ScheduleNextScene(pause.Mode == "delay"
                        ? clock.GetUtcNow().AddMilliseconds(pause.Remaining)
                        : DateTimeOffset.FromUnixTimeMilliseconds(pause.Deadline));
                    break;
                case "jump" when index != scenes.Current:
                    MoveToScene(index, CurrentScene.FadeMs);
                    break;
                case "background" when index == scenes.Current && !scenes.BackgroundOnly:
                    EnterScene(scenes.Items.Length, rememberVisible: true);
                    break;
                case "foreground" when index == scenes.Current && scenes.BackgroundOnly:
                    EnterScene(index, CurrentScene.FadeMs, restoreVisible: true);
                    break;
                case "next" when index == scenes.Current && (!scenes.BackgroundOnly || index + 1 < scenes.Items.Length):
                    MoveToScene(index + 1, CurrentScene.FadeMs);
                    break;
                case "previous" when index == scenes.Current && index > 0:
                    MoveToScene(index - 1, scenes.Items[index - 1].FadeMs);
                    break;
                default:
                    if (!EditScenes(command, index)) return null;
                    break;
            }
            PublishScenes();
            return SnapshotCore();
        }
    }

    private void PublishScenes()
    {
        scenes = scenes with { Version = scenes.Version + 1 };
        Publish();
    }

    private bool EditScenes(SceneCommand command, int index)
    {
        var items = scenes.Items.ToList();
        var item = items[index];
        var current = CurrentScene;
        switch (command.Action)
        {
            case "add" when items.Count < MaxScenes:
                items.Add(new(Guid.NewGuid(), "", []));
                break;
            case "copy" when items.Count < MaxScenes && elements.Count + item.Elements.Length <= MaxElements:
                items.Add(CopyScene(item));
                break;
            case "edit" when ValidSettings(command):
                if (command.NextId is { } next && (index + 1 >= items.Count || items[index + 1].Id != next))
                    return false;
                items[index] = item with { Name = command.Name.Trim(), Mode = command.Mode,
                    Seconds = command.Seconds, FadeMs = command.FadeMs };
                break;
            case "remove" when item.Id != current.Id:
                // 接続先が変わる区間では、元の自動進行と切替効果を解除する。
                if (index > 0)
                    items[index - 1] = items[index - 1] with { Mode = "manual", Seconds = 0, FadeMs = 0 };
                items.RemoveAt(index);
                elements.RemoveAll(e => item.Elements.Contains(e.Id));
                foreach (var id in item.Elements)
                {
                    images.Remove(id);
                    raffles.Remove(id);
                }
                break;
            default:
                return false;
        }

        // 複製元の設定を引き継いだ後、本番だけを手動にする。再開は追加直後の版に限る。
        if (command.Action is "add" or "copy" && scenes.Current == scenes.Items.Length - 1
            && scenes.DueAt is { } deadline)
        {
            pausedAdvance = (scenes.Version + 1, current.Mode, current.Seconds, deadline,
                Math.Max(0, deadline - clock.GetUtcNow().ToUnixTimeMilliseconds()));
            items[scenes.Current] = current with { Mode = "manual", Seconds = 0 };
        }

        scenes = scenes with { Items = items.ToArray(), Current = items.FindIndex(s => s.Id == current.Id) };
        // 後続シーンの編集中も、本番の残り時間は維持する。
        if (current.Mode != CurrentScene.Mode || current.Seconds != CurrentScene.Seconds)
            ScheduleNextScene();
        return true;
    }

    private Scene CopyScene(Scene source)
    {
        var copies = elements.Where(e => source.Elements.Contains(e.Id)).Select(e =>
        {
            var id = Guid.NewGuid();
            if (images.TryGetValue(e.Id, out var image)) images.Add(id, image);
            return e with { Id = id, Visible = false, DisplaySchedule = null, AlarmSchedule = null,
                Playback = e.Playback is null ? null : new(Speed: e.Playback.Speed), Raffle = null };
        }).ToArray();
        elements.AddRange(copies);
        return source with { Id = Guid.NewGuid(), Name = "", Elements = copies.Select(e => e.Id).ToArray() };
    }

    private void MoveToScene(int index, int fadeMs)
    {
        // 背景表示中の移動では復帰先だけを変更し、映像とタイマーは切り替えない。
        if (scenes.BackgroundOnly)
            scenes = scenes with { Current = index };
        else
            EnterScene(index, fadeMs);
    }

    private void EnterScene(int index, int? transitionMs = null, bool rememberVisible = false, bool restoreVisible = false)
    {
        var now = clock.GetUtcNow();
        // 背景表示中は、戻り先として直前のシーンを保持する。
        var backgroundOnly = index == scenes.Items.Length;
        var target = backgroundOnly ? null : scenes.Items[index];
        var fade = transitionMs ?? CurrentScene.FadeMs;
        // 手動で背景に切り替えた場合は、復帰時に非表示・予約中の要素を出さない。
        var restore = restoreVisible && visibleBeforeBackground is { } saved && saved.SceneId == target?.Id
            ? saved.Elements : null;
        visibleBeforeBackground = rememberVisible ? (CurrentScene.Id, new HashSet<Guid>()) : null;
        List<Guid> fading = [];
        for (int i = 0; i < elements.Count; i++)
        {
            var element = elements[i];
            var show = target is not null && target.Elements.Contains(element.Id) && element.Kind != "alarm"
                && (restore is null || restore.Contains(element.Id));
            var waiting = element.DisplaySchedule?.At > now;
            if (!show && element.Visible && !waiting)
            {
                visibleBeforeBackground?.Elements.Add(element.Id);
                if (fade > 0) fading.Add(element.Id);
            }
            var playback = element.Playback;
            if (!show && playback?.StartedAt is not null)
                playback = playback with { Offset = playback.PositionAt(now), StartedAt = null };
            elements[i] = element with { Visible = show, DisplaySchedule = null, AlarmSchedule = null, Playback = playback };
        }
        scenes = scenes with { Current = backgroundOnly ? scenes.Current : index,
            BackgroundOnly = backgroundOnly, Fading = fading.ToArray(),
            FadeUntil = now.ToUnixTimeMilliseconds() + fade, FadeMs = fade };
        ScheduleNextScene();
    }

    private void CancelSceneTimer()
    {
        sceneGeneration++;
        sceneTimer?.Dispose();
        sceneTimer = null;
    }

    private void ScheduleNextScene(DateTimeOffset? resumeAt = null)
    {
        CancelSceneTimer();
        var now = clock.GetUtcNow();
        var target = scenes.BackgroundOnly ? null : CurrentScene;
        DateTimeOffset? due = resumeAt;
        if (due is null && target?.Mode == "delay") due = now.AddSeconds(target.Seconds);
        if (due is null && target?.Mode == "time")
        {
            var at = clock.GetLocalNow().Date.AddSeconds(target.Seconds);
            if (!clock.LocalTimeZone.IsInvalidTime(at))
                due = new DateTimeOffset(at, clock.LocalTimeZone.GetUtcOffset(at));
        }
        bool missed = target?.Mode == "time" && (due is null || due <= now);
        if (missed) due = null;
        scenes = scenes with { DueAt = due?.ToUnixTimeMilliseconds(), Missed = missed };
        if (due is not { } deadline) return;

        var generation = sceneGeneration;
        sceneTimer = clock.CreateTimer(_ =>
        {
            lock (gate)
            {
                if (generation != sceneGeneration) return;
                EnterScene(scenes.Current + 1);
                PublishScenes();
            }
        }, null, deadline > now ? deadline - now : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }
}
