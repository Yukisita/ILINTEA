using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Http.Features;
using ILINTEA;

var starting = true;
#if WINDOWS
WebApplicationBuilder builder;
try
{
    builder = CreateConfiguredBuilder(args);
}
catch (Exception exception)
{
    TrayApplication.ShowStartupError($"{I18n.Text("tray.configurationError")}\n\n{exception.GetBaseException().Message}");
    return;
}

using var instance = TrayApplication.AcquireInstance();
if (instance is null) return;
#else
var builder = CreateConfiguredBuilder(args);
#endif

if (!int.TryParse(builder.Configuration["Server:Port"], out var port) || port is < 1 or > 65535)
{
#if WINDOWS
    TrayApplication.ShowStartupError(I18n.Text("tray.invalidPort"));
    return;
#else
    throw new InvalidOperationException("Invalid [Server] Port in ILINTEA.ini. Expected 1-65535.");
#endif
}
builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Warning);
// Report expected port conflicts below; retain normal host diagnostics once running.
builder.Logging.AddFilter("Microsoft.Extensions.Hosting.Internal.Host",
    level => level >= LogLevel.Information && (!starting || level >= LogLevel.Critical));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<BoardStore>();
builder.Services.Configure<FormOptions>(options => options.MultipartBodyLengthLimit = UploadLimits.MaxFileBytes);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = UploadLimits.MaxRequestBodyBytes);
#if WINDOWS
WebApplication app;
try
{
    app = builder.Build();
}
catch (Exception exception)
{
    TrayApplication.ShowStartupError($"{I18n.Text("tray.configurationError")}\n\n{exception.GetBaseException().Message}");
    return;
}
#else
var app = builder.Build();
#endif
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var version = typeof(Program).Assembly.GetName().Version!.ToString();

app.UseDefaultFiles();
app.UseStaticFiles();
var fonts = FontCatalog.Load(Path.Combine(app.Environment.ContentRootPath, "fonts"));
app.MapGet("/api/fonts", (HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return Results.Ok(fonts.List());
});
app.MapGet("/api/fonts/{id}", (string id) => fonts.Serve(id));
app.MapGet("/licenses/NotoSansJP/OFL.txt", () => Results.File(
    Path.Combine(app.Environment.ContentRootPath, "licenses", "NotoSansJP", "OFL.txt"), "text/plain; charset=utf-8"));
app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(30),
    KeepAliveTimeout = TimeSpan.FromSeconds(30)
});

app.MapGet("/LICENSE", () => Results.File(
    Path.Combine(app.Environment.ContentRootPath, "LICENSE"), "text/plain; charset=utf-8"));
app.MapGet("/THIRD-PARTY-NOTICES.txt", () => Results.File(
    Path.Combine(app.Environment.ContentRootPath, "licenses", "THIRD-PARTY-NOTICES.txt"), "text/plain; charset=utf-8"));
foreach (var noticeFile in new[] { "LICENSE.txt", "THIRD-PARTY-NOTICES.txt", "ADDITIONAL-NOTICES.txt" })
{
    app.MapGet($"/licenses/SkiaSharp/{noticeFile}", () => Results.File(
        Path.Combine(app.Environment.ContentRootPath, "licenses", "SkiaSharp", noticeFile), "text/plain; charset=utf-8"));
}

app.MapGet("/api/app-info", () => new { version });
app.MapGet("/api/board", (BoardStore board) => board.Snapshot());
app.MapPost("/api/scenes", (SceneCommand command, BoardStore board) =>
    board.ControlScenes(command) is { } snapshot ? Results.Ok(snapshot) : Results.Conflict());
var raffleRoutes = app.MapGroup("/api/raffle/{elementId:guid}");
raffleRoutes.MapPut("/roster", ImportRaffleRoster);
raffleRoutes.MapGet("/roster-file", ReviewRaffleRoster);
raffleRoutes.MapPut("/winner-count", (BoardStore board, Guid elementId, int winnerCount,
    Guid expectedId, bool confirmVisible = false) =>
    RaffleResult(board.ConfigureRaffle(elementId, expectedId, null, winnerCount, confirmVisible)));
