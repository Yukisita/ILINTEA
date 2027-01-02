using ILINTEA;

var passed = 0;
Run("Patches clamp element size and position to the canvas", () =>
{
    var board = new BoardStore();
    var id = board.Add("text")!.Id;
    var element = board.Update(id, Patch(x: -100, y: 9000, width: 1, height: 9000))!;
    Equal(0, element.X);
    Equal(0, element.Y);
    Equal(120, element.Width);
    Equal(1080, element.Height);
    element = board.Update(id, Patch(x: 9000, y: 9000, width: 9000, height: 1))!;
    Equal(0, element.X);
    Equal(1008, element.Y);
    Equal(1920, element.Width);
    Equal(72, element.Height);
});

Run("Partial patches retain placement and unrelated properties", () =>
{
    var board = new BoardStore();
    var original = board.Add("text")!;
    var updated = board.Update(original.Id, Patch(text: "updated"))!;
    Equal(original with { Text = "updated" }, updated);
});

Run("New text, clocks and alarms enable auto-fit; toggling retains manual size and placement", () =>
{
    var board = new BoardStore();
    foreach (var kind in new[] { "text", "clock", "alarm", "script", "image" })
    {
        var original = board.Add(kind)!;
        var supported = kind is "text" or "clock" or "alarm";
        Equal(supported, original.AutoFit);
        var manual = board.Update(original.Id, Patch() with { FontSize = 96, AutoFit = false })!;
        Equal(original with { FontSize = 96, AutoFit = false }, manual);
        var automatic = board.Update(original.Id, Patch() with { AutoFit = true })!;
        Equal(manual with { AutoFit = supported }, automatic);
        var edited = board.Update(original.Id, Patch(text: "updated"))!;
        Equal(automatic with { Text = "updated" }, edited);
        var disabled = board.Update(original.Id, Patch() with { AutoFit = false })!;
        Equal(edited with { AutoFit = false }, disabled);
    }
});

Run("Clock display settings default to 24-hour with seconds and remain independent per element", () =>
{
    var board = new BoardStore();
    var first = board.Add("clock")!;
    var second = board.Add("clock")!;
    Equal(24, first.ClockHourFormat);
    Assert(first.ClockShowSeconds, "New clock hides seconds");
    var updated = board.Update(first.Id, Patch() with { ClockHourFormat = 12, ClockShowSeconds = false })!;
    Equal(first with { ClockHourFormat = 12, ClockShowSeconds = false }, updated);
    Equal(second, board.Snapshot().Elements.Single(element => element.Id == second.Id));
    updated = board.Update(first.Id, Patch(x: 100))!;
    Equal(12, updated.ClockHourFormat);
    Assert(!updated.ClockShowSeconds, "Unrelated edit reset the clock display");
    updated = board.Update(first.Id, Patch() with { ClockShowSeconds = true })!;
    Equal(12, updated.ClockHourFormat);
    Assert(updated.ClockShowSeconds, "Seconds could not be re-enabled");
});

Run("Clock hour format validation accepts only 12 or 24", () =>
{
    foreach (var format in new int?[] { null, 12, 24 })
        Assert((Patch() with { ClockHourFormat = format }).IsValid(), "Valid hour format rejected");
    foreach (var format in new[] { -1, 0, 11, 13, 23, 25, int.MaxValue })
        Assert(!(Patch() with { ClockHourFormat = format }).IsValid(), "Invalid hour format accepted");
});

Run("Custom ratios use the FHD long edge and leave space for minimum element bounds", () =>
{
    foreach (var (ratio, width, height) in new[] { ("16:9", 1920, 1080), ("4:3", 1920, 1440),
        ("21:9", 1920, 823), ("9:21", 823, 1920), ("16:10", 1920, 1200),
        ("9:16", 1080, 1920), ("1:16", 120, 1920), ("3840:2160", 1920, 1080) })
    {
        Assert(new CanvasPatch(ratio, null).IsValid(), ratio);
        var canvas = new CanvasSettings(ratio);
        Equal(width, canvas.Width);
        Equal(height, canvas.Height);
    }
    foreach (var ratio in new[] { "", "1", "0:1", "1:0", "-1:1", "1.5:1", "1:2:3", "1:17", "27:1", "10000:9999", "1:1 " })
        Assert(!new CanvasPatch(ratio, null).IsValid(), ratio);
});

Run("Aspect ratio changes scale position and size proportionally", () =>
{
    var board = new BoardStore();
    var id = board.Add("text")!.Id;
    board.Update(id, Patch(x: 200, y: 100, width: 400, height: 200));
    board.UpdateCanvas(new("9:16", null));
    var element = board.Snapshot().Elements.Single();
    Equal(113, element.X);
    Equal(178, element.Y);
    Equal(225, element.Width);
    Equal(356, element.Height);
});

Run("Custom ratios keep element and raffle button fields on whole pixels", () =>
{
    var board = new BoardStore();
    board.UpdateCanvas(new("21:9", null));
    var text = board.Add("text")!;
    Equal(137, text.Y);
    Equal(206, text.Height);
    var raffle = board.Add("raffle")!;
    board.Update(raffle.Id, Patch(x: 1799.5, y: 750.5, width: 120.5, height: 72.5) with
    {
        RaffleButtonX = 1799.5, RaffleButtonY = 750.5, RaffleButtonWidth = 120.5, RaffleButtonHeight = 72.5
    });
    foreach (var ratio in new[] { "21:9", "9:21", "3440:1440", "16:9" })
    {
        var canvas = board.UpdateCanvas(new(ratio, null));
        void Check(double x, double y, double width, double height)
        {
            Assert(new[] { x, y, width, height }.All(double.IsInteger), "Fractional layout value");
            Assert(x >= 0 && y >= 0 && x + width <= canvas.Width && y + height <= canvas.Height, "Outside canvas");
        }
        foreach (var item in board.Snapshot().Elements)
        {
            Check(item.X, item.Y, item.Width, item.Height);
            if (item.RaffleButton is { } button) Check(button.X, button.Y, button.Width, button.Height);
        }
    }
});

Run("Elements stay within every supported canvas after creation and resizing", () =>
{
    var board = new BoardStore();
    foreach (var ratio in new[] { "16:9", "4:3", "1:1", "3:4", "9:16", "3440:1440", "1:16", "26:1", "16:9" })
    {
        board.UpdateCanvas(new(ratio, null));
        var added = board.Add("clock")!;
        board.Update(added.Id, Patch(x: 9000, y: 9000, width: 1, height: 1));
        var snapshot = board.Snapshot();
        foreach (var element in snapshot.Elements)
            Assert(element.Width >= 120 && element.Height >= 72 && element.X >= 0 && element.Y >= 0
                && element.X + element.Width <= snapshot.Canvas.Width
                && element.Y + element.Height <= snapshot.Canvas.Height, "Element exceeds canvas bounds");
    }
});

Run("Canvas and element colors use the same strict validation", () =>
{
    foreach (var (color, valid) in new (string?, bool)[]
    {
        (null, true), ("#123aBC", true), ("#ffffff", true),
        ("#fff", false), ("#1234567", false), ("#12345g", false),
        ("#123456\n", false), ("\n#123456", false), (" #123456", false)
    })
    {
        Equal(valid, new CanvasPatch(null, color).IsValid());
        Equal(valid, (Patch() with { Color = color }).IsValid());
    }
});

passed += ImageDataTests.Run();

