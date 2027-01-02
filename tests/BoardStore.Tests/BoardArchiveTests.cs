using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using ILINTEA;

internal static class BoardArchiveTests
{
    public static async Task<int> RunAsync()
    {
        var passed = 0;
        await Run("Archives round-trip canvas, layer order, every element kind and original image bytes", async () =>
        {
            var clock = new ManualTimeProvider();
            var source = new BoardStore(clock);
            source.UpdateCanvas(new("9:16", "#123456"));
            var text = source.Add("text")!;
            source.Update(text.Id, new(45, 90, 500, 150, "保存\n\"text\" 🌟", 80, "#abcdef", "center", true));
            var time = source.Add("clock")!;
            source.Update(time.Id, new(null, null, null, null, null, null, null, null, null,
                ClockHourFormat: 12, ClockShowSeconds: false, BackgroundColor: "#2468ac"));
            var image = source.Add("image", new(ImageFixtures.Png, "image/png"))!;
            source.ReplaceImage(image.Id, new(ImageFixtures.Jpeg, "image/jpeg"));
            source.Update(image.Id, new(source.Snapshot().Canvas.Width - 135.1,
                source.Snapshot().Canvas.Height - 320.1, 135.1, 320.1, null, null, null, null, null));
            var script = source.Add("script", text: "原稿\nline 2")!;
            source.ControlScript(script.Id, new("speed", 75));
            source.ScheduleDisplay(script.Id, 10);
            source.ControlScript(script.Id, new("play", null));
            var alarm = source.Add("alarm", text: "終了 🌟", countdownText: "カウント中\nremaining")!;
            source.ScheduleAlarm(alarm.Id, new(clock.Now.AddSeconds(1)));
            clock.Now += TimeSpan.FromSeconds(2);
            var original = source.Snapshot();
            var target = new BoardStore(clock);
            var old = target.Add("image", new("GIF89a"u8.ToArray(), "image/gif"))!;
            var subscription = target.Subscribe();
            subscription.Reader.TryRead(out _);
            var revision = target.Snapshot().Revision;
            using var archive = new MemoryStream(await SaveAsync(source));
            var restored = await BoardArchive.RestoreAsync(archive, target);
            Equal(original.Canvas, restored.Canvas);
            Equal(revision + 1, restored.Revision);
            Equal(original.Elements.Length, restored.Elements.Length);
            for (var i = 0; i < original.Elements.Length; i++)
            {
                var expected = original.Elements[i];
                var actual = restored.Elements[i];
                Assert(!original.Elements.Any(element => element.Id == actual.Id), "Element ID was reused");
                Equal(expected with
                {
                    Id = actual.Id, ImageRevision = 0, DisplaySchedule = null, AlarmSchedule = null,
                    Visible = expected.Kind is "script" or "alarm" ? false : expected.Visible,
                    Playback = expected.Kind == "script" ? new(Speed: 75) : null
                }, actual);
                if (expected.Kind == "image")
                {
                    Equal("image/jpeg", target.GetImage(actual.Id)!.ContentType);
                    Assert(target.GetImage(actual.Id)!.Bytes.SequenceEqual(source.GetImage(expected.Id)!.Bytes), "Image bytes changed");
                }
            }
            Assert(target.GetImage(old.Id) is null && target.Update(text.Id,
                new(null, null, null, null, "stale", null, null, null, null)) is null, "Stale data affected restored elements");
            Assert(subscription.Reader.TryRead(out var notification) && notification.Revision == restored.Revision,
                "Restore did not notify subscribers");
            Assert(!subscription.Reader.TryRead(out _), "Restore produced extra events");
            target.Unsubscribe(subscription.Id);
        });

        await Run("Auto-fit and manual sizes round-trip independently for all supported kinds", async () =>
        {
            var source = new BoardStore();
            foreach (var kind in new[] { "text", "clock", "alarm" })
            foreach (var enabled in new[] { true, false })
            {
                var element = source.Add(kind)!;
                source.Update(element.Id, new(null, null, null, null, null, 96, null, null, null,
                    AutoFit: enabled));
            }
            var expected = source.Snapshot();
            using var archive = new MemoryStream(await SaveAsync(source));
            var restored = await BoardArchive.RestoreAsync(archive, new BoardStore());
            for (var index = 0; index < expected.Elements.Length; index++)
                Equal(expected.Elements[index] with { Id = restored.Elements[index].Id }, restored.Elements[index]);
        });

        await Run("Scripts cleared to empty or whitespace round-trip without losing the rest of the board", async () =>
        {
            foreach (var blank in new[] { "", " \t\r\n" })
            {
                var source = new BoardStore();
                source.UpdateCanvas(new("4:3", "#123456"));
                var text = source.Add("text")!;
                source.Update(text.Id, new(null, null, null, null, "Keep this text", null, null, null, true));
                var script = source.Add("script", text: "Original script")!;
                source.ControlScript(script.Id, new("speed", 75));
                source.Update(script.Id, new(null, null, null, null, blank, null, null, null, true));
                var original = source.Snapshot();
                var target = new BoardStore();
                target.Add("clock");
                using var archive = new MemoryStream(await SaveAsync(source));
                var restored = await BoardArchive.RestoreAsync(archive, target);
                Equal(original.Canvas, restored.Canvas);
                Equal(original.Elements.Length, restored.Elements.Length);
                for (var i = 0; i < original.Elements.Length; i++)
                    Equal(original.Elements[i] with { Id = restored.Elements[i].Id }, restored.Elements[i]);
                Assert(original.Elements.SequenceEqual(source.Snapshot().Elements), "Saving changed the live board");
            }
        });

        await Run("Edited scripts are separate UTF-8 files referenced from the current manifest", async () =>
        {
            var source = new BoardStore();
            var caption = source.Add("text")!;
            source.Update(caption.Id, new(null, null, null, null, "Keep caption inline", null, null, null, null));
            var contents = new[] { "原稿\r\n\"quoted\" 🌟\t\0end", "", " \t\r\n", "\uFEFFLeading character" };
            foreach (var content in contents)
            {
                var script = source.Add("script", text: "Before editing")!;
                source.Update(script.Id, new(null, null, null, null, content, null, null, null, null));
            }
            var bytes = await SaveAsync(source);
            using (var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
            {
                using var manifestReader = new StreamReader(zip.GetEntry("settings.json")!.Open());
                var manifest = JsonNode.Parse(await manifestReader.ReadToEndAsync())!;
                Equal(BoardArchive.CurrentVersion, manifest["version"]!.GetValue<int>());
                foreach (var saved in manifest["elements"]!.AsArray())
                {
                    if (saved!["kind"]!.GetValue<string>() != "script")
                    {
                        Equal("Keep caption inline", saved["text"]!.GetValue<string>());
                        Assert(!saved.AsObject().ContainsKey("scriptFile"), "Caption references a script file");
                        continue;
                    }
                    Assert(!saved.AsObject().ContainsKey("text"), "Script body is still embedded in JSON");
                    var id = saved["id"]!.GetValue<Guid>();
                    var name = saved["scriptFile"]!.GetValue<string>();
                    Equal($"scripts/{id:N}.txt", name);
                    using var entry = zip.GetEntry(name)!.Open();
                    using var actual = new MemoryStream();
                    await entry.CopyToAsync(actual);
                    var expected = source.Snapshot().Elements.Single(element => element.Id == id).Text;
                    Assert(actual.ToArray().SequenceEqual(new UTF8Encoding(false, true).GetBytes(expected)),
                        "Saved script differs from edited contents");
                }
                Equal(contents.Length + 1, zip.Entries.Count);
            }
            using var archive = new MemoryStream(bytes);
            var restored = await BoardArchive.RestoreAsync(archive, new BoardStore());
            Assert(source.Snapshot().Elements.Select(element => element.Text)
                .SequenceEqual(restored.Elements.Select(element => element.Text)), "Script text changed during restore");
        });

        await Run("Screen highlights are not saved or restored and saving leaves the live highlight unchanged", async () =>
        {
            var clock = new ManualTimeProvider();
            var source = new BoardStore(clock);
            source.Add("text");
            var live = source.HighlightScreen();
            var bytes = await SaveAsync(source);
            using (var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
            using (var reader = new StreamReader(zip.GetEntry("settings.json")!.Open()))
                Assert(!JsonNode.Parse(await reader.ReadToEndAsync())!.AsObject().ContainsKey("highlight"),
                    "Archive contains a transient highlight");
            Equal(live.Highlight, source.Snapshot().Highlight);
            Equal(live.Revision, source.Snapshot().Revision);
            var target = new BoardStore(clock);
            target.HighlightScreen();
            using var archive = new MemoryStream(bytes);
            var restored = await BoardArchive.RestoreAsync(archive, target);
            Equal<ScreenHighlight?>(null, restored.Highlight);
            Equal<ScreenHighlight?>(null, target.Snapshot().Highlight);
        });

        await Run("Scenes restore in order with fresh IDs, entry visibility and no running timers or fades", async () =>
        {
            var clock = new SceneClock();
            var board = new BoardStore(clock);
            SceneProgress State() => board.Snapshot().Scenes!;
            var first = State().Items.Single().Id;
            var title = board.Add("text")!;
            board.Update(title.Id, new(null, null, null, null, "Title", null, null, null, true));
            var second = board.ControlScenes(new(State().Version, "add", first))!.Scenes!.Items[1].Id;
            var script = board.Add("script", text: "本文", sceneId: second)!;
            var hidden = board.Add("clock", sceneId: second)!;
            board.Update(hidden.Id, new(null, null, null, null, null, null, null, null, null, ShowOnEntry: false));
            board.ControlScenes(new(State().Version, "add", second));
            board.ControlScenes(new(State().Version, "edit", first, "開始", "delay", 3, 5000));
            board.ControlScenes(new(State().Version, "edit", second, "本編", "time", 300));
            board.ControlScenes(new(State().Version, "next", first));
            var stale = clock.Fire;
            var before = board.Snapshot();
            Assert(before.Scenes!.DueAt != null && before.Scenes.FadeMs > 0, "Missing live state before save");
            using var archive = new MemoryStream(await SaveAsync(board));
            AssertUnchanged(before, board.Snapshot());
            var result = await BoardArchive.RestoreAsync(archive, board);
            var progress = result.Scenes!;
            Equal(new SceneProgress(before.Scenes.Version + 1, progress.Items), progress);
            Equal(3, progress.Items.Length);
            var a = progress.Items[0];
            var b = progress.Items[1];
            Equal(("開始", "delay", 3, 5000), (a.Name, a.Mode, a.Seconds, a.FadeMs));
            Equal(("本編", "time", 300, 0), (b.Name, b.Mode, b.Seconds, b.FadeMs));
            Equal(0, progress.Items[2].Elements.Length);
            Assert(!progress.Items.Any(s => before.Scenes.Items.Any(old => old.Id == s.Id)), "Scene ID reused");
            Equal("Title", result.Elements.Single(e => e.Visible && e.Id == a.Elements.Single()).Text);
            var restoredScript = result.Elements.Single(e => e.Kind == "script");
            Assert(!restoredScript.Visible && restoredScript.ShowOnEntry && restoredScript.Id != script.Id &&
                b.Elements.Contains(restoredScript.Id), "Off-air script lost its entry visibility or membership");
            Assert(!result.Elements.Single(e => e.Kind == "clock").ShowOnEntry, "Hidden clock was enabled");
            stale();
            AssertUnchanged(result, board.Snapshot());
            var next = board.ControlScenes(new(State().Version, "next", a.Id))!;
            Equal("本文", next.Elements.Single(e => e.Visible).Text);
            Equal(5000, next.Scenes!.FadeMs);
            board.ControlScenes(new(State().Version, "previous", b.Id));
            Assert(State().DueAt != null, "Saved delay did not resume on re-entry");
            clock.Fire();
            Equal(1, State().Current);
        });

        await Run("Background-only output is not saved and all 100 scenes can be restored", async () =>
        {
            var board = new BoardStore();
            var first = board.Snapshot().Scenes!.Items[0].Id;
            var text = board.Add("text")!;
            board.Update(text.Id, new(null, null, null, null, null, null, null, null, true));
            for (var i = 1; i < 100; i++)
                board.ControlScenes(new(board.Snapshot().Scenes!.Version, "add", first));
            board.ControlScenes(new(board.Snapshot().Scenes!.Version, "background", first));
            using var archive = new MemoryStream(await SaveAsync(board));
            var result = await BoardArchive.RestoreAsync(archive, board);
            Equal(100, result.Scenes!.Items.Length);
            Assert(!result.Scenes.BackgroundOnly && result.Elements.Single().Visible, "Saved temporary background state");
        });

        await Run("Invalid scenes and incomplete memberships leave the board unchanged", async () =>
        {
            var board = new BoardStore();
            board.Add("text");
            using var zip = new ZipArchive(new MemoryStream(await SaveAsync(board)), ZipArchiveMode.Read);
            using var reader = new StreamReader(zip.GetEntry("settings.json")!.Open());
            var original = JsonNode.Parse(await reader.ReadToEndAsync())!;
            var scene = original["scenes"]![0]!;
            foreach (var change in new Action<JsonNode>[]
            {
                s => s["id"] = Guid.Empty,
                s => s["name"] = new string('a', 61),
                s => s["mode"] = "invalid",
                s => s["seconds"] = 1,
                s => s["mode"] = "delay",
                s => { s["mode"] = "delay"; s["seconds"] = 86401; },
                s => { s["mode"] = "time"; s["seconds"] = 86400; },
                s => s["effect"] = "unknown",
                s => s["effect"] = "Fade",
                s => s["fadeMs"] = 100,
                s => { s["effect"] = "Fade"; s["fadeMs"] = 5001; },
                s => s.AsObject().Remove("fadeMs"),
                s => s["elementIds"] = null,
                s => s["elementIds"] = new JsonArray(),
                s => s["elementIds"]![0] = Guid.NewGuid(),
                s => s["elementIds"]!.AsArray().Add(s["elementIds"]![0]!.DeepClone())
            })
            {
                var json = original.DeepClone();
                change(json["scenes"]![0]!);
                await RejectUnchangedAsync(CreateArchive(json.ToJsonString()), "errors.settingsFileFormat");
            }
            foreach (var duplicateId in new[] { true, false })
            {
                var json = original.DeepClone();
                var extra = scene.DeepClone();
                if (duplicateId) extra["elementIds"] = new JsonArray();
                else extra["id"] = Guid.NewGuid();
                json["scenes"]!.AsArray().Add(extra);
                await RejectUnchangedAsync(CreateArchive(json.ToJsonString()), "errors.settingsFileFormat");
            }
            var excess = new JsonArray();
            for (var i = 0; i < 101; i++)
            {
                var item = scene.DeepClone();
                item["id"] = Guid.NewGuid();
                if (i > 0) item["elementIds"] = new JsonArray();
                excess.Add(item);
            }
            foreach (var invalid in new JsonArray?[] { null, new(), new((JsonNode?)null), excess })
            {
                original["scenes"] = invalid;
                await RejectUnchangedAsync(CreateArchive(original.ToJsonString()), "errors.settingsFileFormat");
            }
            original.AsObject().Remove("scenes");
            await RejectUnchangedAsync(CreateArchive(original.ToJsonString()), "errors.settingsFileFormat");
        });

        // A fixed fixture protects the legacy contract independently of the exporter.
        const string currentManifest = """
            {
              "format": "ILINTEA", "version": 1,
              "canvas": {},
              "elements": [{
                "id": "8e271f90-573e-470e-b3c2-e43dfe39cacf", "kind": "text",
                "x": 10, "y": 20, "width": 200, "height": 100
              }]
            }
            """;
        await Run("Existing settings retain their original values for omitted optional fields", async () =>
        {
            var target = new BoardStore();
            using var archive = new MemoryStream(CreateArchive(currentManifest));
            var restored = await BoardArchive.RestoreAsync(archive, target);
            Equal(new CanvasSettings(), restored.Canvas);
            var scene = restored.Scenes!.Items.Single();
            Equal("manual", scene.Mode);
            Equal(0, scene.FadeMs);
            var element = restored.Elements.Single();
            Equal(element.Id, scene.Elements.Single());
            Equal("", element.Text);
            Equal(64, element.FontSize);
            Equal("noto-sans-jp", element.FontId);
            Equal(10, element.X);
            Equal(20, element.Y);
            Equal(200, element.Width);
            Equal(100, element.Height);
            Assert(!element.AutoFit, "Legacy settings enabled auto-fit");
            Equal("#ffffff", element.Color);
            Equal("transparent", element.BackgroundColor);
            Equal("left", element.Align);
            Assert(!element.Visible && element.CountdownText == "", "Optional fields lost their defaults");
        });

        await Run("Portrait layouts retain saved values and custom ratios survive re-export", async () =>
        {
            var json = JsonNode.Parse(currentManifest)!;
            json["canvas"]!["aspectRatio"] = "9:16";
            var saved = json["elements"]![0]!;
            saved["kind"] = "raffle";
            saved["padding"] = JsonNode.Parse("""{"top":1,"bottom":2,"left":3,"right":4}""");
            saved["border"] = JsonNode.Parse("""{"enabled":true,"color":"#123456","width":100}""");
            saved["raffleButton"] = JsonNode.Parse("""{"x":640,"y":1232,"width":80,"height":48}""");
            var board = new BoardStore();
            using var legacy = new MemoryStream(CreateArchive(json.ToJsonString()));
            var restored = await BoardArchive.RestoreAsync(legacy, board);
            Equal(1080, restored.Canvas.Width);
            Equal(1920, restored.Canvas.Height);
            var element = restored.Elements.Single();
            Equal(new PaddingSettings(1, 2, 3, 4), element.Padding);
            Equal(100, element.Border.Width);
            Equal(640, element.RaffleButton!.X);
            Equal(1232, element.RaffleButton.Y);
            Equal(120, element.RaffleButton.Width);
            Equal(72, element.RaffleButton.Height);
            board.UpdateCanvas(new("3440:1440", null));
            var expected = board.Snapshot().Elements.Single();
            using var exported = new MemoryStream(await SaveAsync(board));
            var reloaded = await BoardArchive.RestoreAsync(exported, new BoardStore());
            Equal("3440:1440", reloaded.Canvas.AspectRatio);
            var actual = reloaded.Elements.Single();
            Equal(expected with { Id = actual.Id }, actual);
        });

        await Run("An element background can return to transparent without changing its text color", async () =>
        {
            var board = new BoardStore();
            var alarm = board.Add("alarm")!;
            Equal("#ffffff", alarm.Color);
            Equal("transparent", alarm.BackgroundColor);
            var colored = board.Update(alarm.Id, new(null, null, null, null, null, null, "#332701", null, null,
                BackgroundColor: "#fff3cd"))!;
            Equal("#fff3cd", colored.BackgroundColor);
            var transparent = board.Update(alarm.Id, new(null, null, null, null, null, null, null, null, null,
                BackgroundColor: "transparent"))!;
            Equal("transparent", transparent.BackgroundColor);
            Equal("#332701", transparent.Color);
        });

        await Run("Invalid element background colors are rejected on import", async () =>
        {
            var json = JsonNode.Parse(currentManifest)!;
            json["elements"]![0]!["backgroundColor"] = "red";
            await RejectUnchangedAsync(CreateArchive(json.ToJsonString()), "errors.settingsFileFormat");
        });

        await Run("Raffle archives preserve presentation and duration and accept omitted settings", async () =>
        {
            var json = JsonNode.Parse(currentManifest)!;
            var saved = json["elements"]![0]!;
            saved["kind"] = "raffle";
            var board = new BoardStore();
            using var oldArchive = new MemoryStream(CreateArchive(json.ToJsonString()));
            var old = await BoardArchive.RestoreAsync(oldArchive, board);
            Equal<string?>(null, old.Elements.Single().RafflePresentation);
            Equal<int?>(null, old.Elements.Single().RaffleDurationSeconds);

            saved["rafflePresentation"] = "countdown";
            using var countdownArchive = new MemoryStream(CreateArchive(json.ToJsonString()));
            await BoardArchive.RestoreAsync(countdownArchive, board);
            using var exported = new MemoryStream(await SaveAsync(board));
            var restored = await BoardArchive.RestoreAsync(exported, new BoardStore());
            Equal("countdown", restored.Elements.Single().RafflePresentation);
            Equal<RaffleSnapshot?>(null, restored.Elements.Single().Raffle);
            Equal<int?>(null, restored.Elements.Single().RaffleDurationSeconds);

            foreach (var seconds in new[] { 1, 15 })
            {
                var presentation = seconds == 1 ? "countdown" : "shuffle-full";
                saved["rafflePresentation"] = presentation;
                saved["raffleDurationSeconds"] = seconds;
                using var configured = new MemoryStream(CreateArchive(json.ToJsonString()));
                await BoardArchive.RestoreAsync(configured, board);
                using var roundTrip = new MemoryStream(await SaveAsync(board));
                restored = await BoardArchive.RestoreAsync(roundTrip, new BoardStore());
                Equal(presentation, restored.Elements.Single().RafflePresentation);
                Equal<int?>(seconds, restored.Elements.Single().RaffleDurationSeconds);
            }

            foreach (var seconds in new[] { 0, 16 })
            {
                saved["raffleDurationSeconds"] = seconds;
                await RejectUnchangedAsync(CreateArchive(json.ToJsonString()), "errors.settingsFileFormat");
            }
        });

        await Run("Borders default by kind and survive edits, scaling and archive restore", async () =>
        {
            foreach (var kind in new[] { "text", "clock", "image", "script", "raffle", "alarm" })
            {
                var expected = kind == "alarm" ? new BorderSettings(true, "#ffc107", 6) : new(false, "#ffffff", 3);
                Equal(expected, new BoardStore().Add(kind)!.Border);
                var legacy = JsonNode.Parse(currentManifest)!;
                legacy["elements"]![0]!["kind"] = kind;
                var id = Guid.Parse(legacy["elements"]![0]!["id"]!.GetValue<string>());
                if (kind == "script") legacy["elements"]![0]!["scriptFile"] = $"scripts/{id:N}.txt";
                var manifest = legacy.ToJsonString();
                using var stream = new MemoryStream(kind switch
                {
                    "image" => CreateArchive(manifest, $"images/{id:N}", ImageFixtures.Png),
                    "script" => CreateArchive(manifest, $"scripts/{id:N}.txt", "test"u8.ToArray()),
                    _ => CreateArchive(manifest)
                });
                Equal(expected, (await BoardArchive.RestoreAsync(stream, new BoardStore())).Elements.Single().Border);
            }

            var board = new BoardStore();
            var raffle = board.Add("raffle")!;
            Equal(new BorderSettings(true, "#ffffff", 2), raffle.RaffleButton!.Border);
            var patch = new ElementPatch(null, null, null, null, null, null, null, null, null,
                Border: new(false, "#123456", 100), RaffleButtonBorder: new(true, "#abcdef", 1));
            Assert(patch.IsValid(), "Valid border rejected");
            var updated = board.Update(raffle.Id, patch)!;
            Equal(raffle with { Border = patch.Border!, RaffleButton = raffle.RaffleButton with { Border = patch.RaffleButtonBorder! } }, updated);
            board.UpdateCanvas(new("9:16", null));
            using var saved = new MemoryStream(await SaveAsync(board));
            var restored = (await BoardArchive.RestoreAsync(saved, new BoardStore())).Elements.Single();
            Equal(patch.Border, restored.Border);
            Equal(patch.RaffleButtonBorder, restored.RaffleButton!.Border);
        });

        await Run("Font catalog only serves startup files with valid containers and known IDs", async () =>
        {
            var directory = Directory.CreateTempSubdirectory("ILINTEA-font-test-");
            try
            {
                var source = Path.Combine(AppContext.BaseDirectory, "fonts", "NotoSansJP-VariableFont_wght.ttf");
                var bytes = await File.ReadAllBytesAsync(source);
                var id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
                var path = Path.Combine(directory.FullName, "test.ttf");
                await File.WriteAllBytesAsync(path, bytes);
                var catalog = FontCatalog.Load(directory.FullName);
                Assert(catalog.Contains(id), "Valid TTF was not detected");
                var entry = System.Text.Json.JsonSerializer.SerializeToNode(catalog.List())![0]!;
                Equal("Noto Sans JP", entry["name"]!.GetValue<string>());
                Equal("100 900", entry["weight"]!.GetValue<string>());
                Assert(!catalog.Contains("../test.ttf"), "A file path was accepted");
                await File.WriteAllBytesAsync(path, bytes[..64]);
                Assert(catalog.Contains(id), "Changing a file changed the startup catalog");
                var invalid = FontCatalog.Load(directory.FullName);
                Assert(!invalid.Contains(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes[..64]))),
                    "Truncated TTF was accepted");
                Assert(FontCatalog.Load(Path.GetDirectoryName(source)!).Contains("noto-sans-jp"), "Missing default");
            }
            finally { directory.Delete(recursive: true); }
        });

        await Run("Font catalog rejects empty tables, corrupt font data and invalid compressed payloads", async () =>
        {
            var directory = Directory.CreateTempSubdirectory("ILINTEA-font-validation-");
            try
            {
                var ttf = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "fonts", "NotoSansJP-VariableFont_wght.ttf"));
                var corrupt = (byte[])ttf.Clone();
                int tableOffset = (int)BinaryPrimitives.ReadUInt32BigEndian(corrupt.AsSpan(20));
                corrupt[tableOffset] ^= 0xFF;
                var woff = FontFixtures.AsWoff(ttf);
                var woff2 = FontFixtures.AsWoff2(ttf);
                var corruptWoff = (byte[])woff.Clone();
                int compressedOffset = (int)BinaryPrimitives.ReadUInt32BigEndian(corruptWoff.AsSpan(48));
                corruptWoff[compressedOffset] ^= 0xFF;
                var valid = new[] { ("valid.ttf", ttf), ("valid.woff", woff), ("valid.woff2", woff2) };
                var invalid = new[] {
                    ("empty.ttf", FontFixtures.EmptySfnt()), ("corrupt.ttf", corrupt),
                    ("corrupt.woff", corruptWoff), ("corrupt.woff2", FontFixtures.AsWoff2(ttf, true)),
                    ("wrong.otf", woff), ("truncated.woff2", woff2[..64])
                };
                foreach (var (name, bytes) in valid.Concat(invalid))
                    await File.WriteAllBytesAsync(Path.Combine(directory.FullName, name), bytes);
                var catalog = FontCatalog.Load(directory.FullName);
                foreach (var (name, bytes) in valid)
                    Assert(catalog.Contains(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))), $"Valid {name} was rejected");
                foreach (var (name, bytes) in invalid.Where(f => f.Item1 != "wrong.otf"))
                    Assert(!catalog.Contains(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))), $"Invalid {name} was accepted");
                // A mislabelled file has the same hash as the valid WOFF, so
                // test the extension mismatch separately.
                Assert(!FontValidation.TryValidate(woff, ".otf", 32 * 1024 * 1024, out _), "An incorrect extension was accepted");
                Assert(FontValidation.TryValidate(ttf, ".otf", 32 * 1024 * 1024, out var family), "OpenType with TrueType outlines was rejected");
                Equal("Noto Sans JP", family.Family);
                Assert(family.Style is null, "A variable font should not be labelled with a fixed style");
                Equal("100 900", family.Weight);
                var entries = System.Text.Json.JsonSerializer.SerializeToNode(catalog.List())!.AsArray();
                Equal(valid.Length, entries.Count);
                foreach (var entry in entries)
                {
                    Equal("Noto Sans JP", entry!["name"]!.GetValue<string>());
                    Equal("100 900", entry["weight"]!.GetValue<string>());
                }
            }
            finally { directory.Delete(recursive: true); }
        });
        await Run("Font family names prefer typographic families and Japanese names, with safe fallbacks", () =>
        {
            var table = FontFixtures.NameTable(
                (3, 1, 0x0409, 1, Encoding.BigEndianUnicode.GetBytes("Legacy Thin")),
                (3, 1, 0x0409, 16, Encoding.BigEndianUnicode.GetBytes("Example")),
                (3, 1, 0x0411, 16, Encoding.BigEndianUnicode.GetBytes("サンプル")));
            Equal("サンプル", FontNames.ReadFamilyName(table));
            Equal("Bold", FontNames.ReadStyleName(FontFixtures.NameTable(
                (3, 1, 0x0409, 2, Encoding.BigEndianUnicode.GetBytes("Regular")),
                (3, 1, 0x0409, 17, Encoding.BigEndianUnicode.GetBytes("Bold")))));
            Equal("Italic", FontNames.ReadStyleName(FontFixtures.NameTable(
                (3, 1, 0x0409, 2, Encoding.BigEndianUnicode.GetBytes("Italic")))));
            Equal("Legacy", FontNames.ReadFamilyName(FontFixtures.NameTable(
                (3, 1, 0x0409, 1, Encoding.BigEndianUnicode.GetBytes("Legacy")),
                (3, 1, 0x0411, 16, new byte[] { 0xd8, 0x00 }))));
            Equal("Mac Family", FontNames.ReadFamilyName(FontFixtures.NameTable(
                (1, 0, 0, 1, Encoding.ASCII.GetBytes("Mac Family")))));
            Assert(FontNames.ReadFamilyName(FontFixtures.NameTable(
                (3, 1, 0x0409, 4, Encoding.BigEndianUnicode.GetBytes("Full Name")),
                (3, 1, 0x0411, 1, Encoding.BigEndianUnicode.GetBytes("bad\u0000name")))) is null,
                "Missing or unusable family name should fall back to the filename");
            return Task.CompletedTask;
        });

        await Run("Variable font weight ranges use the wght axis and ignore invalid or missing ranges", () =>
        {
            var table = new byte[56];
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(0), 1);
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(4), 16);
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(6), 2);
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(8), 2);
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(10), 20);
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(14), 12);
            "wdth"u8.CopyTo(table.AsSpan(16));
            "wght"u8.CopyTo(table.AsSpan(36));
            BinaryPrimitives.WriteInt32BigEndian(table.AsSpan(40), 200 * 65536 + 32768);
            BinaryPrimitives.WriteInt32BigEndian(table.AsSpan(44), 400 * 65536);
            BinaryPrimitives.WriteInt32BigEndian(table.AsSpan(48), 800 * 65536);
            Equal("200.5 800", FontValidation.ReadWeightRange(table));

            Assert(FontValidation.ReadWeightRange(table.AsSpan(0, 55)) is null, "Truncated axis was accepted");
            var invalidStride = (byte[])table.Clone();
            BinaryPrimitives.WriteUInt16BigEndian(invalidStride.AsSpan(10), 0);
            Assert(FontValidation.ReadWeightRange(invalidStride) is null, "Invalid axis record size was accepted");
            var invalidRange = (byte[])table.Clone();
            BinaryPrimitives.WriteInt32BigEndian(invalidRange.AsSpan(48), 1001 * 65536);
            Assert(FontValidation.ReadWeightRange(invalidRange) is null, "Out-of-range CSS weight was accepted");
            BinaryPrimitives.WriteInt32BigEndian(invalidRange.AsSpan(48), 100 * 65536);
            Assert(FontValidation.ReadWeightRange(invalidRange) is null, "Reversed weight range was accepted");
            var duplicateAxis = (byte[])table.Clone();
            table.AsSpan(36, 20).CopyTo(duplicateAxis.AsSpan(16));
            Assert(FontValidation.ReadWeightRange(duplicateAxis) is null, "Duplicate weight axes were accepted");
            "opsz"u8.CopyTo(table.AsSpan(36));
            Assert(FontValidation.ReadWeightRange(table) is null, "A non-weight axis was used");
            Assert(FontValidation.ReadWeightRange([]) is null, "A missing table was used");
            return Task.CompletedTask;
        });

        await Run("Font selection survives ZIP restore without font files", async () =>
        {
            var board = new BoardStore();
            var text = board.Add("text")!;
            Equal("noto-sans-jp", text.FontId);
            var patch = new ElementPatch(null, null, null, null, null, null, null, null, null,
                FontId: new string('A', 64), FontWeight: 650.5);
            Assert(patch.IsValid(), "Valid font ID rejected");
            Assert(!(patch with { FontId = "../fonts/file.ttf" }).IsValid(), "Invalid font ID accepted");
            board.Update(text.Id, patch);
            using var saved = new MemoryStream(await SaveAsync(board));
            using (var zip = new ZipArchive(saved, ZipArchiveMode.Read, leaveOpen: true))
                Equal("settings.json", zip.Entries.Single().FullName);
            saved.Position = 0;
            var restored = (await BoardArchive.RestoreAsync(saved, new BoardStore())).Elements.Single();
            Equal(patch.FontId, restored.FontId);
            Equal(patch.FontWeight!.Value, restored.FontWeight);
        });

        await Run("Font weight changes are validated against the current font and reset on font changes", async () =>
        {
            var directory = Directory.CreateTempSubdirectory("ILINTEA-font-weight-");
            try
            {
                const string fileName = "NotoSansJP-VariableFont_wght.ttf";
                var bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "fonts", fileName));
                await File.WriteAllBytesAsync(Path.Combine(directory.FullName, fileName), bytes);
                var variableId = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
                await File.WriteAllBytesAsync(Path.Combine(directory.FullName, "other.ttf"), bytes);
                // A fixture without the fvar table name has no adjustable weight metadata.
                var fixedBytes = (byte[])bytes.Clone();
                int count = BinaryPrimitives.ReadUInt16BigEndian(fixedBytes.AsSpan(4));
                int axis = Enumerable.Range(0, count).Select(i => 12 + 16 * i)
                    .Single(i => fixedBytes.AsSpan(i, 4).SequenceEqual("fvar"u8));
                "test"u8.CopyTo(fixedBytes.AsSpan(axis, 4));
                await File.WriteAllBytesAsync(Path.Combine(directory.FullName, "fixed.ttf"), fixedBytes);
                var fixedId = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fixedBytes));
                var fonts = FontCatalog.Load(directory.FullName);
                Assert(fonts.Contains(fixedId) && fonts.Contains(variableId), "Font fixtures were not loaded");
                foreach (var value in new[] { 100d, 450.5, 900 })
                    Assert(fonts.SupportsWeight(FontCatalog.DefaultId, value), "Supported weight was rejected");
                foreach (var value in new[] { 0d, 99, 901, double.NaN, double.PositiveInfinity })
                    Assert(!fonts.SupportsWeight(FontCatalog.DefaultId, value), "Unsupported weight was accepted");
                Assert(!fonts.SupportsWeight(fixedId, 400), "A fixed font exposed a variable weight");

                var board = new BoardStore();
                var text = board.Add("text")!;
                var patch = new ElementPatch(null, null, null, null, null, null, null, null, null);
                Element? Update(ElementPatch change, bool expectedInvalid = false)
                {
                    var result = board.Update(text.Id, change, null, fonts, out var conflict, out var invalid);
                    Assert(!conflict && invalid == expectedInvalid, "Unexpected patch result");
                    return result;
                }
                Equal(0d, text.FontWeight);
                Equal(750d, Update(patch with { FontWeight = 750 })!.FontWeight);
                var before = board.Snapshot();
                Equal(null, Update(patch with { FontWeight = 950 }, true));
                Equal(null, Update(patch with { FontId = fixedId, FontWeight = 700 }, true));
                Equal(before.Revision, board.Snapshot().Revision);
                Equal(before.Elements.Single(), board.Snapshot().Elements.Single());
                Equal(750d, Update(patch with { Text = "updated" })!.FontWeight);
                Equal(0d, Update(patch with { FontId = variableId })!.FontWeight);
                Equal(600d, Update(patch with { FontWeight = 600 })!.FontWeight);
                Equal(0d, Update(patch with { FontId = fixedId })!.FontWeight);
                Equal(null, Update(patch with { FontWeight = 400 }, true));
                Equal(500d, Update(patch with { FontId = FontCatalog.DefaultId, FontWeight = 500 })!.FontWeight);
                Equal(0d, Update(patch with { FontWeight = 0 })!.FontWeight);
                foreach (var value in new[] { -1d, 0.5, 1001, double.NaN, double.PositiveInfinity })
                    Assert(!(patch with { FontWeight = value }).IsValid(), "Invalid weight passed patch validation");
            }
            finally { directory.Delete(recursive: true); }
        });

        await Run("Font weights survive scene duplication and ZIP restore without changing legacy weights", async () =>
        {
            var board = new BoardStore();
            var patch = new ElementPatch(null, null, null, null, null, null, null, null, null);
            foreach (var kind in new[] { "text", "clock", "script", "alarm", "raffle" })
            {
                var element = board.Add(kind)!;
                board.Update(element.Id, patch with { FontWeight = 650.5 });
            }
            var image = board.Add("image", new(ImageFixtures.Png, "image/png"))!;
            Equal(0d, board.Update(image.Id, patch with { FontWeight = 900 })!.FontWeight);
            var state = board.Snapshot().Scenes!;
            Assert(board.ControlScenes(new(state.Version, "copy", state.Items.Single().Id)) is not null,
                "Scene duplication failed");
            var elements = board.Snapshot().Elements;
            Equal(12, elements.Length);
            Assert(elements.All(element => element.FontWeight == (element.Kind == "image" ? 0 : 650.5)),
                "Scene duplication lost a font weight");
            using var archive = new MemoryStream(await SaveAsync(board));
            var restored = await BoardArchive.RestoreAsync(archive, new BoardStore());
            Assert(restored.Elements.All(element => element.FontWeight == (element.Kind == "image" ? 0 : 650.5)),
                "ZIP restoration lost a font weight");
            using var legacy = new MemoryStream(CreateArchive(currentManifest));
            var old = await BoardArchive.RestoreAsync(legacy, new BoardStore());
            Assert(old.Elements.All(element => element.FontWeight == 0), "Legacy weights were changed");
            foreach (var weight in new[] { -1d, 0.5, 1001 })
            {
                var json = JsonNode.Parse(currentManifest)!;
                json["elements"]![0]!["fontWeight"] = weight;
                await RejectUnchangedAsync(CreateArchive(json.ToJsonString()), "errors.settingsFileFormat");
            }
        });

        await Run("Element and button padding are independent and survive archive restore", async () =>
        {
            var board = new BoardStore();
            var raffle = board.Add("raffle")!;
            Equal(new PaddingSettings(0, 0, 0, 0), raffle.Padding);
            Equal(raffle.Padding, raffle.RaffleButton!.Padding);
            var patch = new ElementPatch(null, null, null, null, null, null, null, null, null,
                Padding: new(10, 20, 30, 40), RaffleButtonPadding: new(4, 3, 2, 1));
            Assert(patch.IsValid(), "Valid padding rejected");
            board.Update(raffle.Id, patch);
            board.UpdateCanvas(new("9:16", null));
            using var saved = new MemoryStream(await SaveAsync(board));
            var restored = (await BoardArchive.RestoreAsync(saved, new BoardStore())).Elements.Single();
            Equal(patch.Padding, restored.Padding);
            Equal(patch.RaffleButtonPadding, restored.RaffleButton!.Padding);

            var invalid = new PaddingSettings(0, 0, 0, -1);
            Assert(!(patch with { Padding = invalid }).IsValid() && !(patch with { RaffleButtonPadding = invalid }).IsValid(),
                "Invalid padding accepted");
            var json = JsonNode.Parse(currentManifest)!;
            json["elements"]![0]!["padding"] = System.Text.Json.JsonSerializer.SerializeToNode(invalid);
            await RejectUnchangedAsync(CreateArchive(json.ToJsonString()), "errors.settingsFileFormat");
        });

        await Run("Invalid borders are rejected in patches and archives", async () =>
        {
            var patch = new ElementPatch(null, null, null, null, null, null, null, null, null);
            foreach (var border in new BorderSettings[] { new(true, "red", 2), new(false, "#112233", 0), new(true, "#112233", 101) })
            {
                Assert(!(patch with { Border = border }).IsValid() && !(patch with { RaffleButtonBorder = border }).IsValid(),
                    "Invalid border accepted");
                var json = JsonNode.Parse(currentManifest)!;
                json["elements"]![0]!["border"] = System.Text.Json.JsonSerializer.SerializeToNode(border);
                await RejectUnchangedAsync(CreateArchive(json.ToJsonString()), "errors.settingsFileFormat");
            }
        });

        await Run("Raffle button backgrounds are independent and survive layout changes and archives", async () =>
        {
            var json = JsonNode.Parse(currentManifest)!;
            var saved = json["elements"]![0]!;
            saved["kind"] = "raffle";
            saved["backgroundColor"] = "#123456";
            saved["raffleButton"] = JsonNode.Parse("""{"x":1000,"y":250,"width":232,"height":112}""");
            var board = new BoardStore();
            using var oldArchive = new MemoryStream(CreateArchive(json.ToJsonString()));
            var original = (await BoardArchive.RestoreAsync(oldArchive, board)).Elements.Single();
            Equal("transparent", original.RaffleButton!.BackgroundColor);
            Equal(new BorderSettings(true, "#ffffff", 1), original.RaffleButton.Border);

            board.Update(original.Id, new(null, null, null, null, null, null, null, null, null,
                RaffleButtonBackgroundColor: "#987654"));
            board.Update(original.Id, new(null, null, null, null, null, null, null, null, null,
                RaffleButtonX: 900));
            board.UpdateCanvas(new("9:16", null));
            var expectedButton = board.Snapshot().Elements.Single().RaffleButton!;
            Equal("#987654", expectedButton.BackgroundColor);

            using var exported = new MemoryStream(await SaveAsync(board));
            var restored = (await BoardArchive.RestoreAsync(exported, new BoardStore())).Elements.Single();
            Equal(expectedButton, restored.RaffleButton!);
            Equal("#123456", restored.BackgroundColor);

            var clear = new ElementPatch(null, null, null, null, null, null, null, null, null,
                RaffleButtonBackgroundColor: "transparent");
            Assert(clear.IsValid() && !(clear with { RaffleButtonBackgroundColor = "red" }).IsValid(),
                "Button background patch validation did not match element backgrounds");
            Equal("transparent", board.Update(original.Id, clear)!.RaffleButton!.BackgroundColor);

            saved["raffleButton"]!["backgroundColor"] = "red";
            await RejectUnchangedAsync(CreateArchive(json.ToJsonString()), "errors.settingsFileFormat");
        });

        await Run("Legacy text, clocks and alarms retain manual sizing when auto-fit is omitted", async () =>
        {
            foreach (var kind in new[] { "text", "clock", "alarm" })
            {
                var json = JsonNode.Parse(currentManifest)!;
                json["elements"]![0]!["kind"] = kind;
                json["elements"]![0]!["fontSize"] = 87;
                using var archive = new MemoryStream(CreateArchive(json.ToJsonString()));
                var restored = await BoardArchive.RestoreAsync(archive, new BoardStore());
                var element = restored.Elements.Single();
                Assert(!element.AutoFit, "Legacy element enabled auto-fit");
                Equal(87, element.FontSize);
            }
        });

        await Run("Invalid auto-fit settings never replace the current board", async () =>
        {
            foreach (var invalid in new JsonNode?[] { JsonValue.Create("true"), JsonValue.Create(1), null })
            {
                var json = JsonNode.Parse(currentManifest)!;
                json["elements"]![0]!["autoFit"] = invalid;
                await RejectUnchangedAsync(CreateArchive(json.ToJsonString()), "errors.settingsFileFormat");
            }
        });

        await Run("Twenty large scripts do not enlarge the JSON manifest with their contents", async () =>
        {
            var source = new BoardStore();
            var content = new string('あ', 64 * 1024) + "\n🌟";
            for (var index = 0; index < BoardStore.MaxElements; index++) source.Add("script", text: content);
            using var bytes = new MemoryStream(await SaveAsync(source));
            using (var zip = new ZipArchive(bytes, ZipArchiveMode.Read, leaveOpen: true))
            {
                Assert(zip.GetEntry("settings.json")!.Length < 20 * 1024, "Script contents enlarged the manifest");
                Equal(BoardStore.MaxElements, zip.Entries.Count(entry => entry.FullName.StartsWith("scripts/")));
            }
            bytes.Position = 0;
            var restored = await BoardArchive.RestoreAsync(bytes, new BoardStore());
            Equal(BoardStore.MaxElements, restored.Elements.Length);
            Assert(restored.Elements.All(element => element.Text == content), "Large script contents changed");
        });

        var scriptManifest = JsonNode.Parse(currentManifest)!.AsObject();
        scriptManifest["elements"]![0]!["kind"] = "script";
        const string scriptName = "scripts/8e271f90573e470eb3c2e43dfe39cacf.txt";
        scriptManifest["elements"]![0]!["scriptFile"] = scriptName;
        await Run("Missing, duplicate and invalid script files never replace the current board", async () =>
        {
            var json = scriptManifest.ToJsonString();
            await RejectUnchangedAsync(CreateArchive(json), "errors.settingsFileFormat");
            await RejectUnchangedAsync(CreateArchive(json,
                [(scriptName, "first"u8.ToArray()), (scriptName, "duplicate"u8.ToArray())]), "errors.settingsFileFormat");
            foreach (var invalid in new byte[][] { [0xc3, 0x28], [0xff, 0xfe, 0x61, 0x00], [0xe3, 0x81] })
                await RejectUnchangedAsync(CreateArchive(json, scriptName, invalid), "errors.settingsFileFormat");

            var second = scriptManifest.DeepClone();
            var missing = second["elements"]![0]!.DeepClone();
            var missingId = Guid.NewGuid();
            missing["id"] = missingId;
            missing["scriptFile"] = $"scripts/{missingId:N}.txt";
            second["elements"]!.AsArray().Add(missing);
            await RejectUnchangedAsync(CreateArchive(second.ToJsonString(), scriptName, "valid first script"u8.ToArray()),
                "errors.settingsFileFormat");
        });

        await Run("Script references must match the element ID and cannot conflict with inline contents", async () =>
        {
            Action<JsonNode>[] corruptions = [
                json => json["elements"]![0]!.AsObject().Remove("scriptFile"),
                json => json["elements"]![0]!["scriptFile"] = "../script.txt",
                json => json["elements"]![0]!["scriptFile"] = $"scripts/{Guid.NewGuid():N}.txt",
                json => json["elements"]![0]!["text"] = "conflicting body",
                json => json["elements"]![0]!["kind"] = "text"
            ];
            foreach (var corrupt in corruptions)
            {
                var json = scriptManifest.DeepClone();
                corrupt(json);
                await RejectUnchangedAsync(CreateArchive(json.ToJsonString(), scriptName, "body"u8.ToArray()),
                    "errors.settingsFileFormat");
            }
        });

        await Run("Script sizes are checked before allocation and against the actual decompressed bytes", async () =>
        {
            var json = scriptManifest.ToJsonString();
            var bytes = "test body"u8.ToArray();
            await RejectUnchangedAsync(WithEntryLength(CreateArchive(json, scriptName, bytes), scriptName,
                1024L * 1024 * 1024 + 1), "errors.settingsFileSize");
            await RejectUnchangedAsync(WithEntryLength(CreateArchive(json, scriptName, bytes,
                CompressionLevel.NoCompression), scriptName, 1), "errors.settingsFileSize");
            await RejectUnchangedAsync(WithEntryLength(CreateArchive(json, scriptName, bytes),
                scriptName, 1), "errors.settingsFileFormat");
            await RejectUnchangedAsync(WithEntryLength(CreateArchive(json, scriptName, bytes,
                CompressionLevel.NoCompression), scriptName, bytes.Length + 1), "errors.settingsFileFormat");
            // A permitted declared size must not cause an allocation of that size for a tiny entry.
            await RejectUnchangedAsync(WithEntryLength(CreateArchive(json, scriptName, bytes,
                CompressionLevel.NoCompression), scriptName, 1024L * 1024 * 1024), "errors.settingsFileFormat");
        });

        await Run("Extra JSON fields and archive entries are ignored", async () =>
        {
            var json = JsonNode.Parse(currentManifest)!.AsObject();
            json["futureSetting"] = new JsonObject { ["enabled"] = true };
            json["elements"]![0]!["futureElementSetting"] = "value";
            using var archive = new MemoryStream(CreateArchive(json.ToJsonString(), "../unused.txt", "ignored"u8.ToArray()));
            Equal(1, (await BoardArchive.RestoreAsync(archive, new BoardStore())).Elements.Length);
        });

        await Run("Manifest size checks use a separate 512 MiB limit before reading JSON", async () =>
        {
            Equal(536_870_912L, BoardArchive.MaxManifestBytes);
            Assert(BoardArchive.MaxArchiveBytes > BoardArchive.MaxManifestBytes, "ZIP limit includes image bytes");
            // Only metadata is enlarged; the actual payload remains one byte.
            foreach (var length in new[] { BoardArchive.MaxManifestBytes - 1, BoardArchive.MaxManifestBytes })
            {
                using var archive = new ArchiveReadStream(WithManifestLength(CreateArchive("{"), length));
                await RejectUnchangedAsync([], "errors.settingsFileFormat", archive);
                Assert(archive.EntryBytesRead > 0, "A manifest at the size limit was rejected before reading");
            }
            using var oversized = new ArchiveReadStream(WithManifestLength(CreateArchive("{"), BoardArchive.MaxManifestBytes + 1));
            await RejectUnchangedAsync([], "errors.settingsFileSize", oversized);
            Equal(0L, oversized.EntryBytesRead);
        });

        await Run("A damaged scene name cannot replace a running board even if the JSON is valid", async () =>
        {
            var clock = new SceneClock();
            var board = new BoardStore(clock);
            var first = board.Snapshot().Scenes!.Items[0].Id;
            board.ControlScenes(new(board.Snapshot().Scenes!.Version, "add", first));
            board.ControlScenes(new(board.Snapshot().Scenes!.Version, "edit", first, "Opening", "delay", 5));
            var before = board.Snapshot();
            using var original = new ZipArchive(new MemoryStream(await SaveAsync(board)), ZipArchiveMode.Read);
            using var reader = new StreamReader(original.GetEntry("settings.json")!.Open());
            var bytes = CreateArchive(await reader.ReadToEndAsync(), compression: CompressionLevel.NoCompression);
            var offset = bytes.AsSpan().IndexOf("Opening"u8);
            bytes[offset] = (byte)'X';
            using var corrupt = new MemoryStream(bytes);
            try
            {
                await BoardArchive.RestoreAsync(corrupt, board);
                throw new InvalidOperationException("Corrupt scene name was restored");
            }
            catch (BoardArchiveException error) { Equal("errors.settingsFileFormat", error.ErrorKey); }
            AssertUnchanged(before, board.Snapshot());
            clock.Fire();
            Equal(1, board.Snapshot().Scenes!.Current);
        });

        await Run("Understated ZIP lengths cannot bypass the decompressed byte limit", async () =>
        {
            await RejectUnchangedAsync(WithManifestLength(CreateArchive(currentManifest,
                compression: CompressionLevel.NoCompression), 16), "errors.settingsFileSize");
            // A truncated deflated entry is also invalid.
            await RejectUnchangedAsync(WithManifestLength(CreateArchive(currentManifest), 16), "errors.settingsFileFormat");
        });

        await Run("Twenty elements and long split tokens restore while nested future arrays are ignored", async () =>
        {
            var json = JsonNode.Parse(currentManifest)!.AsObject();
            var template = json["elements"]![0]!;
            json["elements"] = new JsonArray(Enumerable.Range(0, BoardStore.MaxElements).Select(_ =>
            {
                var element = template.DeepClone();
                element["id"] = Guid.NewGuid();
                return element;
            }).ToArray());
            var text = new string('あ', 12_000) + "\n\"split 🌟\"";
            json["elements"]![0]!["text"] = text;
            json["futureSetting"] = new JsonObject
            {
                ["elements"] = new JsonArray(Enumerable.Range(0, BoardStore.MaxElements + 1)
                    .Select(_ => JsonValue.Create("ignored")).ToArray())
            };
            using var archive = new MemoryStream(CreateArchive(json.ToJsonString()));
            var restored = await BoardArchive.RestoreAsync(archive, new BoardStore());
            Equal(BoardStore.MaxElements, restored.Elements.Length);
            Equal(text, restored.Elements[0].Text);
        });

        await Run("The twenty-first element is rejected before its large body is read", async () =>
        {
            var json = JsonNode.Parse(currentManifest)!.AsObject();
            var template = json["elements"]![0]!;
            json["elements"] = new JsonArray(Enumerable.Range(0, BoardStore.MaxElements + 1).Select(_ =>
            {
                var element = template.DeepClone();
                element["id"] = Guid.NewGuid();
                return element;
            }).ToArray());
            json["elements"]![BoardStore.MaxElements]!["text"] = new string('x', 128 * 1024);
            foreach (var name in new[] { "elements", "ElEmEnTs", "\\u0065lements" })
            {
                var document = json.ToJsonString().Replace("\"elements\"", $"\"{name}\"");
                using var archive = new ArchiveReadStream(CreateArchive(document, compression: CompressionLevel.NoCompression));
                await RejectUnchangedAsync([], "errors.settingsFileFormat", archive);
                Assert(archive.EntryBytesRead < 32 * 1024, "The excess element body was read before rejection");
            }
        });

        await Run("Streaming validation preserves UTF-8 BOM support across one-byte reads", async () =>
        {
            using var archive = new ArchiveReadStream(CreateArchive("\uFEFF" + currentManifest,
                compression: CompressionLevel.NoCompression), maxReadBytes: 1);
            Equal(1, (await BoardArchive.RestoreAsync(archive, new BoardStore())).Elements.Length);
        });

        await Run("Omitted clock settings default to 24-hour display with seconds", async () =>
        {
            var json = JsonNode.Parse(currentManifest)!.AsObject();
            json["elements"]![0]!["kind"] = "clock";
            using var archive = new MemoryStream(CreateArchive(json.ToJsonString()));
            var element = (await BoardArchive.RestoreAsync(archive, new BoardStore())).Elements.Single();
            Equal(24, element.ClockHourFormat);
            Assert(element.ClockShowSeconds, "Default clock settings lost their seconds");
        });

        await Run("Saving a counting alarm preserves both messages without changing the live alarm", async () =>
        {
            var clock = new ManualTimeProvider();
            var source = new BoardStore(clock);
            var id = source.Add("alarm", text: "finished", countdownText: "counting")!.Id;
            source.ScheduleAlarm(id, new(clock.Now.AddMinutes(1)));
            var original = source.Snapshot();
            using var archive = new MemoryStream(await SaveAsync(source));
            var restored = (await BoardArchive.RestoreAsync(archive, new BoardStore(clock))).Elements.Single();
            Assert(!restored.Visible && restored.AlarmSchedule is null && restored.DisplaySchedule is null, "Restored alarm is armed");
            Equal("counting", restored.CountdownText);
            Equal("finished", restored.Text);
            Equal(original.Revision, source.Snapshot().Revision);
            Equal(original.Elements.Single(), source.Snapshot().Elements.Single());
        });

        await Run("A delayed alarm restores hidden with both schedules cleared without altering the live board", async () =>
        {
            var clock = new ManualTimeProvider();
            var source = new BoardStore(clock);
            var id = source.Add("alarm", text: "finished", countdownText: "counting")!.Id;
            source.ScheduleDisplay(id, 10, clock.Now.AddMinutes(1));
            var original = source.Snapshot();
            using var archive = new MemoryStream(await SaveAsync(source));
            var restored = (await BoardArchive.RestoreAsync(archive, new BoardStore(clock))).Elements.Single();
            Assert(!restored.Visible && restored.DisplaySchedule is null && restored.AlarmSchedule is null,
                "Restored alarm retained a schedule");
            Equal("counting", restored.CountdownText);
            Equal("finished", restored.Text);
            Equal(original.Revision, source.Snapshot().Revision);
            Equal(original.Elements.Single(), source.Snapshot().Elements.Single());
        });

        await Run("Restoring even a visible alarm in the manifest leaves it disarmed", async () =>
        {
            var json = JsonNode.Parse(currentManifest)!.AsObject();
            json["elements"]![0]!["kind"] = "alarm";
            json["elements"]![0]!["visible"] = true;
            json["elements"]![0]!["text"] = "finished";
            json["elements"]![0]!["countdownText"] = "counting";
            using var archive = new MemoryStream(CreateArchive(json.ToJsonString()));
            var element = (await BoardArchive.RestoreAsync(archive, new BoardStore())).Elements.Single();
            Assert(!element.Visible && element.AlarmSchedule is null && element.DisplaySchedule is null, "Restored alarm is enabled");
            Equal("finished", element.Text);
            Equal("counting", element.CountdownText);
        });

        await Run("Unsupported versions are rejected without changing the board", async () =>
        {
            foreach (var version in new[] { -1, 0, BoardArchive.CurrentVersion + 1, int.MaxValue })
            {
                var json = JsonNode.Parse(currentManifest)!.AsObject();
                json["version"] = version;
                await RejectUnchangedAsync(CreateArchive(json.ToJsonString()), "errors.settingsFileVersion");
            }
        });

        await Run("Invalid settings never partially overwrite the current board", async () =>
        {
            Action<JsonObject>[] corruptions = [
                json => json["format"] = "another-app",
                json => json["canvas"] = null,
                json => json["canvas"]!["aspectRatio"] = "invalid",
                json => json["canvas"]!["backgroundColor"] = "#fff",
                json => json["elements"] = null,
                json => json["elements"]!.AsArray().Add(json["elements"]![0]!.DeepClone()),
                json => json["elements"] = new JsonArray(Enumerable.Range(0, 21)
                    .Select(_ => json["elements"]![0]!.DeepClone()).ToArray()),
                json => json["elements"]![0] = null,
                json => json["elements"]![0]!["kind"] = "unknown",
                json => json["elements"]![0]!["text"] = null,
                json => json["elements"]![0]!["countdownText"] = null,
                json => json["elements"]![0]!["width"] = -1,
                json => json["elements"]![0]!["x"] = 9000,
                json => json["elements"]![0]!["color"] = "#123456\n",
                json => json["elements"]![0]!["scriptSpeed"] = 301,
                json => json["elements"]![0]!["clockHourFormat"] = 13,
                json => json["elements"]![0]!["clockShowSeconds"] = "false"
            ];
            foreach (var corrupt in corruptions)
            {
                var json = JsonNode.Parse(currentManifest)!.AsObject();
                corrupt(json);
                await RejectUnchangedAsync(CreateArchive(json.ToJsonString()), "errors.settingsFileFormat");
            }
        });

        await Run("Missing and corrupt image entries are rejected before replacing any settings", async () =>
        {
            var json = JsonNode.Parse(currentManifest)!.AsObject();
            json["elements"]![0]!["kind"] = "image";
            await RejectUnchangedAsync(CreateArchive(json.ToJsonString()), "errors.settingsFileFormat");
            var name = "images/8e271f90573e470eb3c2e43dfe39cacf";
            await RejectUnchangedAsync(CreateArchive(json.ToJsonString(), name, "invalid"u8.ToArray()), "errors.settingsFileFormat");
            foreach (var (_, bytes) in ImageFixtures.All)
                await RejectUnchangedAsync(CreateArchive(json.ToJsonString(), name, bytes[..8]), "errors.settingsFileFormat");
            await RejectUnchangedAsync(CreateArchive(json.ToJsonString(), name, []), "errors.settingsFileSize");
        });

        await Run("Malformed ZIP, JSON and duplicate manifests leave existing settings intact", async () =>
        {
            await RejectUnchangedAsync("not a zip"u8.ToArray(), "errors.settingsFileFormat");
            await RejectUnchangedAsync(CreateArchive("{"), "errors.settingsFileFormat");
            await RejectUnchangedAsync(CreateArchive("null"), "errors.settingsFileFormat");
            await RejectUnchangedAsync(CreateArchive("{\"\\uD800\":0}"), "errors.settingsFileFormat");
            await RejectUnchangedAsync(CreateArchive("{\"\\uDC00\":0}"), "errors.settingsFileFormat");
            await RejectUnchangedAsync(CreateArchive(currentManifest, "settings.json", Encoding.UTF8.GetBytes(currentManifest)), "errors.settingsFileFormat");
        });

        await Run("Empty boards can be saved and restored", async () =>
        {
            var target = new BoardStore();
            target.Add("text");
            using var archive = new MemoryStream(await SaveAsync(new BoardStore()));
            var restored = await BoardArchive.RestoreAsync(archive, target);
            Equal(0, restored.Elements.Length);
            Equal(new CanvasSettings(), restored.Canvas);
        });

        await Run("Cancellation never applies partially read settings", async () =>
        {
            var target = new BoardStore(new ManualTimeProvider());
            target.Add("text");
            var before = target.Snapshot();
            using var archive = new MemoryStream(CreateArchive(currentManifest));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            try
            {
                await BoardArchive.RestoreAsync(archive, target, cancellation.Token);
                throw new InvalidOperationException("Canceled restore succeeded");
            }
            catch (OperationCanceledException) { }
            AssertUnchanged(before, target.Snapshot());
        });

        return passed;

        async Task Run(string name, Func<Task> test)
        {
            await test();
            passed++;
            Console.WriteLine($"PASS: {name}");
        }
    }

    private static async Task<byte[]> SaveAsync(BoardStore board)
    {
        using var stream = new MemoryStream();
        await BoardArchive.WriteAsync(stream, board);
        return stream.ToArray();
    }

    private static byte[] CreateArchive(string json, string? extraName = null, byte[]? extraBytes = null,
        CompressionLevel compression = CompressionLevel.Optimal) =>
        CreateArchive(json, extraName is null ? [] : [(extraName, extraBytes!)], compression);

    private static byte[] CreateArchive(string json, (string Name, byte[] Bytes)[] extraEntries,
        CompressionLevel compression = CompressionLevel.Optimal)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var writer = new StreamWriter(archive.CreateEntry("settings.json", compression).Open(), new UTF8Encoding(false)))
                writer.Write(json);
            foreach (var extra in extraEntries)
            {
                using var entry = archive.CreateEntry(extra.Name, compression).Open();
                entry.Write(extra.Bytes);
            }
        }
        return stream.ToArray();
    }

    private static byte[] WithManifestLength(byte[] bytes, long length) => WithEntryLength(bytes, "settings.json", length);

    private static byte[] WithEntryLength(byte[] bytes, string name, long length)
    {
        var directory = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(bytes.Length - 22 + 16)));
        while (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(directory)) == 0x02014b50u)
        {
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(directory + 28));
            if (Encoding.UTF8.GetString(bytes.AsSpan(directory + 46, nameLength)) == name)
            {
                var local = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(directory + 42)));
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(directory + 24), checked((uint)length));
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(local + 22), checked((uint)length));
                return bytes;
            }
            directory += 46 + nameLength + BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(directory + 30))
                + BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(directory + 32));
        }
        throw new InvalidOperationException($"Entry not found: {name}");
    }

    private sealed class ArchiveReadStream(byte[] bytes, int maxReadBytes = int.MaxValue) : MemoryStream(bytes)
    {
        private readonly byte[] data = bytes;
        private readonly long entryStart = 30 + BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(26))
            + BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(28));
        private readonly long entryLength = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(18));
        private bool readingEntry;
        public long EntryBytesRead { get; private set; }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            var start = Position;
            var count = (int)Math.Min(Math.Min(buffer.Length, maxReadBytes), Math.Max(0, Length - start));
            data.AsSpan((int)Math.Min(start, Length), count).CopyTo(buffer);
            Position += count;
            if (start == entryStart) readingEntry = true;
            if (readingEntry)
                EntryBytesRead += Math.Max(0, Math.Min(start + count, entryStart + entryLength) - Math.Max(start, entryStart));
            return count;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Read(buffer.Span));
        }
    }

    private static async Task RejectUnchangedAsync(byte[] bytes, string errorKey, Stream? source = null)
    {
        var target = new BoardStore(new ManualTimeProvider());
        var image = target.Add("image", new("GIF89a"u8.ToArray(), "image/gif"))!;
        target.UpdateCanvas(new("4:3", "#abcdef"));
        var before = target.Snapshot();
        var subscription = target.Subscribe();
        subscription.Reader.TryRead(out _);
        using var archive = source ?? new MemoryStream(bytes);
        try
        {
            await BoardArchive.RestoreAsync(archive, target);
            throw new InvalidOperationException("Invalid restore succeeded");
        }
        catch (BoardArchiveException exception) { Equal(errorKey, exception.ErrorKey); }
        AssertUnchanged(before, target.Snapshot());
        Assert(target.GetImage(image.Id)!.Bytes.SequenceEqual("GIF89a"u8.ToArray()), "Existing image changed");
        Assert(!subscription.Reader.TryRead(out _), "Failed restore published a state change");
        target.Unsubscribe(subscription.Id);
    }

    private static void AssertUnchanged(BoardSnapshot before, BoardSnapshot after)
    {
        Equal(before.Revision, after.Revision);
        Equal(before.Canvas, after.Canvas);
        Equal(before.Scenes, after.Scenes);
        Assert(before.Elements.SequenceEqual(after.Elements), "Existing elements changed");
    }

    private static void Equal<T>(T expected, T actual) =>
        Assert(EqualityComparer<T>.Default.Equals(expected, actual), $"Expected {expected}; actual {actual}");

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