raffleRoutes.MapPut("/presentation", (BoardStore board, Guid elementId, string presentation, Guid? expectedId) =>
    presentation is "shuffle" or Raffle.FullShuffle or Raffle.Countdown
        ? RaffleResult(board.ConfigureRafflePresentation(elementId, expectedId, presentation: presentation))
        : Results.BadRequest(I18n.Error("raffle.invalidPresentation")));
raffleRoutes.MapPut("/duration", (BoardStore board, Guid elementId, int seconds, Guid? expectedId) =>
    Raffle.IsDurationValid(seconds)
        ? RaffleResult(board.ConfigureRafflePresentation(elementId, expectedId, durationSeconds: seconds))
        : Results.BadRequest(I18n.Error("raffle.invalidDuration")));
raffleRoutes.MapPost("/{id:guid}/{action}", (BoardStore board, Guid elementId, Guid id, string action) =>
    RaffleResult(board.ControlRaffle(elementId, id, action)));
raffleRoutes.MapPost("/admin/{id:guid}/{action}", (BoardStore board, Guid elementId, Guid id, string action) =>
    RaffleResult(board.ControlRaffle(elementId, id, action, allowHidden: true)));
app.MapPost("/api/highlight", (BoardStore board) => board.HighlightScreen());
app.MapDelete("/api/highlight/{id:guid}", (Guid id, BoardStore board) =>
{
    var snapshot = board.ClearHighlight(id);
    return snapshot is null ? Results.NotFound(I18n.Error("errors.highlightMissing")) : Results.Ok(snapshot);
});
app.MapGet("/api/settings/download", async (BoardStore board, CancellationToken cancellationToken) =>
{
    var file = CreateTemporaryFile();
    try
    {
        await BoardArchive.WriteAsync(file, board, cancellationToken);
        file.Position = 0;
        return Results.File(file, "application/zip", "ILINTEA-settings.zip");
    }
    catch
    {
        await file.DisposeAsync();
        throw;
    }
});
app.MapPost("/api/settings/upload", async (HttpContext context, BoardStore board) =>
{
    if (context.Request.ContentLength is 0 or > BoardArchive.MaxArchiveBytes)
        return Results.BadRequest(I18n.Error("errors.settingsFileSize"));
    if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodyLimit)
        bodyLimit.MaxRequestBodySize = BoardArchive.MaxArchiveBytes;
    await using var file = CreateTemporaryFile();
    try
    {
        await context.Request.Body.CopyToAsync(file, context.RequestAborted);
        file.Position = 0;
        return Results.Ok(await BoardArchive.RestoreAsync(file, board, context.RequestAborted));
    }
    catch (BoardArchiveException exception)
    {
        return Results.BadRequest(I18n.Error(exception.ErrorKey));
    }
});
app.MapPatch("/api/canvas", (CanvasPatch patch, BoardStore board) =>
    patch.IsValid() ? Results.Ok(board.UpdateCanvas(patch))
        : Results.BadRequest(I18n.Error("errors.canvas")));
app.MapGet("/api/viewer-url", (HttpRequest request) =>
{
    var url = ViewerLink.Create(request);
    return url is null
        ? Results.Json(I18n.Error("errors.lanAddress"), statusCode: 503)
        : Results.Ok(new { url });
});
app.Map("/api/events", async (HttpContext context, BoardStore board) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }
    if (context.Request.Headers.Origin.Count > 0 && !string.Equals(
        context.Request.Headers.Origin.ToString(), $"{context.Request.Scheme}://{context.Request.Host}",
        StringComparison.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
        context.RequestAborted, app.Lifetime.ApplicationStopping);
    var token = cancellation.Token;
    var subscription = board.Subscribe();
    var receiving = WaitForSocketCloseAsync(socket, cancellation);
    try
    {
        await foreach (var state in subscription.Reader.ReadAllAsync(token))
        {
            var message = JsonSerializer.SerializeToUtf8Bytes(state, json);
            await socket.SendAsync(message.AsMemory(), WebSocketMessageType.Text, true, token);
        }
    }
    catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    catch (WebSocketException) { }
    finally
    {
        board.Unsubscribe(subscription.Id);
        cancellation.Cancel();
        await receiving;
        if (socket.State == WebSocketState.CloseReceived)
        {
            using var closing = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try { await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, closing.Token); }
            catch (OperationCanceledException) when (closing.IsCancellationRequested) { }
            catch (WebSocketException) { }
        }
    }
});