Run("Snapshots and subscription events use the supplied clock", () =>
{
    var clock = new ManualTimeProvider();
    var board = new BoardStore(clock);
    var subscription = board.Subscribe();
    Assert(subscription.Reader.TryRead(out var initial), "Missing initial snapshot");
    Equal(clock.Now.ToUnixTimeMilliseconds(), initial!.ServerTime);
    clock.Now += TimeSpan.FromSeconds(10);
    board.Add("text");
    Assert(subscription.Reader.TryRead(out var updated), "Missing update event");
    Equal(clock.Now.ToUnixTimeMilliseconds(), updated!.ServerTime);
    Equal(updated.ServerTime, board.Snapshot().ServerTime);
    Equal(initial.Revision + 1, updated.Revision);
    board.Unsubscribe(subscription.Id);
});

Run("Screen highlights reach all subscribers without changing elements and expire after five seconds", () =>
{
    var clock = new ManualTimeProvider();
    var board = new BoardStore(clock);
    board.Add("text");
    var before = board.Snapshot();
    var first = board.Subscribe();
    var second = board.Subscribe();
    first.Reader.TryRead(out _);
    second.Reader.TryRead(out _);
    var snapshot = board.HighlightScreen();
    Equal(before.Revision + 1, snapshot.Revision);
    Equal(clock.Now.AddSeconds(5), snapshot.Highlight!.Until);
    Equal(before.Canvas, snapshot.Canvas);
    Assert(before.Elements.SequenceEqual(snapshot.Elements), "Highlight changed board elements");
    foreach (var subscription in new[] { first, second })
    {
        Assert(subscription.Reader.TryRead(out var published), "Subscriber missed highlight");
        Equal(snapshot.Highlight, published!.Highlight);
        Equal(snapshot.Revision, published.Revision);
        Assert(!subscription.Reader.TryRead(out _), "Highlight published extra events");
    }
    clock.Now += TimeSpan.FromMilliseconds(4999);
    Equal(snapshot.Highlight, board.Snapshot().Highlight);
    var reconnected = board.Subscribe();
    Assert(reconnected.Reader.TryRead(out var current), "Reconnect missed current board");
    Equal(snapshot.Highlight, current!.Highlight);
    clock.Now += TimeSpan.FromMilliseconds(1);
    Equal<ScreenHighlight?>(null, board.Snapshot().Highlight);
    var late = board.Subscribe();
    Assert(late.Reader.TryRead(out var expired), "Late subscriber missed initial board");
    Equal<ScreenHighlight?>(null, expired!.Highlight);
    Equal(snapshot.Revision, expired.Revision);
    foreach (var subscription in new[] { first, second, reconnected, late }) board.Unsubscribe(subscription.Id);
});

Run("Highlights can be renewed or cleared and stale cancellation cannot clear a newer highlight", () =>
{
    var clock = new ManualTimeProvider();
    var board = new BoardStore(clock);
    var old = board.HighlightScreen();
    clock.Now += TimeSpan.FromSeconds(2);
    var current = board.HighlightScreen();
    Assert(old.Highlight!.Id != current.Highlight!.Id, "Highlight reused an ID");
    Equal(clock.Now.AddSeconds(5), current.Highlight.Until);
    var subscription = board.Subscribe();
    subscription.Reader.TryRead(out _);
    Equal<BoardSnapshot?>(null, board.ClearHighlight(old.Highlight.Id));
    Equal(current.Revision, board.Snapshot().Revision);
    Equal(current.Highlight, board.Snapshot().Highlight);
    Assert(!subscription.Reader.TryRead(out _), "Stale cancellation published an event");
    var cleared = board.ClearHighlight(current.Highlight.Id)!;
    Equal<ScreenHighlight?>(null, cleared.Highlight);
    Equal(current.Revision + 1, cleared.Revision);
    Assert(subscription.Reader.TryRead(out var published), "Clear was not published");
    Equal<ScreenHighlight?>(null, published!.Highlight);
    Assert(!subscription.Reader.TryRead(out _), "Clear published extra events");
    Equal<BoardSnapshot?>(null, board.ClearHighlight(current.Highlight.Id));
    board.Unsubscribe(subscription.Id);
});

Run("Preview and hidden scripts cannot play, hiding pauses at the current position", () =>
{
    var clock = new ManualTimeProvider();
    var board = new BoardStore(clock);
    var scenes = board.Snapshot().Scenes!;
    scenes = board.ControlScenes(new(scenes.Version, "add", scenes.Items[0].Id))!.Scenes!;
    var id = board.Add("script", text: "script", sceneId: scenes.Items[1].Id)!.Id;
    var before = board.Snapshot();
    Equal<Element?>(null, board.ControlScript(id, new("play", null)));
    Equal(before.Revision, board.Snapshot().Revision);
    clock.Now += TimeSpan.FromSeconds(5);
    var live = board.ControlScenes(new(before.Scenes!.Version, "next", scenes.Items[0].Id))!;
    Equal(new ScriptPlayback(), live.Elements.Single().Playback);
    board.ControlScript(id, new("play", null));
    clock.Now += TimeSpan.FromSeconds(2);
    var hidden = board.Update(id, Patch() with { Visible = false })!;
    Equal(new ScriptPlayback(Offset: 90), hidden.Playback);
    Equal<Element?>(null, board.ControlScript(id, new("play", null)));
    clock.Now += TimeSpan.FromSeconds(5);
    var shown = board.Update(id, Patch() with { Visible = true })!;
    Equal(hidden.Playback, shown.Playback);
    var resumed = board.ControlScript(id, new("play", null))!.Playback!;
    clock.Now += TimeSpan.FromSeconds(1);
    Equal(135, resumed.PositionAt(clock.Now));
});

Run("Playback retains its position across speed changes, pause and resume", () =>
{
    var clock = new ManualTimeProvider();
    var board = new BoardStore(clock);
    var id = board.Add("script", text: "script")!.Id;
    board.Update(id, Patch() with { Visible = true });
    board.ControlScript(id, new("play", null));
    clock.Now += TimeSpan.FromSeconds(3);
    var playback = board.ControlScript(id, new("speed", 60))!.Playback!;
    Equal(135, playback.PositionAt(clock.Now));
    clock.Now += TimeSpan.FromSeconds(2);
    playback = board.ControlScript(id, new("pause", null))!.Playback!;
    Equal(255, playback.Offset);
    Equal<DateTimeOffset?>(null, playback.StartedAt);
    clock.Now += TimeSpan.FromSeconds(5);
    playback = board.ControlScript(id, new("play", null))!.Playback!;
    clock.Now += TimeSpan.FromSeconds(2);
    Equal(375, playback.PositionAt(clock.Now));
    playback = board.ControlScript(id, new("reset", null))!.Playback!;
    Equal(0, playback.Offset);
    Equal<DateTimeOffset?>(null, playback.StartedAt);
});

Run("Display deadlines publish only current reservations and expire simultaneous entries together", () =>
{
    var clock = new SceneClock();
    var board = new BoardStore(clock);
    var first = board.Add("clock")!.Id;
    var second = board.Add("text")!.Id;
    var third = board.Add("script")!.Id;
    board.ScheduleDisplay(first, 2);
    board.ScheduleDisplay(second, 2);
    board.ScheduleDisplay(third, 5);
    var subscription = board.Subscribe();
    Assert(subscription.Reader.TryRead(out var initial), "Missing initial snapshot");
    Assert(initial!.Elements.All(e => e.DisplaySchedule!.Pending), "Premature display");
    clock.Fire();
    Assert(subscription.Reader.TryRead(out var due), "Missing scheduled publication");
    Equal(2, due!.Elements.Count(e => e.DisplaySchedule?.Pending == false));
    Equal(true, due.Elements.Single(e => e.Id == third).DisplaySchedule!.Pending);
    var stale = clock.Fire;
    board.ControlScenes(new(due.Scenes!.Version, "background", due.Scenes.Items.Single().Id));
    var revision = board.Snapshot().Revision;
    stale();
    Equal(revision, board.Snapshot().Revision);
    Assert(board.Snapshot().Elements.All(e => !e.Visible), "Canceled timer revealed an element");
    board.Unsubscribe(subscription.Id);
});

