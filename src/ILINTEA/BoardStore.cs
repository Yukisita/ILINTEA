using System.Threading.Channels;

namespace ILINTEA;

// One in-memory board: property patches are serialized so editing text does not overwrite another user's placement.
public sealed partial class BoardStore(TimeProvider? timeProvider = null)
{
    public const int MaxElements = 20;
    public const int HighlightDurationSeconds = 5;
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private readonly object gate = new();
    private readonly List<Element> elements = [];
    private readonly Dictionary<Guid, ImageData> images = [];
    private readonly Dictionary<Guid, Channel<BoardSnapshot>> subscribers = [];
    private readonly Dictionary<Guid, Raffle> raffles = [];
    private long revision;
    private CanvasSettings canvas = new();
    private ScreenHighlight? highlight;
    private ITimer? displayTimer;
    private DateTimeOffset? nextDisplayAt;

    public BoardSnapshot Snapshot()
    {
        lock (gate) return SnapshotCore();
    }

    internal RaffleRosterReview? ReviewRaffleRoster(Guid elementId)
    {
        lock (gate) return raffles.GetValueOrDefault(elementId)?.Review();
    }

    internal BoardSnapshot? ConfigureRaffle(Guid elementId, Guid? expectedId, RaffleCsv? roster, int? winnerCount,
        bool confirmVisible = false)
    {
        lock (gate)
        {
            var element = elements.Find(item => item.Id == elementId && item.Kind == "raffle");
            if (element is null || (roster is null && !confirmVisible && element.Visible &&
                !(element.DisplaySchedule?.At > clock.GetUtcNow()))) return null;
            var raffle = raffles.GetValueOrDefault(elementId) ?? new();
            if (!raffle.Configure(expectedId, roster, winnerCount)) return null;
            raffles[elementId] = raffle;
            Publish();
            return SnapshotCore();
        }
    }

    internal BoardSnapshot? ConfigureRafflePresentation(Guid elementId, Guid? expectedId,
        string? presentation = null, int? durationSeconds = null)
    {
        lock (gate)
        {
            var index = elements.FindIndex(item => item.Id == elementId && item.Kind == "raffle");
            var raffle = raffles.GetValueOrDefault(elementId)?.Snapshot;
            if (index < 0 || raffle?.Id != expectedId || raffle?.Phase is "shuffling" or "stopped")
                return null;
            var current = elements[index];
            var updated = current with
            {
                RafflePresentation = presentation switch
                {
                    null => current.RafflePresentation,
                    "shuffle" => null,
                    _ => presentation
                },
                RaffleDurationSeconds = durationSeconds ?? current.RaffleDurationSeconds
            };
            if (updated != current)
            {
                elements[index] = updated;
                Publish();
            }
            return SnapshotCore();
        }
    }