app.MapPost("/api/elements", (CreateElement request, BoardStore board) =>
{
    if (request.Kind is not ("text" or "clock" or "script" or "alarm" or "raffle"))
        return Results.BadRequest(I18n.Error("errors.elementKind"));
    if (request.Kind == "script" && (string.IsNullOrWhiteSpace(request.Text) || !UploadLimits.TextFits(request.Text)))
        return Results.BadRequest(I18n.Error("errors.scriptContent"));
    if ((request.Text is not null && !UploadLimits.TextFits(request.Text)) ||
        (request.CountdownText is not null && !UploadLimits.TextFits(request.CountdownText)))
        return Results.BadRequest(I18n.Error("errors.settings"));
    var element = board.Add(request.Kind, text: request.Text, countdownText: request.CountdownText, sceneId: request.SceneId);
    return element is null ? Results.BadRequest(I18n.Error("errors.elementLimit")) : Results.Ok(element);
});

app.MapPost("/api/elements/{id:guid}/order", (Guid id, MoveElement request, BoardStore board) =>
{
    if (request.Offset is not (-1 or 1)) return Results.BadRequest(I18n.Error("errors.elementOrder"));
    var snapshot = board.Move(id, request.Offset);
    return snapshot is null ? Results.NotFound(I18n.Error("errors.elementMissing")) : Results.Ok(snapshot);
});

app.MapPost("/api/elements/{id:guid}/playback", (Guid id, ScriptControl control, BoardStore board) =>
{
    if (!control.IsValid()) return Results.BadRequest(I18n.Error("errors.scriptSpeed"));
    var element = board.ControlScript(id, control);
    if (element is null && control.Action == "play" && board.Snapshot().Elements.Any(e => e.Id == id && e.Kind == "script"))
        return Results.Conflict(I18n.Error("errors.scriptHidden"));
    return element is null ? Results.NotFound(I18n.Error("errors.scriptMissing")) : Results.Ok(element);
});

app.MapPatch("/api/elements/{id:guid}", (Guid id, ElementPatch patch, BoardStore board, long? sceneVersion) =>
{
    if (!patch.IsValid())
        return Results.BadRequest(I18n.Error("errors.settings"));
    var element = board.Update(id, patch, sceneVersion, fonts, out var conflict, out var invalidFont);
    if (invalidFont) return Results.BadRequest(I18n.Error("errors.settings"));
    if (conflict) return Results.Conflict(I18n.Error("display.conflict"));
    return element is null ? Results.NotFound(I18n.Error("errors.elementMissing")) : Results.Ok(element);
});

app.MapPut("/api/elements/{id:guid}/alarm", (Guid id, ScheduleAlarm request, BoardStore board, TimeProvider timeProvider) =>
{
    if (request.At <= timeProvider.GetUtcNow())
        return Results.BadRequest(I18n.Error("errors.alarmFuture"));
    var element = board.ScheduleAlarm(id, request);
    return element is null ? Results.NotFound(I18n.Error("errors.alarmMissing")) : Results.Ok(element);
});

app.MapDelete("/api/elements/{id:guid}/alarm/{scheduleId:guid}", (Guid id, Guid scheduleId, BoardStore board) =>
    board.CancelAlarm(id, scheduleId) ? Results.NoContent()
        : Results.NotFound(I18n.Error("errors.alarmScheduleMissing")));