Run("Scheduled playback waits until its start and cannot be canceled at or after that time", () =>
{
    var clock = new ManualTimeProvider();
    var board = new BoardStore(clock);
    var id = board.Add("script", text: "script")!.Id;
    board.Update(id, Patch() with { Visible = true });
    board.ControlScript(id, new("play", null));
    clock.Now += TimeSpan.FromSeconds(2);
    var scheduled = board.ScheduleDisplay(id, 10)!;
    var schedule = scheduled.DisplaySchedule!;
    Equal(clock.Now.AddSeconds(10), schedule.At);
    Equal<DateTimeOffset?>(schedule.At, scheduled.Playback!.StartedAt);
    clock.Now += TimeSpan.FromSeconds(9);
    var playback = board.ControlScript(id, new("speed", 50))!.Playback!;
    Equal(90, playback.PositionAt(clock.Now));
    clock.Now += TimeSpan.FromSeconds(1);
    Equal(90, playback.PositionAt(clock.Now));
    Assert(!board.CancelDisplay(id, schedule.Id), "Display canceled at its start time");
    clock.Now += TimeSpan.FromSeconds(1);
    Equal(140, playback.PositionAt(clock.Now));
    Assert(!board.CancelDisplay(id, schedule.Id), "Display canceled after its start time");
});

Run("Canceling a future display hides it and pauses playback at its current position", () =>
{
    var clock = new ManualTimeProvider();
    var board = new BoardStore(clock);
    var id = board.Add("script", text: "script")!.Id;
    board.Update(id, Patch() with { Visible = true });
    board.ControlScript(id, new("play", null));
    clock.Now += TimeSpan.FromSeconds(2);
    var schedule = board.ScheduleDisplay(id, 10)!.DisplaySchedule!;
    Assert(!board.CancelDisplay(id, Guid.NewGuid()), "Wrong schedule ID was accepted");
    Assert(board.CancelDisplay(id, schedule.Id), "Future display was not canceled");
    var element = board.Snapshot().Elements.Single();
    Assert(!element.Visible && element.DisplaySchedule is null, "Canceled display is still scheduled or visible");
    Equal(90, element.Playback!.Offset);
    Equal<DateTimeOffset?>(null, element.Playback.StartedAt);
});

Run("Every element kind supports replacing and canceling a display schedule", () =>
{
    foreach (var kind in new[] { "text", "clock", "image", "script", "alarm" })
    {
        var clock = new ManualTimeProvider();
        var board = new BoardStore(clock);
        var id = board.Add(kind)!.Id;
        var first = board.ScheduleDisplay(id, 10, clock.Now.AddMinutes(1))!;
        Assert(first.Visible, "Scheduled display was not enabled");
        Equal(clock.Now.AddSeconds(10), first.DisplaySchedule!.At);
        if (kind == "alarm") Equal(clock.Now.AddMinutes(1), first.AlarmSchedule!.At);
        if (kind == "alarm") Equal<DateTimeOffset?>(clock.Now, first.AlarmSchedule!.CreatedAt);
        else Equal<AlarmSchedule?>(null, first.AlarmSchedule);
        var updated = board.ScheduleDisplay(id, 20, clock.Now.AddMinutes(2))!;
        Equal(clock.Now.AddSeconds(20), updated.DisplaySchedule!.At);
        var revision = board.Snapshot().Revision;
        Assert(!board.CancelDisplay(id, first.DisplaySchedule.Id), "Old cancellation removed a new reservation");
        Equal(revision, board.Snapshot().Revision);
        Assert(board.CancelDisplay(id, updated.DisplaySchedule.Id), "Current reservation was not canceled");
        var canceled = board.Snapshot().Elements.Single();
        Assert(!canceled.Visible && canceled.DisplaySchedule is null && canceled.AlarmSchedule is null,
            "Canceled element remained scheduled or armed");
    }
});

Run("Delayed alarm edits retain display time and immediate display retains its deadline", () =>
{
    var clock = new ManualTimeProvider();
    var board = new BoardStore(clock);
    var id = board.Add("alarm")!.Id;
    var scheduled = board.ScheduleDisplay(id, 10, clock.Now.AddMinutes(1))!;
    var edited = board.Update(id, Patch(text: "finished") with { CountdownText = "counting" })!;
    Equal(scheduled.DisplaySchedule, edited.DisplaySchedule);
    Equal(scheduled.AlarmSchedule, edited.AlarmSchedule);
    var changed = board.ScheduleAlarm(id, new(clock.Now.AddMinutes(2)))!;
    Equal(scheduled.DisplaySchedule, changed.DisplaySchedule);
    Equal(clock.Now.AddMinutes(2), changed.AlarmSchedule!.At);
    Assert(!board.CancelAlarm(id, scheduled.AlarmSchedule!.Id), "Stale alarm stop canceled the updated deadline");
    var shown = board.Update(id, Patch() with { Visible = true })!;
    Assert(shown.Visible && shown.DisplaySchedule is null, "Alarm was not displayed immediately");
    Equal(changed.AlarmSchedule, shown.AlarmSchedule);
    Assert(!board.CancelDisplay(id, scheduled.DisplaySchedule!.Id), "Stale reservation canceled a displayed alarm");
});

Run("Hiding a delayed alarm clears both schedules and prevents a later notification", () =>
{
    var clock = new ManualTimeProvider();
    var board = new BoardStore(clock);
    var id = board.Add("alarm")!.Id;
    var scheduled = board.ScheduleDisplay(id, 10, clock.Now.AddMinutes(1))!;
    var hidden = board.Update(id, Patch() with { Visible = false })!;
    Assert(!hidden.Visible && hidden.DisplaySchedule is null && hidden.AlarmSchedule is null, "Hidden alarm retained a schedule");
    clock.Now += TimeSpan.FromMinutes(2);
    Equal(hidden, board.Snapshot().Elements.Single());
    Assert(!board.CancelDisplay(id, scheduled.DisplaySchedule!.Id), "Old display schedule is still active");
    Assert(!board.CancelAlarm(id, scheduled.AlarmSchedule!.Id), "Old alarm deadline is still active");
});

Run("An alarm's display reservation expires independently of its deadline", () =>
{
    var clock = new ManualTimeProvider();
    var board = new BoardStore(clock);
    var id = board.Add("alarm")!.Id;
    var scheduled = board.ScheduleDisplay(id, 10, clock.Now.AddSeconds(5))!;
    clock.Now += TimeSpan.FromSeconds(10);
    Assert(!board.CancelDisplay(id, scheduled.DisplaySchedule!.Id), "Display canceled after its scheduled start");
    Assert(board.CancelAlarm(id, scheduled.AlarmSchedule!.Id), "Finished alarm could not be stopped");
    var stopped = board.Snapshot().Elements.Single();
    Assert(!stopped.Visible && stopped.DisplaySchedule is null && stopped.AlarmSchedule is null, "Stopped alarm remained armed");
});

Run("Invalid delayed alarms leave the existing schedules untouched and publish nothing", () =>
{
    var clock = new ManualTimeProvider();
    var board = new BoardStore(clock);
    var id = board.Add("alarm")!.Id;
    board.ScheduleDisplay(id, 10, clock.Now.AddMinutes(1));
    var before = board.Snapshot();
    var subscription = board.Subscribe();
    subscription.Reader.TryRead(out _);
    foreach (var deadline in new DateTimeOffset?[] { null, clock.Now, clock.Now.AddSeconds(-1) })
        Equal<Element?>(null, board.ScheduleDisplay(id, 20, deadline));
    foreach (var delay in new[] { 0, -1, 86401, int.MaxValue })
        Equal<Element?>(null, board.ScheduleDisplay(id, delay, clock.Now.AddMinutes(1)));
    Equal(before.Revision, board.Snapshot().Revision);
    Equal(before.Elements.Single(), board.Snapshot().Elements.Single());
    Assert(!subscription.Reader.TryRead(out _), "Rejected schedule published an event");
    board.Unsubscribe(subscription.Id);
});