    /// <summary>抽選の現在の状態に応じて操作を実行します。</summary>
    /// <param name="elementId">抽選要素のID。</param>
    /// <param name="id">操作対象の抽選状態ID。</param>
    /// <param name="action">抽選操作。</param>
    /// <param name="allowHidden">非表示状態でも操作を許可するか。</param>
    internal BoardSnapshot? ControlRaffle(Guid elementId, Guid id, string action, bool allowHidden = false)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            var element = elements.Find(item => item.Id == elementId);
            if (element is not { Kind: "raffle" } ||
                (!allowHidden && (!element.Visible || element.DisplaySchedule?.At > now)) ||
                !raffles.TryGetValue(elementId, out var raffle)) return null;
            var delay = raffle.Control(id, action, now, element.RafflePresentation,
                element.RaffleDurationSeconds ?? Raffle.DefaultDurationSeconds);
            if (delay is null) return null;
            if (delay > TimeSpan.Zero) _ = FinishRaffleAsync(elementId, raffle.Snapshot!.Id, delay.Value);
            Publish();
            return SnapshotCore();
        }
    }

    private async Task FinishRaffleAsync(Guid elementId, Guid id, TimeSpan delay)
    {
        await Task.Delay(delay, clock);
        lock (gate)
        {
            if (raffles.TryGetValue(elementId, out var raffle) && raffle.Finish(id)) Publish();
        }
    }

    public BoardSnapshot HighlightScreen()
    {
        lock (gate)
        {
            highlight = new(Guid.NewGuid(), clock.GetUtcNow().AddSeconds(HighlightDurationSeconds));
            Publish();
            return SnapshotCore();
        }
    }

    public BoardSnapshot? ClearHighlight(Guid id)
    {
        lock (gate)
        {
            if (highlight?.Id != id) return null;
            highlight = null;
            Publish();
            return SnapshotCore();
        }
    }

    internal BoardBackupState CaptureBackup()
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            return new(canvas, elements.Select(element => element with
            {
                Visible = EntryVisibility(element, now),
                DisplaySchedule = null,
                AlarmSchedule = null
            }).ToArray(), new(images), scenes.Items);
        }
    }

    internal BoardSnapshot RestoreBackup(BoardBackupState backup)
    {
        // Fresh IDs isolate restored elements from stale edits and cached images in other clients.
        var ids = backup.Elements.ToDictionary(element => element.Id, _ => Guid.NewGuid());
        var restoredImages = backup.Images.ToDictionary(pair => ids[pair.Key], pair => pair.Value);
        var restoredScenes = backup.Scenes.Select(scene => scene with
        {
            Id = Guid.NewGuid(),
            Elements = scene.Elements.Select(id => ids[id]).ToArray()
        }).ToArray();
        var first = restoredScenes[0].Elements;
        var restored = backup.Elements.Select(element => element with
        {
            Id = ids[element.Id],
            ShowOnEntry = element.Visible,
            Visible = element.Visible && first.Contains(ids[element.Id])
        }).ToArray();
        lock (gate)
        {
            canvas = backup.Canvas;
            highlight = null;
            elements.Clear();
            elements.AddRange(restored.Select(ClampElementBounds));
            RestoreScenes(restoredScenes);
            images.Clear();
            raffles.Clear();
            foreach (var image in restoredImages) images.Add(image.Key, image.Value);
            Publish();
            return SnapshotCore();
        }
    }

    public (Guid Id, ChannelReader<BoardSnapshot> Reader) Subscribe()
    {
        lock (gate)
        {
            var id = Guid.NewGuid();
            var channel = Channel.CreateBounded<BoardSnapshot>(new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropOldest
            });
            subscribers.Add(id, channel);
            channel.Writer.TryWrite(SnapshotCore());
            return (id, channel.Reader);
        }
    }

    public void Unsubscribe(Guid id)
    {
        lock (gate)
        {
            if (subscribers.Remove(id, out var channel)) channel.Writer.TryComplete();
        }
    }

    public Element? Add(string kind, ImageData? image = null, string? text = null, string? countdownText = null, Guid? sceneId = null)
    {
        lock (gate)
        {
            var owner = sceneId is null ? CurrentScene : scenes.Items.FirstOrDefault(s => s.Id == sceneId);
            if (owner is null || elements.Count >= MaxElements) return null;
            var element = (kind switch
            {
                "clock" => new Element(Guid.NewGuid(), kind, 1320, 36, 552, 132, Align: "right"),
                "image" => new Element(Guid.NewGuid(), kind, 120, 660, 360, 270),
                "script" => new Element(Guid.NewGuid(), kind, 120, 210, 1680, 630, text ?? "", 72, Playback: new()),
                "alarm" => new Element(Guid.NewGuid(), kind, 120, 780, 1440, 240,
                    text ?? "", 60, CountdownText: countdownText ?? ""),
                "raffle" => new Element(Guid.NewGuid(), kind, 120, 180, 1350, 540, Align: "center",
                    RaffleButton: RaffleButtonLayout.Default),
                _ => new Element(Guid.NewGuid(), kind, 120, 180, 1350, 270, "", 84)
            }) with { Visible = false, ShowOnEntry = kind != "alarm" && (scenes.BackgroundOnly || owner.Id != CurrentScene.Id),
                AutoFit = kind is "text" or "clock" or "alarm" or "raffle" };
            element = ScaleElement(element, canvas.Width / CanvasSettings.BaseWidth, canvas.Height / CanvasSettings.BaseHeight);
            elements.Insert(0, element);
            SetMembers(owner, [element.Id, .. owner.Elements]);
            if (image is not null) images.Add(element.Id, image);
            Publish();
            return element;
        }
    }

    /// <summary>現在のフォントに対する設定を検証し、要素を更新する。</summary>
    /// <param name="id">要素ID。</param>
    /// <param name="patch">更新する設定。</param>
    /// <param name="sceneVersion">表示状態確認時のシーンバージョン。</param>
    /// <param name="fonts">登録済みフォント。</param>
    /// <param name="conflict">シーンとの競合が発生したか。</param>
    /// <param name="invalidFont">フォント設定が無効か。</param>
    internal Element? Update(Guid id, ElementPatch patch, long? sceneVersion, FontCatalog fonts,
        out bool conflict, out bool invalidFont)
    {
        lock (gate)
        {
            var current = elements.Find(element => element.Id == id);
            invalidFont = (patch.FontId is { } fontId && !fonts.Contains(fontId)) ||
                (current is { Kind: not "image" } && patch.FontWeight is > 0 &&
                    !fonts.SupportsWeight(patch.FontId ?? current.FontId, patch.FontWeight.Value));
            conflict = false;
            return invalidFont ? null : Update(id, patch, sceneVersion, out conflict);
        }
    }

    public Element? Update(Guid id, ElementPatch patch, long? sceneVersion, out bool conflict)
    {
        lock (gate)
        {
            var visibility = patch.Visible is not null || patch.ShowOnEntry is not null;
            conflict = visibility && sceneVersion is not null && sceneVersion != scenes.Version
                && elements.Any(e => e.Id == id);
            if (conflict) return null;

            var result = Update(id, patch);
            conflict = result is null && visibility && elements.Any(e => e.Id == id);
            return result;
        }
    }

    public Element? Update(Guid id, ElementPatch patch) =>
        UpdateElement(id, current =>
        {
            var now = clock.GetUtcNow();
            var playback = current.Playback;
            // 進行中に表示先が変わっても、準備用の操作では本番表示を変更しない。
            var live = !scenes.BackgroundOnly && CurrentScene.Elements.Contains(id);
            if (patch.ShowOnEntry is not null && (live || current.Kind == "alarm")) return null;
            if (patch.Visible is not null && !live) return null;
            if (patch.Visible is false && playback?.StartedAt is not null)
                playback = playback with { Offset = playback.PositionAt(now), StartedAt = null };
            else if (patch.Visible is true && current.DisplaySchedule?.At > now && playback?.StartedAt is not null)
                playback = playback with { Offset = playback.PositionAt(now), StartedAt = now };
            if (patch.Text is not null && patch.Text != current.Text && playback is not null)
                playback = playback with { Offset = 0, StartedAt = null };
            return ClampElementBounds(current with
            {
                X = patch.X ?? current.X,
                Y = patch.Y ?? current.Y,
                Width = patch.Width ?? current.Width,
                Height = patch.Height ?? current.Height,
                Text = patch.Text ?? current.Text,
                FontSize = patch.FontSize ?? current.FontSize,
                FontId = current.Kind == "image" ? current.FontId : patch.FontId ?? current.FontId,
                FontWeight = current.Kind == "image" ? 0 : patch.FontWeight ??
                    (patch.FontId is { } fontId && fontId != current.FontId ? 0 : current.FontWeight),
                AutoFit = current.Kind is "text" or "clock" or "alarm" or "raffle" && (patch.AutoFit ?? current.AutoFit),
                Color = patch.Color ?? current.Color,
                BackgroundColor = patch.BackgroundColor ?? current.BackgroundColor,
                Padding = patch.Padding ?? current.Padding,
                Border = patch.Border ?? current.Border,
                Align = patch.Align ?? current.Align,
                Visible = patch.Visible ?? current.Visible,
                ShowOnEntry = patch.ShowOnEntry ?? patch.Visible ?? current.ShowOnEntry,
                CountdownText = patch.CountdownText ?? current.CountdownText,
                ClockHourFormat = patch.ClockHourFormat ?? current.ClockHourFormat,
                ClockShowSeconds = patch.ClockShowSeconds ?? current.ClockShowSeconds,
                Playback = playback,
                RaffleButton = current.RaffleButton is { } button ? button with
                {
                    X = patch.RaffleButtonX ?? button.X, Y = patch.RaffleButtonY ?? button.Y,
                    Width = patch.RaffleButtonWidth ?? button.Width, Height = patch.RaffleButtonHeight ?? button.Height,
                    BackgroundColor = patch.RaffleButtonBackgroundColor ?? button.BackgroundColor,
                    Padding = patch.RaffleButtonPadding ?? button.Padding,
                    Border = patch.RaffleButtonBorder ?? button.Border
                } : null,
                // Showing an alarm must retain its deadline; hiding it disarms it immediately.
                DisplaySchedule = patch.Visible is not null ? null : current.DisplaySchedule,
                AlarmSchedule = patch.Visible is false ? null : current.AlarmSchedule
            });
        });

    public BoardSnapshot? Move(Guid id, int offset)
    {
        lock (gate)
        {
            if (offset is not (-1 or 1)) return null;
            var index = elements.FindIndex(element => element.Id == id);
            if (index < 0) return null;
            var members = SceneForElement(id).Elements;
            var target = index + offset;
            while (target >= 0 && target < elements.Count && !members.Contains(elements[target].Id)) target += offset;
            if (target < 0 || target >= elements.Count) return SnapshotCore();
            var element = elements[index];
            elements.RemoveAt(index);
            elements.Insert(target, element);
            Publish();
            return SnapshotCore();
        }
    }

    public enum RemovalResult { Removed, Missing, Conflict }

    public RemovalResult Remove(Guid id, long? confirmedSceneVersion = null)
    {
        lock (gate)
        {
            var element = elements.Find(item => item.Id == id);
            if (element is null) return RemovalResult.Missing;

            // 表示予約の発火やシーン切替と競合しないよう、削除と同じロック内で確認する。
            var onAir = element.Visible && !(element.DisplaySchedule?.At > clock.GetUtcNow());
            if (confirmedSceneVersion is { } version ? version != scenes.Version : onAir)
                return RemovalResult.Conflict;

            elements.Remove(element);
            RemoveSceneElement(id);
            images.Remove(id);
            raffles.Remove(id);
            Publish();
            return RemovalResult.Removed;
        }
    }

    public ImageData? GetImage(Guid id)
    {
        lock (gate) return images.GetValueOrDefault(id);
    }

    public Element? ReplaceImage(Guid id, ImageData image) =>
        UpdateElement(id, element =>
        {
            images[id] = image;
            return element with { ImageRevision = element.ImageRevision + 1 };
        }, kind: "image");

    public Element? ControlScript(Guid id, ScriptControl control) =>
        UpdateElement(id, element =>
        {
            // Visible also covers a pending display, whose playback starts at the scheduled time.
            if (control.Action == "play" && !element.Visible) return null;
            var playback = element.Playback!;
            var now = clock.GetUtcNow();
            var position = playback.PositionAt(now);
            var start = element.DisplaySchedule?.At > now ? element.DisplaySchedule.At : now;
            playback = control.Action switch
            {
                "play" => playback with { StartedAt = playback.StartedAt ?? start },
                "pause" => playback with { Offset = position, StartedAt = null },
                "reset" => playback with { Offset = 0, StartedAt = null },
                "speed" => playback with { Speed = control.Speed!.Value, Offset = position, StartedAt = playback.StartedAt is null ? null : start },
                _ => playback
            };
            return element with { Playback = playback };
        }, kind: "script");

    public Element? ScheduleDisplay(Guid id, int delaySeconds, DateTimeOffset? alarmAt = null) =>
        UpdateElement(id, element =>
        {
            var now = clock.GetUtcNow();
            if (delaySeconds is < 1 or > 86400 ||
                (element.Kind == "alarm" && (alarmAt is null || alarmAt <= now))) return null;
            var schedule = new DisplaySchedule(Guid.NewGuid(), now.AddSeconds(delaySeconds));
            var playback = element.Playback;
            if (playback?.StartedAt is not null)
                playback = playback with { Offset = playback.PositionAt(now), StartedAt = schedule.At };
            // Reserve display and the alarm deadline together, without briefly putting the alarm on air.
            return element with
            {
                Visible = true, ShowOnEntry = false, DisplaySchedule = schedule, Playback = playback,
                AlarmSchedule = element.Kind == "alarm"
                    ? new(Guid.NewGuid(), alarmAt!.Value.ToUniversalTime(), now) : element.AlarmSchedule
            };
        });

    public bool CancelDisplay(Guid id, Guid scheduleId) =>
        UpdateElement(id, element =>
        {
            var now = clock.GetUtcNow();
            if (element.DisplaySchedule?.Id != scheduleId || element.DisplaySchedule.At <= now) return null;
            var playback = element.Playback;
            if (playback is not null) playback = playback with { Offset = playback.PositionAt(now), StartedAt = null };
            return element with { Visible = false, ShowOnEntry = false, DisplaySchedule = null, AlarmSchedule = null, Playback = playback };
        }) is not null;

    public Element? ScheduleAlarm(Guid id, ScheduleAlarm request) =>
        UpdateElement(id, element =>
        {
            var now = clock.GetUtcNow();
            if (request.At <= now) return null;
            return element with
            {
                Visible = true,
                AlarmSchedule = new(Guid.NewGuid(), request.At.ToUniversalTime(), now)
            };
        }, kind: "alarm");

    public bool CancelAlarm(Guid id, Guid scheduleId) =>
        UpdateElement(id, element => element.AlarmSchedule?.Id != scheduleId ? null : element with
        {
            Visible = false, DisplaySchedule = null, AlarmSchedule = null
        }, kind: "alarm") is not null;

    // Lookup, mutation and publication share one lock; rejected updates publish nothing.
    private Element? UpdateElement(Guid id, Func<Element, Element?> update, string? kind = null)
    {
        lock (gate)
        {
            var index = elements.FindIndex(element => element.Id == id && (kind is null || element.Kind == kind));
            if (index < 0) return null;
            var updated = update(elements[index]);
            if (updated is null || (updated.Visible && (scenes.BackgroundOnly || !CurrentScene.Elements.Contains(id)))) return null;
            elements[index] = updated;
            Publish();
            return updated;
        }
    }

    public CanvasSettings UpdateCanvas(CanvasPatch patch)
    {
        lock (gate)
        {
            var updated = new CanvasSettings(patch.AspectRatio ?? canvas.AspectRatio,
                patch.BackgroundColor ?? canvas.BackgroundColor);
            if (updated == canvas) return canvas;
            var scaleX = updated.Width / canvas.Width;
            var scaleY = updated.Height / canvas.Height;
            canvas = updated;
            if (scaleX != 1 || scaleY != 1)
                for (var i = 0; i < elements.Count; i++) elements[i] = ScaleElement(elements[i], scaleX, scaleY);
            Publish();
            return canvas;
        }
    }

    private Element ScaleElement(Element element, double scaleX, double scaleY) => ClampElementBounds(element with
    {
        X = element.X * scaleX,
        Y = element.Y * scaleY,
        Width = element.Width * scaleX,
        Height = element.Height * scaleY,
        RaffleButton = element.RaffleButton?.Scale(scaleX, scaleY)
    });

    private Element ClampElementBounds(Element element)
    {
        var bounds = canvas.ClampBounds(element.X, element.Y, element.Width, element.Height);
        return element with
        {
            X = bounds.X, Y = bounds.Y, Width = bounds.Width, Height = bounds.Height,
            RaffleButton = element.RaffleButton?.Clamp(canvas)
        };
    }

    private BoardSnapshot SnapshotCore() => SnapshotCore(clock.GetUtcNow());

    private BoardSnapshot SnapshotCore(DateTimeOffset now)
    {
        return new(revision, now.ToUnixTimeMilliseconds(), elements.Select(element =>
        {
            if (element.DisplaySchedule is { } schedule && schedule.At <= now)
                element = element with { DisplaySchedule = schedule with { Pending = false } };
            return raffles.TryGetValue(element.Id, out var raffle) ? element with { Raffle = raffle.Snapshot } : element;
        }).ToArray(),
            canvas, highlight?.Until > now ? highlight : null, scenes);
    }

    // 端末の時計だけで予約表示を開始させず、次の期限に最新の状態を全端末へ配信する。
    private void ScheduleDisplayUpdate(DateTimeOffset now)
    {
        var next = elements.Select(e => e.DisplaySchedule?.At).Where(at => at > now).Min();
        if (next == nextDisplayAt) return;
        displayTimer?.Dispose();
        displayTimer = null;
        nextDisplayAt = next;
        if (next is not { } deadline) return;

        displayTimer = clock.CreateTimer(_ =>
        {
            lock (gate)
            {
                if (nextDisplayAt != deadline) return;
                var remaining = deadline - clock.GetUtcNow();
                if (remaining > TimeSpan.Zero)
                    displayTimer!.Change(remaining, Timeout.InfiniteTimeSpan);
                else
                    Publish();
            }
        }, null, deadline - now, Timeout.InfiniteTimeSpan);
    }

    private void Publish()
    {
        revision++;
        var now = clock.GetUtcNow();
        ScheduleDisplayUpdate(now);
        var snapshot = SnapshotCore(now);
        foreach (var channel in subscribers.Values) channel.Writer.TryWrite(snapshot);
    }
}