app.MapPost("/api/elements/{id:guid}/display-schedule", (Guid id, ScheduleDisplay request, BoardStore board, TimeProvider timeProvider) =>
{
    if (request.DelaySeconds is < 1 or > 86400)
        return Results.BadRequest(I18n.Error("errors.displayDelay"));
    var current = board.Snapshot().Elements.FirstOrDefault(element => element.Id == id);
    if (current is null) return Results.NotFound(I18n.Error("errors.elementMissing"));
    if (current.Kind == "alarm" && (request.AlarmAt is null || request.AlarmAt <= timeProvider.GetUtcNow()))
        return Results.BadRequest(I18n.Error("errors.alarmFuture"));
    var element = board.ScheduleDisplay(id, request.DelaySeconds, request.AlarmAt);
    return element is null ? Results.NotFound(I18n.Error("errors.elementMissing")) : Results.Ok(element);
});
app.MapDelete("/api/elements/{id:guid}/display-schedule/{scheduleId:guid}", (Guid id, Guid scheduleId, BoardStore board) =>
    board.CancelDisplay(id, scheduleId) ? Results.NoContent()
        : Results.NotFound(I18n.Error("errors.scheduleMissing")));

app.MapDelete("/api/elements/{id:guid}", (Guid id, BoardStore board, long? confirmedSceneVersion) =>
    board.Remove(id, confirmedSceneVersion) switch
    {
        BoardStore.RemovalResult.Removed => Results.NoContent(),
        BoardStore.RemovalResult.Missing => Results.NotFound(I18n.Error("errors.elementMissing")),
        _ => Results.Conflict(I18n.Error("delete.stateChanged"))
    });

app.MapPost("/api/images", (IFormFile file, BoardStore board, CancellationToken cancellationToken, Guid? sceneId) =>
    SaveImage(null, file, board, cancellationToken, sceneId)).DisableAntiforgery();
app.MapPut("/api/images/{id:guid}", (Guid id, IFormFile file, BoardStore board, CancellationToken cancellationToken) =>
    SaveImage(id, file, board, cancellationToken)).DisableAntiforgery();

app.MapGet("/api/images/{id:guid}", (Guid id, BoardStore board) =>
{
    var image = board.GetImage(id);
    return image is null ? Results.NotFound() : Results.File(image.Bytes, image.ContentType);
});
app.MapGet("/view/", (IWebHostEnvironment environment) =>
    Results.File(Path.Combine(environment.WebRootPath, "index.html"), "text/html; charset=utf-8"));
app.Lifetime.ApplicationStarted.Register(() =>
{
    starting = false;
#if !WINDOWS
    Console.WriteLine("ILINTEA");
    Console.WriteLine($"  Local:   http://localhost:{port}/");
    if (ViewerLink.FindLanAddress() is { } address)
        Console.WriteLine($"  Network: http://{address}:{port}/");
    Console.WriteLine();
    Console.WriteLine("Press Ctrl+C to stop.");
#endif
});

#if WINDOWS
try
{
    await TrayApplication.RunAsync(app, port);
}
catch (Exception exception) when (starting)
{
    var message = GetPortError(exception) switch
    {
        SocketError.AddressAlreadyInUse => string.Format(I18n.Text("tray.portInUse"), port),
        SocketError.AccessDenied => string.Format(I18n.Text("tray.portAccessDenied"), port),
        _ => $"{I18n.Text("tray.startupError")}\n\n{exception.GetBaseException().Message}"
    };
    TrayApplication.ShowStartupError(message);
}
#else
try
{
    await app.RunAsync();
}
catch (Exception exception) when (starting && GetPortError(exception) is { } error)
{
    var reason = error == SocketError.AddressAlreadyInUse ? "address already in use." : "permission denied.";
    Console.Error.WriteLine($"Error: Cannot listen on port {port}: {reason}");
    Console.Error.WriteLine("Stop the other app or change [Server] Port in ILINTEA.ini.");
    Environment.ExitCode = 1;
    if (!Console.IsInputRedirected)
    {
        Console.WriteLine("Press Enter to exit.");
        Console.ReadLine();
    }
}
#endif

static WebApplicationBuilder CreateConfiguredBuilder(string[] args)
{
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
        Args = args,
        ContentRootPath = AppContext.BaseDirectory,
        WebRootPath = "wwwroot"
    });
    builder.Configuration.AddIniFile("ILINTEA.ini", optional: false, reloadOnChange: false);
    I18n.SetLanguage(builder.Configuration["I18n:Language"]);
    return builder;
}