Run("Alarms reject past and current times and remain cancelable after starting", () =>
{
    var clock = new ManualTimeProvider();
    var board = new BoardStore(clock);
    var id = board.Add("alarm")!.Id;
    Equal<Element?>(null, board.ScheduleAlarm(id, new(clock.Now.AddSeconds(-1))));
    Equal<Element?>(null, board.ScheduleAlarm(id, new(clock.Now)));
    var scheduled = board.ScheduleAlarm(id, new(clock.Now.AddSeconds(10).ToOffset(TimeSpan.FromHours(9))))!;
    Equal(clock.Now.AddSeconds(10), scheduled.AlarmSchedule!.At);
    Equal<DateTimeOffset?>(clock.Now, scheduled.AlarmSchedule.CreatedAt);
    Equal(TimeSpan.Zero, scheduled.AlarmSchedule.At.Offset);
    clock.Now += TimeSpan.FromSeconds(10);
    Assert(board.CancelAlarm(id, scheduled.AlarmSchedule.Id), "Started alarm was not canceled");
    Assert(!board.Snapshot().Elements.Single().Visible, "Canceled alarm is still visible");
});

Run("Alarm messages default to blank and edits and repeated show patches retain the running deadline", () =>
{
    var clock = new ManualTimeProvider();
    var board = new BoardStore(clock);
    var alarm = board.Add("alarm")!;
    Equal("", alarm.Text);
    Equal("", alarm.CountdownText);
    Assert(!alarm.Visible && alarm.AlarmSchedule is null, "New alarm is enabled");
    var schedule = board.ScheduleAlarm(alarm.Id, new(clock.Now.AddMinutes(1)))!.AlarmSchedule;
    var edited = board.Update(alarm.Id, Patch(text: "終了") with { CountdownText = "カウント中" })!;
    Equal("終了", edited.Text);
    Equal("カウント中", edited.CountdownText);
    Equal(schedule, edited.AlarmSchedule);
    Equal(schedule, board.Update(alarm.Id, Patch() with { Visible = true })!.AlarmSchedule);
});

Run("Hiding an alarm disarms it before and after its deadline", () =>
{
    foreach (var elapsed in new[] { 5, 10, 15 })
    {
        var clock = new ManualTimeProvider();
        var board = new BoardStore(clock);
        var id = board.Add("alarm")!.Id;
        var schedule = board.ScheduleAlarm(id, new(clock.Now.AddSeconds(10)))!.AlarmSchedule!;
        clock.Now += TimeSpan.FromSeconds(elapsed);
        var hidden = board.Update(id, Patch() with { Visible = false })!;
        Assert(!hidden.Visible && hidden.AlarmSchedule is null && hidden.DisplaySchedule is null, "Hidden alarm is still armed");
        clock.Now += TimeSpan.FromMinutes(1);
        Equal(hidden, board.Snapshot().Elements.Single());
        Assert(!board.CancelAlarm(id, schedule.Id), "Canceled deadline is still active");
    }
});

Run("Restarting counting or finished alarms replaces the deadline and rejects stale stop actions", () =>
{
    foreach (var elapsed in new[] { 5, 15 })
    {
        var clock = new ManualTimeProvider();
        var board = new BoardStore(clock);
        var id = board.Add("alarm")!.Id;
        var old = board.ScheduleAlarm(id, new(clock.Now.AddSeconds(10)))!.AlarmSchedule!;
        clock.Now += TimeSpan.FromSeconds(elapsed);
        var restarted = board.ScheduleAlarm(id, new(clock.Now.AddMinutes(1)))!;
        Assert(restarted.Visible && restarted.AlarmSchedule!.Id != old.Id, "Alarm did not restart");
        Equal(clock.Now.AddMinutes(1), restarted.AlarmSchedule!.At);
        var revision = board.Snapshot().Revision;
        Assert(!board.CancelAlarm(id, old.Id), "Stale action stopped the restarted alarm");
        Equal(revision, board.Snapshot().Revision);
        Equal(restarted, board.Snapshot().Elements.Single());
    }
});

Run("Every successful element update publishes exactly one matching snapshot", () =>
{
    var clock = new ManualTimeProvider();
    var board = new BoardStore(clock);
    var text = board.Add("text")!;
    var script = board.Add("script", text: "script")!;
    var alarm = board.Add("alarm")!;
    var image = board.Add("image", new("GIF89a"u8.ToArray(), "image/gif"))!;
    var subscription = board.Subscribe();
    subscription.Reader.TryRead(out _);
    Check(() => board.Update(text.Id, Patch(text: "updated")));
    Check(() => board.ReplaceImage(image.Id, new([255, 216, 255], "image/jpeg")));
    Check(() => board.Update(script.Id, Patch() with { Visible = true }));
    Check(() => board.ControlScript(script.Id, new("play", null)));
    var scheduled = Check(() => board.ScheduleDisplay(script.Id, 10));
    Check(() => board.CancelDisplay(script.Id, scheduled.DisplaySchedule!.Id)
        ? board.Snapshot().Elements.Single(element => element.Id == script.Id) : null);
    var scheduledAlarm = Check(() => board.ScheduleDisplay(alarm.Id, 10, clock.Now.AddMinutes(1)));
    Check(() => board.CancelDisplay(alarm.Id, scheduledAlarm.DisplaySchedule!.Id)
        ? board.Snapshot().Elements.Single(element => element.Id == alarm.Id) : null);
    var startedAlarm = Check(() => board.ScheduleAlarm(alarm.Id, new(clock.Now.AddMinutes(1))));
    Check(() => board.CancelAlarm(alarm.Id, startedAlarm.AlarmSchedule!.Id)
        ? board.Snapshot().Elements.Single(element => element.Id == alarm.Id) : null);
    board.Unsubscribe(subscription.Id);

    Element Check(Func<Element?> update)
    {
        var revision = board.Snapshot().Revision;
        var updated = update();
        Assert(updated is not null, "Update failed");
        Assert(subscription.Reader.TryRead(out var snapshot), "Missing update event");
        Equal(revision + 1, snapshot!.Revision);
        Equal(updated, snapshot.Elements.Single(element => element.Id == updated!.Id));
        Assert(!subscription.Reader.TryRead(out _), "Extra update event");
        return updated!;
    }
});

Run("Missing elements and wrong element kinds never change or publish board state", () =>
{
    var clock = new ManualTimeProvider();
    var board = new BoardStore(clock);
    var text = board.Add("text")!;
    var before = board.Snapshot();
    var subscription = board.Subscribe();
    subscription.Reader.TryRead(out _);
    var missing = Guid.NewGuid();
    Equal<Element?>(null, board.Update(missing, Patch(text: "ignored")));
    Equal<Element?>(null, board.ScheduleDisplay(missing, 10));
    Assert(!board.CancelDisplay(missing, Guid.NewGuid()), "Missing element accepted cancellation");
    Assert(!board.CancelDisplay(text.Id, Guid.NewGuid()), "Unscheduled element accepted cancellation");
    foreach (var id in new[] { missing, text.Id })
    {
        Equal<Element?>(null, board.ReplaceImage(id, new("GIF89a"u8.ToArray(), "image/gif")));
        Equal<Element?>(null, board.ControlScript(id, new("play", null)));
        Equal<Element?>(null, board.ScheduleAlarm(id, new(clock.Now.AddMinutes(1))));
        Assert(!board.CancelAlarm(id, Guid.NewGuid()), "Wrong element accepted alarm cancellation");
        Equal<ImageData?>(null, board.GetImage(id));
    }
    var after = board.Snapshot();
    Equal(before.Revision, after.Revision);
    Assert(before.Elements.SequenceEqual(after.Elements), "Rejected update changed elements");
    Assert(!subscription.Reader.TryRead(out _), "Rejected update published an event");
    board.Unsubscribe(subscription.Id);
});

Run("Manual display and text changes preserve scheduled playback rules", () =>
{
    var clock = new ManualTimeProvider();
    var board = new BoardStore(clock);
    var id = board.Add("script", text: "original")!.Id;
    board.Update(id, Patch() with { Visible = true });
    board.ControlScript(id, new("play", null));
    clock.Now += TimeSpan.FromSeconds(2);
    board.ScheduleDisplay(id, 10);
    var shown = board.Update(id, Patch() with { Visible = true })!;
    Equal<DisplaySchedule?>(null, shown.DisplaySchedule);
    Equal<DateTimeOffset?>(clock.Now, shown.Playback!.StartedAt);
    Equal(90, shown.Playback.Offset);
    board.ScheduleDisplay(id, 10);
    var hidden = board.Update(id, Patch() with { Visible = false })!;
    Equal<DisplaySchedule?>(null, hidden.DisplaySchedule);
    Equal<DateTimeOffset?>(null, hidden.Playback!.StartedAt);
    Equal(90, hidden.Playback.Offset);
    var schedule = board.ScheduleDisplay(id, 10)!.DisplaySchedule;
    Equal(schedule!.At, board.ControlScript(id, new("play", null))!.Playback!.StartedAt);
    var edited = board.Update(id, Patch(text: "replacement"))!;
    Equal(schedule, edited.DisplaySchedule);
    Equal(new ScriptPlayback(), edited.Playback);
});

Run("Concurrent image replacements retain every revision and the latest published snapshot", () =>
{
    var board = new BoardStore();
    var id = board.Add("image", new("GIF89a"u8.ToArray(), "image/gif"))!.Id;
    var subscription = board.Subscribe();
    subscription.Reader.TryRead(out _);
    Parallel.For(0, 100, index => board.ReplaceImage(id, new([255, 216, 255, (byte)index], "image/jpeg")));
    var snapshot = board.Snapshot();
    Equal(100L, snapshot.Elements.Single().ImageRevision);
    Equal(101L, snapshot.Revision);
    Equal("image/jpeg", board.GetImage(id)!.ContentType);
    Assert(subscription.Reader.TryRead(out var published), "Missing latest image update");
    Equal(snapshot.Revision, published!.Revision);
    Equal(snapshot.Elements.Single(), published.Elements.Single());
    board.Unsubscribe(subscription.Id);
});

Run("Deletion requires current confirmation after automatic scene changes", () =>
{
    var clock = new SceneClock();
    var board = new BoardStore(clock);
    SceneProgress State() => board.Snapshot().Scenes!;
    var first = State().Items.Single().Id;
    var second = board.ControlScenes(new(State().Version, "add", first))!.Scenes!.Items[1].Id;
    var id = board.Add("image", new("GIF89a"u8.ToArray(), "image/gif"), sceneId: second)!.Id;
    board.ControlScenes(new(State().Version, "edit", first, Mode: "delay", Seconds: 1));
    clock.Fire();
    var version = State().Version;
    var revision = board.Snapshot().Revision;
    Equal(BoardStore.RemovalResult.Conflict, board.Remove(id));
    Equal(revision, board.Snapshot().Revision);
    Equal(id, State().Items[1].Elements.Single());
    Equal("image/gif", board.GetImage(id)!.ContentType);
    board.ControlScenes(new(State().Version, "previous", second));
    clock.Fire();
    Equal(BoardStore.RemovalResult.Conflict, board.Remove(id, version));
    Equal(BoardStore.RemovalResult.Removed, board.Remove(id, State().Version));
    Equal(null, board.GetImage(id));
    Equal(BoardStore.RemovalResult.Missing, board.Remove(id));
});

Run("Scheduled elements require confirmation starting at the display deadline", () =>
{
    var clock = new SceneClock();
    var board = new BoardStore(clock);
    var id = board.Add("text")!.Id;
    var pending = board.Add("clock")!.Id;
    board.ScheduleDisplay(id, 5);
    board.ScheduleDisplay(pending, 10);
    clock.Advance(5);
    Equal(BoardStore.RemovalResult.Conflict, board.Remove(id));
    Equal(BoardStore.RemovalResult.Removed, board.Remove(pending));
    Equal(id, board.Snapshot().Elements.Single().Id);
});

Run("Scene members are isolated and advancing needs no start command", () =>
{
    var board = new BoardStore();
    SceneProgress State() => board.Snapshot().Scenes!;
    var first = State().Items.Single().Id;
    var clock = board.Add("clock")!.Id;
    board.Update(clock, Patch() with { Visible = true });
    board.ControlScenes(new(State().Version, "edit", first, FadeMs: 500));
    var second = board.ControlScenes(new(State().Version, "add", first))!.Scenes!.Items[1].Id;
    var text = board.Add("text", sceneId: second)!.Id;
    Equal(clock, State().Items[0].Elements.Single());
    Equal(text, State().Items[1].Elements.Single());
    Equal(null, board.Update(text, Patch() with { Visible = true }));
    Equal(clock, board.Snapshot().Elements.Single(e => e.Visible).Id);
    var command = new SceneCommand(State().Version, "next", first);
    var next = board.ControlScenes(command)!;
    Equal(500, next.Scenes!.FadeMs);
    Equal(text, next.Elements.Single(e => e.Visible).Id);
    Equal(null, board.ControlScenes(command));
    Equal(null, board.ControlScenes(new(State().Version, "remove", second)));
    board.ControlScenes(new(State().Version, "previous", second));
    Equal(clock, board.Snapshot().Elements.Single(e => e.Visible).Id);
    board.Remove(text);
    Equal(0, State().Items[1].Elements.Length);
    Equal(text, next.Scenes.Items[1].Elements.Single());
});

Run("Next and previous use the current scene's transition", () =>
{
    var board = new BoardStore();
    SceneProgress Command(string action, int fadeMs = 0)
    {
        var state = board.Snapshot().Scenes!;
        return board.ControlScenes(new(state.Version, action, state.Items[state.Current].Id, FadeMs: fadeMs))!.Scenes!;
    }
    Command("add");
    Command("add");
    Command("edit", 750);
    Equal(750, Command("next").FadeMs);
    Equal(0, Command("next").FadeMs);
    Command("edit", 1500);
    Equal(1500, Command("previous").FadeMs);
    Equal(0, Command("previous").FadeMs);
});

Run("Jump immediately uses the source effect in either direction", () =>
{
    var clock = new SceneClock();
    var board = new BoardStore(clock);
    SceneProgress State() => board.Snapshot().Scenes!;
    var first = State().Items.Single().Id;
    board.ControlScenes(new(State().Version, "add", first));
    board.ControlScenes(new(State().Version, "add", first));
    var last = State().Items[2].Id;
    board.ControlScenes(new(State().Version, "edit", first, Mode: "delay", Seconds: 60, FadeMs: 700));
    var oldTimer = clock.Fire;
    board.ControlScenes(new(State().Version, "edit", last, Mode: "time", Seconds: 120, FadeMs: 1500));
    var forward = board.ControlScenes(new(State().Version, "jump", last))!.Scenes!;
    Equal(2, forward.Current);
    Equal(700, forward.FadeMs);
    Equal(120000L, forward.DueAt);
    oldTimer();
    Equal(2, State().Current);
    var backward = board.ControlScenes(new(State().Version, "jump", first))!.Scenes!;
    Equal(0, backward.Current);
    Equal(1500, backward.FadeMs);
});