// A receive must stay active to observe close frames and keep-alive responses, even on an idle board.
static async Task WaitForSocketCloseAsync(WebSocket socket, CancellationTokenSource cancellation)
{
    try
    {
        var buffer = new byte[256];
        while (true)
        {
            var message = await socket.ReceiveAsync(buffer.AsMemory(), cancellation.Token);
            if (message.MessageType == WebSocketMessageType.Close) return;
        }
    }
    catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    catch (WebSocketException) { }
    finally { cancellation.Cancel(); }
}

static FileStream CreateTemporaryFile() => new(
    Path.Combine(Path.GetTempPath(), $"ILINTEA-{Guid.NewGuid():N}.tmp"),
    FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920,
    FileOptions.Asynchronous | FileOptions.DeleteOnClose);

static IResult RaffleResult(BoardSnapshot? snapshot) => snapshot is { } state
    ? Results.Ok(state) : Results.Conflict(I18n.Error("raffle.stateChanged"));

static IResult ReviewRaffleRoster(HttpContext context, BoardStore board, Guid elementId)
{
    context.Response.Headers.CacheControl = "no-store";
    var review = board.ReviewRaffleRoster(elementId);
    return review is null ? Results.NotFound() : Results.Ok(review);
}

static async Task<IResult> ImportRaffleRoster(HttpRequest request, BoardStore board, Guid elementId, Guid? expectedId)
{
    const long maxBodyBytes = RaffleCsv.MaxBytes + 16 * 1024;
    if (request.ContentLength > maxBodyBytes) return Results.BadRequest(I18n.Error("raffle.csvSize"));
    if (!request.HasFormContentType) return Results.BadRequest(I18n.Error("raffle.csvEmpty"));
    if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodyLimit)
        bodyLimit.MaxRequestBodySize = maxBodyBytes;

    try
    {
        var token = request.HttpContext.RequestAborted;
        var form = await request.ReadFormAsync(new FormOptions { MultipartBodyLengthLimit = RaffleCsv.MaxBytes }, token);
        var file = form.Files.GetFile("file");
        if (file is null) return Results.BadRequest(I18n.Error("raffle.csvEmpty"));
        var roster = await RaffleCsv.ReadAsync(file, token);
        var snapshot = board.ConfigureRaffle(elementId, expectedId, roster, null);
        return snapshot is null ? RaffleResult(null)
            : Results.Ok(new { snapshot, roster.FileName, names = roster.Entries.Select(entry => entry.Name) });
    }
    catch (RaffleCsvException exception)
    {
        return Results.BadRequest(new { error = I18n.Text(exception.ErrorKey), errorKey = exception.ErrorKey, line = exception.Line });
    }
    catch (BadHttpRequestException exception) when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
    {
        return Results.BadRequest(I18n.Error("raffle.csvSize"));
    }
    catch (InvalidDataException)
    {
        return Results.BadRequest(I18n.Error("raffle.csvUpload"));
    }
}

static async Task<IResult> SaveImage(Guid? id, IFormFile file, BoardStore board, CancellationToken cancellationToken, Guid? sceneId = null)
{
    if (file.Length is <= 0 or > UploadLimits.MaxFileBytes)
        return Results.BadRequest(I18n.Error("errors.imageSize"));
    var bytes = new byte[checked((int)file.Length)];
    using var stream = file.OpenReadStream();
    await stream.ReadExactlyAsync(bytes, cancellationToken);
    var contentType = ImageData.DetectContentType(bytes);
    if (contentType is null)
        return Results.BadRequest(I18n.Error("errors.imageFormat"));
    var image = new ImageData(bytes, contentType);
    var element = id is { } imageId ? board.ReplaceImage(imageId, image) : board.Add("image", image, sceneId: sceneId);
    if (element is not null) return Results.Ok(element);
    return id is not null ? Results.NotFound(I18n.Error("errors.elementMissing"))
        : Results.BadRequest(I18n.Error("errors.elementLimit"));
}

static SocketError? GetPortError(Exception exception)
{
    for (Exception? cause = exception; cause is not null; cause = cause.InnerException)
    {
        if (cause is AddressInUseException or SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse })
            return SocketError.AddressAlreadyInUse;
        if (cause is SocketException { SocketErrorCode: SocketError.AccessDenied })
            return SocketError.AccessDenied;
    }
    return null;
}