Run("Jump skips intermediate scenes and protects the live scene", () =>
{
    var board = new BoardStore();
    SceneProgress State() => board.Snapshot().Scenes!;
    var first = State().Items.Single().Id;
    board.ControlScenes(new(State().Version, "add", first));
    board.ControlScenes(new(State().Version, "add", first));
    var last = State().Items[2].Id;
    var id = board.Add("text", sceneId: last)!.Id;
    var jump = new SceneCommand(State().Version, "jump", last);
    Equal(id, board.ControlScenes(jump)!.Elements.Single(e => e.Visible).Id);
    Equal(0, State().FadeMs);
    Equal(2, State().Current);
    Equal(null, board.ControlScenes(jump));
    Equal(null, board.ControlScenes(new(State().Version, "remove", last)));
    Equal(0, board.ControlScenes(new(State().Version, "jump", first))!.Scenes!.Current);
    Equal(0, board.ControlScenes(new(State().Version, "remove", last))!.Elements.Length);
});

Run("Background button interrupts a non-final scene without revealing hidden elements on return", () =>
{
    var clock = new SceneClock();
    var board = new BoardStore(clock);
    SceneProgress State() => board.Snapshot().Scenes!;
    var first = State().Items.Single().Id;
    var shown = board.Add("clock")!.Id;
    board.Add("text");
    board.Update(shown, Patch() with { Visible = true });
    board.ControlScenes(new(State().Version, "add", first));
    board.ControlScenes(new(State().Version, "edit", first, Mode: "delay", Seconds: 5, FadeMs: 500));
    var fire = clock.Fire;
    var background = board.ControlScenes(new(State().Version, "background", first))!;
    Equal(true, background.Scenes!.BackgroundOnly);
    Equal(500, background.Scenes.FadeMs);
    Equal(false, background.Elements.Any(e => e.Visible));
    fire();
    Equal(null, State().DueAt);
    Equal(0, State().Current);
    Equal(null, board.ControlScenes(new(State().Version, "background", first)));
    var restored = board.ControlScenes(new(State().Version, "foreground", first))!;
    Equal(shown, restored.Elements.Single(e => e.Visible).Id);
    Equal(500, restored.Scenes!.FadeMs);
    Equal(20000L, restored.Scenes.DueAt);
});

Run("Last scene advances to background and returns with the same effect", () =>
{
    var clock = new SceneClock();
    var board = new BoardStore(clock);
    SceneProgress State() => board.Snapshot().Scenes!;
    var first = State().Items.Single().Id;
    var text = board.Add("text")!.Id;
    board.Update(text, Patch() with { Visible = true });
    board.ControlScenes(new(State().Version, "edit", first, Mode: "delay", Seconds: 2, FadeMs: 700));
    clock.Fire();
    Equal(true, State().BackgroundOnly);
    Equal(null, State().DueAt);
    Equal(700, State().FadeMs);
    Equal(12700L, State().FadeUntil);
    Equal(false, board.Snapshot().Elements.Single().Visible);
    Equal(null, board.Update(text, Patch() with { Visible = true }));
    Equal(null, board.ControlScenes(new(State().Version, "next", first)));
    board.ControlScenes(new(State().Version, "foreground", first));
    Equal(false, State().BackgroundOnly);
    Equal(700, State().FadeMs);
    Equal(true, board.Snapshot().Elements.Single().Visible);
    board.ControlScenes(new(State().Version, "next", first));
    board.ControlScenes(new(State().Version, "copy", first));
    Equal(true, State().BackgroundOnly);
    Equal(null, State().DueAt);
    Equal(null, board.ControlScenes(new(State().Version, "jump", first)));
    Equal(true, State().BackgroundOnly);
});

Run("Moving under background changes only the scene to reveal", () =>
{
    var board = new BoardStore(new SceneClock());
    SceneProgress State() => board.Snapshot().Scenes!;
    var first = State().Items.Single().Id;
    board.ControlScenes(new(State().Version, "add", first));
    var second = State().Items[1].Id;
    var text = board.Add("text", sceneId: second)!.Id;
    board.ControlScenes(new(State().Version, "edit", second, Mode: "delay", Seconds: 5, FadeMs: 600));
    board.ControlScenes(new(State().Version, "background", first));
    void Move(string action, Guid id, int expected)
    {
        var result = board.ControlScenes(new(State().Version, action, id))!;
        Equal(expected, result.Scenes!.Current);
        Equal(true, result.Scenes.BackgroundOnly);
        Equal(false, result.Elements.Any(e => e.Visible));
        Equal(null, result.Scenes.DueAt);
    }
    Move("next", first, 1);
    Equal(null, board.ControlScenes(new(State().Version, "next", second)));
    Move("previous", second, 0);
    Move("jump", second, 1);
    Equal(null, board.ControlScenes(new(State().Version, "foreground", first)));
    var revealed = board.ControlScenes(new(State().Version, "foreground", second))!;
    Equal(text, revealed.Elements.Single(e => e.Visible).Id);
    Equal(600, revealed.Scenes!.FadeMs);
    Equal(15000L, revealed.Scenes.DueAt);
});

Run("Appending stops live advance before confirmation and keeps the copied settings", () =>
{
    var clock = new SceneClock();
    var board = new BoardStore(clock);
    SceneProgress State() => board.Snapshot().Scenes!;
    var id = State().Items.Single().Id;
    board.ControlScenes(new(State().Version, "edit", id, Mode: "delay", Seconds: 5, FadeMs: 900));
    var stale = clock.Fire;
    clock.Advance(2);
    board.ControlScenes(new(State().Version, "copy", id));
    stale();
    Equal(false, State().BackgroundOnly);
    Equal(0, State().Current);
    Equal(null, State().DueAt);
    Equal("manual", State().Items[0].Mode);
    Equal(900, State().Items[0].FadeMs);
    Equal("delay", State().Items[1].Mode);
    Equal(5, State().Items[1].Seconds);
    board.ControlScenes(new(State().Version, "resume", id));
    Equal(20000L, State().DueAt);
    Equal(null, board.ControlScenes(new(State().Version, "resume", id)));
    clock.Fire();
    Equal(1, State().Current);
    board.ControlScenes(new(State().Version, "add", id));
    board.ControlScenes(new(State().Version, "previous", State().Items[1].Id));
    Equal(null, board.ControlScenes(new(State().Version, "resume", id)));
});

Run("Confirming stop discards resume data even for a fresh request", () =>
{
    var board = new BoardStore(new SceneClock());
    SceneProgress State() => board.Snapshot().Scenes!;
    var first = State().Items.Single().Id;
    board.ControlScenes(new(State().Version, "edit", first, Mode: "delay", Seconds: 5, FadeMs: 700));
    board.ControlScenes(new(State().Version, "copy", first));
    var paused = State();
    Equal(null, board.ControlScenes(new(paused.Version, "stop", paused.Items[1].Id)));
    var stopped = board.ControlScenes(new(paused.Version, "stop", first))!.Scenes!;
    Equal("manual", stopped.Items[0].Mode);
    Equal(700, stopped.Items[0].FadeMs);
    Equal("delay", stopped.Items[1].Mode);
    Equal(null, board.ControlScenes(new(paused.Version, "resume", first)));
    Equal(null, board.ControlScenes(new(stopped.Version, "resume", first)));
    Equal(null, State().DueAt);
});

Run("Resuming after a fixed time has passed stays on air", () =>
{
    var clock = new SceneClock();
    var board = new BoardStore(clock);
    SceneProgress State() => board.Snapshot().Scenes!;
    var id = State().Items.Single().Id;
    board.ControlScenes(new(State().Version, "edit", id, Mode: "time", Seconds: 20));
    board.ControlScenes(new(State().Version, "add", id));
    clock.Advance(12);
    board.ControlScenes(new(State().Version, "resume", id));
    Equal(true, State().Missed);
    Equal(null, State().DueAt);
    Equal(0, State().Current);
});

Run("Scene timers keep the deadline during preparation", () =>
{
    var clock = new SceneClock();
    var board = new BoardStore(clock);
    SceneProgress State() => board.Snapshot().Scenes!;
    var first = State().Items.Single().Id;
    board.ControlScenes(new(State().Version, "edit", first, Mode: "delay", Seconds: 2));
    Equal(12000L, State().DueAt);
    var second = board.ControlScenes(new(State().Version, "add", first))!.Scenes!.Items[1].Id;
    Equal(null, State().DueAt);
    board.ControlScenes(new(State().Version, "resume", first));
    Equal(12000L, State().DueAt);
    var fire = clock.Fire;
    board.Add("text", sceneId: second);
    board.ControlScenes(new(State().Version, "edit", second, Mode: "time", Seconds: 20));
    var third = board.ControlScenes(new(State().Version, "add", second))!.Scenes!.Items[2].Id;
    board.ControlScenes(new(State().Version, "edit", third, Mode: "time", Seconds: 5));
    board.ControlScenes(new(State().Version, "add", third));
    Equal(fire, clock.Fire);
    clock.Fire();
    Equal(20000L, State().DueAt);
    Equal(1, State().Current);
    fire();
    Equal(1, State().Current);
    clock.Fire();
    Equal(true, State().Missed);
    Equal(null, State().DueAt);
    Equal(2, State().Current);
    Equal(null, board.ControlScenes(new(State().Version, "edit", third, Mode: "delay", Seconds: 0)));
});

Run("Copies retain outgoing settings, preserve live output and reject a stale transition", () =>
{
    var board = new BoardStore();
    SceneProgress State() => board.Snapshot().Scenes!;
    var first = State().Items.Single().Id;
    board.ControlScenes(new(State().Version, "add", first));
    var second = State().Items[1].Id;
    board.ControlScenes(new(State().Version, "edit", first, Mode: "delay", Seconds: 120, FadeMs: 700));
    var deadline = State().DueAt;
    board.ControlScenes(new(State().Version, "copy", first));
    Equal(second, State().Items[1].Id);
    Equal("delay", State().Items.Last().Mode);
    Equal(120, State().Items.Last().Seconds);
    Equal(700, State().Items.Last().FadeMs);
    Equal(deadline, State().DueAt);
    Equal(700, board.ControlScenes(new(State().Version, "jump", second))!.Scenes!.FadeMs);
    var last = State().Items.Last().Id;
    board.ControlScenes(new(State().Version, "copy", last));
    Equal(4, State().Items.Length);
    Equal(last, State().Items[2].Id);
    Equal(700, State().Items[3].FadeMs);
    Equal("delay", State().Items[3].Mode);
    Equal(second, State().Items[State().Current].Id);
    Equal(null, board.ControlScenes(new(State().Version, "edit", first, NextId: last)));
    Equal(700, State().Items[0].FadeMs);
});

Run("Removing the next scene cancels its timer and resets only the preceding transition", () =>
{
    var clock = new SceneClock();
    var board = new BoardStore(clock);
    SceneProgress State() => board.Snapshot().Scenes!;
    var first = State().Items.Single().Id;
    board.ControlScenes(new(State().Version, "add", first));
    var second = State().Items[1].Id;
    board.ControlScenes(new(State().Version, "edit", second, Mode: "time", Seconds: 20, FadeMs: 500));
    board.ControlScenes(new(State().Version, "copy", second));
    var third = State().Items[2].Id;
    board.ControlScenes(new(State().Version, "edit", first, Mode: "delay", Seconds: 2, FadeMs: 700));
    var fire = clock.Fire;
    board.ControlScenes(new(State().Version, "remove", second));
    fire();
    Equal(first, State().Items[State().Current].Id);
    Equal(null, State().DueAt);
    Equal("manual", State().Items[0].Mode);
    Equal(0, State().Items[0].Seconds);
    Equal(0, State().Items[0].FadeMs);
    Equal("time", State().Items[1].Mode);
    Equal(20, State().Items[1].Seconds);
    Equal(500, State().Items[1].FadeMs);
    board.ControlScenes(new(State().Version, "next", first));
    Equal(20000L, State().DueAt);
    Equal(0, State().FadeMs);
    board.ControlScenes(new(State().Version, "add", third));
    Equal(null, State().DueAt);
    Equal("manual", State().Items[1].Mode);
});

Run("Stale visibility requests conflict without changing output, even after returning to the original scene", () =>
{
    var clock = new SceneClock();
    var board = new BoardStore(clock);
    SceneProgress State() => board.Snapshot().Scenes!;
    var first = State().Items.Single().Id;
    var second = board.ControlScenes(new(State().Version, "add", first))!.Scenes!.Items[1].Id;
    var id = board.Add("text", sceneId: second)!.Id;
    board.ControlScenes(new(State().Version, "edit", first, Mode: "delay", Seconds: 2));
    var version = State().Version;
    var off = Patch() with { ShowOnEntry = false };
    clock.Fire();
    var revision = board.Snapshot().Revision;
    Equal(null, board.Update(id, off, version, out var conflict));
    Equal(true, conflict);
    Equal(revision, board.Snapshot().Revision);
    Equal(true, board.Snapshot().Elements.Single().Visible);
    var liveVersion = State().Version;
    board.ControlScenes(new(State().Version, "previous", second));
    Equal(null, board.Update(id, Patch() with { Visible = false }, liveVersion, out conflict));
    Equal(true, conflict);
    Equal(null, board.Update(id, off, version, out conflict));
    Equal(true, conflict);
    Equal(false, board.Update(id, off, State().Version, out conflict)!.ShowOnEntry);
    Equal(false, conflict);
    board.Remove(id);
    Equal(null, board.Update(id, off, version, out conflict));
    Equal(false, conflict);
});

Run("Preview visibility survives copy, navigation and background without changing live output", () =>
{
    var board = new BoardStore();
    SceneProgress State() => board.Snapshot().Scenes!;
    var first = State().Items.Single().Id;
    var live = board.Add("clock")!.Id;
    board.Update(live, Patch() with { Visible = true });
    var second = board.ControlScenes(new(State().Version, "add", first))!.Scenes!.Items[1].Id;
    var hidden = board.Add("text", sceneId: second)!.Id;
    var shown = board.Add("clock", sceneId: second)!.Id;
    board.Update(hidden, Patch() with { ShowOnEntry = false });
    Equal(live, board.Snapshot().Elements.Single(e => e.Visible).Id);
    var copy = board.ControlScenes(new(State().Version, "copy", second))!.Scenes!.Items.Last();
    board.Update(hidden, Patch() with { ShowOnEntry = true });
    var jumped = board.ControlScenes(new(State().Version, "jump", copy.Id))!;
    Equal("clock", jumped.Elements.Single(e => e.Visible).Kind);
    Equal(null, board.Update(copy.Elements[0], Patch() with { ShowOnEntry = false }));
    var back = board.ControlScenes(new(State().Version, "previous", copy.Id))!;
    Equal(2, back.Elements.Count(e => e.Visible));
    board.ControlScenes(new(State().Version, "background", second));
    board.Update(shown, Patch() with { ShowOnEntry = false });
    Equal(false, board.Snapshot().Elements.Any(e => e.Visible));
    var restored = board.ControlScenes(new(State().Version, "foreground", second))!;
    Equal(hidden, restored.Elements.Single(e => e.Visible).Id);
});

Run("Scene copies can be edited and removed without changing the original", () =>
{
    var board = new BoardStore();
    var original = board.Add("text")!.Id;
    var state = board.Snapshot().Scenes!;
    var first = state.Items.Single().Id;
    state = board.ControlScenes(new(state.Version, "copy", first))!.Scenes!;
    var copy = state.Items[1];
    var id = copy.Elements.Single();
    board.Update(id, Patch(text: "changed"));
    Equal("", board.Snapshot().Elements.Single(e => e.Id == original).Text);
    Equal(null, board.ControlScenes(new(state.Version, "move", copy.Id)));
    var result = board.ControlScenes(new(state.Version, "remove", copy.Id))!;
    Equal(original, result.Elements.Single().Id);
    Equal(first, result.Scenes!.Items.Single().Id);
    Equal(null, board.Add("clock", sceneId: copy.Id));
});

foreach (var presentation in new[] { "shuffle", Raffle.Countdown, Raffle.FullShuffle })
{
    Run($"Admin raffle controls preserve the hidden draw flow ({presentation})", () =>
    {
        var clock = new SceneClock();
        var board = new BoardStore(clock);
        var id = board.Add("raffle")!.Id;
        Element Current() => board.Snapshot().Elements.Single(e => e.Id == id);
        RaffleSnapshot Draw() => Current().Raffle!;
        var roster = new RaffleCsv([new("Ada", [new("A", 0)]), new("Mei", [new("M", 0)])], ["A", "M"]);
        Equal(null, board.ControlRaffle(id, Guid.NewGuid(), "start", allowHidden: true));
        board.ConfigureRaffle(id, null, roster, 2);
        board.ConfigureRafflePresentation(id, Draw().Id, presentation, durationSeconds: 3);
        var ready = Draw();
        Assert(!Current().Visible, "New raffle was displayed");
        Equal(null, board.ControlRaffle(id, ready.Id, "start"));
        Equal(null, board.ControlRaffle(id, ready.Id, "reveal", allowHidden: true));
        var successes = Enumerable.Range(0, 8).AsParallel()
            .Count(_ => board.ControlRaffle(id, ready.Id, "start", allowHidden: true) is not null);
        Equal(1, successes);
        var drawing = Draw();
        Equal("shuffling", drawing.Phase);
        Equal(clock.GetUtcNow().AddSeconds(3).ToUnixTimeMilliseconds(), drawing.StopsAt);
        Equal(null, board.ControlRaffle(id, drawing.Id, "reveal", allowHidden: true));
        Equal(null, board.ControlRaffle(id, drawing.Id, "stop", allowHidden: true));
        Assert(!Current().Visible, "Starting displayed the raffle");
        board.Update(id, Patch() with { Visible = true });
        Equal(drawing, Draw());
        board.Update(id, Patch() with { Visible = false });
        clock.Fire();
        Assert(SpinWait.SpinUntil(() => Draw().Phase != "shuffling", TimeSpan.FromSeconds(2)),
            "Raffle did not finish automatically");
        var finished = Draw();
        Assert(!Current().Visible, "Automatic stop displayed the raffle");
        if (presentation != Raffle.FullShuffle)
        {
            Equal("stopped", finished.Phase);
            Equal(null, board.ControlRaffle(id, finished.Id, "reveal"));
            Assert(board.ControlRaffle(id, finished.Id, "reveal", allowHidden: true) is not null,
                "Admin could not reveal hidden results");
            Equal(null, board.ControlRaffle(id, finished.Id, "reveal", allowHidden: true));
        }
        var revealed = Draw();
        Equal("revealed", revealed.Phase);
        Assert(revealed.Labels!.Order().SequenceEqual(new[] { "Ada", "Mei" }), "Incorrect winners");
        Assert(!Current().Visible, "Revealing displayed the raffle");
        board.Update(id, Patch() with { Visible = true });
        Equal(revealed, Draw());
        Assert(Current().Visible, "Raffle did not become visible");
        board.Update(id, Patch() with { Visible = false });
        Equal(null, board.ControlRaffle(id, revealed.Id, "next"));
        Assert(board.ControlRaffle(id, revealed.Id, "next", allowHidden: true) is not null,
            "Admin could not reset hidden results");
        Equal("ready", Draw().Phase);
        Equal(null, Draw().Labels);
        Equal(null, board.ControlRaffle(id, revealed.Id, "next", allowHidden: true));
        Assert(!Current().Visible, "Reset displayed the raffle");
        board.Update(id, Patch() with { Visible = true });
        var next = Draw();
        successes = Enumerable.Range(0, 8).AsParallel()
            .Count(i => board.ControlRaffle(id, next.Id, "start", allowHidden: i % 2 == 0) is not null);
        Equal(1, successes);
        Equal("shuffling", Draw().Phase);
        Assert(Current().Visible, "Starting changed the visible raffle");
    });
}

Run("Admin raffle controls do not change scheduled displays or other scenes", () =>
{
    var clock = new SceneClock();
    var board = new BoardStore(clock);
    var id = board.Add("raffle")!.Id;
    var first = board.Snapshot().Scenes!.Items.Single().Id;
    var second = board.ControlScenes(new(board.Snapshot().Scenes!.Version, "add", first))!.Scenes!.Items[1].Id;
    var offAir = board.Add("raffle", sceneId: second)!.Id;
    var roster = new RaffleCsv([new("Ada", [new("A", 0)])], ["A"]);
    board.ConfigureRaffle(id, null, roster, 1);
    board.ConfigureRaffle(offAir, null, roster, 1);
    board.ScheduleDisplay(id, 10);
    Element Current(Guid elementId) => board.Snapshot().Elements.Single(e => e.Id == elementId);
    var scheduled = Current(id);
    var other = Current(offAir);
    Equal(null, board.ControlRaffle(id, scheduled.Raffle!.Id, "start"));
    Equal(null, board.ControlRaffle(offAir, other.Raffle!.Id, "start"));
    Assert(board.ControlRaffle(id, scheduled.Raffle.Id, "start", allowHidden: true) is not null,
        "Admin could not start scheduled raffle");
    Equal(scheduled.DisplaySchedule, Current(id).DisplaySchedule);
    Equal(scheduled.Visible, Current(id).Visible);
    Equal(other, Current(offAir));
    Assert(board.ControlRaffle(offAir, other.Raffle.Id, "start", allowHidden: true) is not null,
        "Admin could not start off-air raffle");
    Equal(other.Visible, Current(offAir).Visible);
    Equal(first, board.Snapshot().Scenes!.Items[board.Snapshot().Scenes!.Current].Id);
});

passed += await BoardArchiveTests.RunAsync();
Console.WriteLine($"{passed} tests passed.");

void Run(string name, Action test)
{
    test();
    passed++;
    Console.WriteLine($"PASS: {name}");
}

static ElementPatch Patch(double? x = null, double? y = null, double? width = null, double? height = null, string? text = null) =>
    new(x, y, width, height, text, null, null, null, null);

static void Equal<T>(T expected, T actual) =>
    Assert(EqualityComparer<T>.Default.Equals(expected, actual), $"Expected {expected}; actual {actual}");

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class ManualTimeProvider : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
    public override DateTimeOffset GetUtcNow() => Now;
}

sealed class SceneClock : TimeProvider
{
    private DateTimeOffset now = DateTimeOffset.UnixEpoch.AddSeconds(10);
    public void Advance(int seconds) => now = now.AddSeconds(seconds);
    public override DateTimeOffset GetUtcNow() => now;
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    public Action Fire { get; private set; } = null!;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Fire = () => { now += dueTime; callback(state); };
        return new Timer(_ => { }, null, Timeout.Infinite, Timeout.Infinite);
    }
}
