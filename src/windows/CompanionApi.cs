using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BedMirror;

public sealed class CompanionApi : IAsyncDisposable
{
    WebApplication? app;
    public async Task Start(SunshineHost host)
    {
        if (app != null) return;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => {
            k.Limits.MaxRequestBodySize = 8 * 1024 * 1024; // Allow bug reports with optional screenshot attachments
            var primary = System.Net.IPAddress.Parse(host.Address);
            foreach (var listenAddress in HostConfig.Addresses().Prepend(primary).Distinct())
            {
                k.Listen(listenAddress, HostConfig.ApiPort, listen => listen.UseHttps(new HttpsConnectionAdapterOptions {
                    ServerCertificate = host.ServerCertificate,
                    ClientCertificateMode = ClientCertificateMode.RequireCertificate,
                    ClientCertificateValidation = (cert, _, _) => host.Trusted(cert)
                }));
            }
        });
        app = builder.Build();
        app.UseWebSockets();
        app.Use(async (context, next) => {
            if (context.Connection.RemoteIpAddress is not { } ip || !HostConfig.IsLocal(ip) || !host.Trusted(await context.Connection.GetClientCertificateAsync())) { context.Response.StatusCode = 403; return; }
            context.Response.Headers.CacheControl = "no-store";
            try { await next(context); }
            catch (Exception e) { if (!context.Response.HasStarted) { context.Response.StatusCode = 400; await context.Response.WriteAsJsonAsync(new { error = e.Message }); } }
        });
        app.MapGet("/v1/status", () => new { protocolVersion = 1, running = host.Ready, privacy = host.Privacy, monitor = host.Selected, audio = AudioControl.Status(), remoteAddress = HostConfig.RemoteAddresses().FirstOrDefault()?.ToString() ?? "", macAddress = SystemTools.GetMacAddressForIp(host.Address) });
        app.MapGet("/v1/reports", () => Results.Ok(ReportStore.GetAll()));
        app.MapGet("/v1/reports/summary", () => Results.Ok(ReportStore.GetSummary()));
        app.MapPost("/v1/reports", (ReportItem report) => {
            var saved = ReportStore.Save(report);
            return Results.Ok(new { success = true, id = saved.Id });
        });
        app.MapDelete("/v1/reports/{id}", (string id) => Results.Ok(new { success = ReportStore.Delete(id) }));
        app.MapDelete("/v1/reports", () => {
            ReportStore.ClearAll();
            return Results.Ok(new { success = true });
        });
        app.MapGet("/v1/cursor", () => CursorInfo.Read(host));
        app.MapPost("/v1/cursor/park", () => Results.Ok(CursorInfo.Park(host)));
        app.MapGet("/v1/monitors", () => new { selected = host.Selected, active = host.ActiveCapture(), monitors = host.Monitors });
        app.MapPost("/v1/monitor", async (MonitorCommand command) => { await host.Switch(command.Id); return Results.Ok(new { reconnect = true }); });
        app.MapPost("/v1/monitor/live", async (MonitorCommand command) =>
        {
            var (index, ticket) = await host.PrepareLiveSwitch(command.Id);
            return Results.Ok(new { index, ticket });
        });
        app.MapPost("/v1/monitor/live/confirm", async (LiveMonitorCommand command) =>
        {
            await host.ConfirmLiveSwitch(command.Ticket);
            return Results.Ok(new { selected = host.Selected });
        });
        app.MapPost("/v1/privacy", async () => { await host.Pause(); return Results.Ok(new { privacy = true }); });
        app.MapPost("/v1/resume", async () => { await host.Resume(); return Results.Ok(new { reconnect = true }); });
        app.MapPost("/v1/media", (MediaCommand command) => { AudioControl.Command(command.Action); return Results.Ok(AudioControl.Status()); });
        app.MapGet("/v1/audio/state", () => Results.Ok(AudioControl.State()));
        app.MapPost("/v1/audio/routing", (AudioRoutingCommand command) => { AudioControl.SetRoutingMode(command.Mode); return Results.Ok(AudioControl.State()); });
        app.Map("/v1/audio/chat", async (HttpContext context) =>
        {
            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = 400;
                return;
            }
            using var ws = await context.WebSockets.AcceptWebSocketAsync();
            await ChatAudioCapture.StreamToWebSocketAsync(ws, context.RequestAborted);
        });
        app.MapPost("/v1/power", (PowerCommand command) => Results.Ok(SystemTools.ExecutePowerAction(command.Action)));
        app.MapGet("/v1/clipboard", () => Results.Ok(new { text = SystemTools.GetClipboardText() }));
        app.MapPost("/v1/clipboard", (ClipboardCommand command) => { SystemTools.SetClipboardText(command.Text ?? ""); return Results.Ok(new { success = true }); });
        app.MapGet("/v1/windows", () => Results.Ok(new { windows = SystemTools.ListOpenWindows() }));
        app.MapPost("/v1/windows/focus", (WindowFocusCommand command) => Results.Ok(new { focused = SystemTools.FocusWindow(command.Hwnd) }));
        app.MapGet("/v1/cinema/guide", () => Results.Ok(CinemaMode.GuideInfo()));
        app.MapGet("/v1/cinema/status", () => Results.Ok(new
        {
            edgeHwAccelEnabled = CinemaMode.IsEdgeHardwareAccelerationEnabled(),
            drmBlockingActive = host.DrmBlockingActive,
            edgeInstalled = CinemaMode.FindEdgeExecutable() != null,
            otherBrowsers = CinemaMode.GetOtherBrowsersStatus()
        }));
        app.MapPost("/v1/cinema/edge-hw-accel", (EdgeHwAccelCommand command) => Results.Ok(CinemaMode.SetEdgeHardwareAcceleration(command.Enabled, command.Restart)));
        app.MapPost("/v1/cinema/browser-hw-accel", (BrowserHwAccelCommand command) =>
            command.BrowserId.Equals("all-other", StringComparison.OrdinalIgnoreCase)
                ? Results.Ok(CinemaMode.SetAllOtherBrowsersHardwareAcceleration(command.Enabled, command.Restart))
                : Results.Ok(CinemaMode.SetBrowserHardwareAcceleration(command.BrowserId, command.Enabled, command.Restart)));
        app.MapPost("/v1/cinema/launch", (CinemaLaunchCommand command) => {
            var target = !string.IsNullOrEmpty(command.Url) ? command.Url : command.Service;
            var proc = CinemaMode.Launch(target);
            return Results.Ok(new { launched = proc != null, target = CinemaMode.ResolveUrl(target) });
        });
        app.Map("/v1/mic/stream", async (HttpContext context) =>
        {
            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = 400;
                return;
            }
            using var ws = await context.WebSockets.AcceptWebSocketAsync();
            using var writer = new AudioControl.VirtualCableWriter();
            var buffer = new byte[8192];
            try
            {
                while (ws.State == System.Net.WebSockets.WebSocketState.Open)
                {
                    var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), context.RequestAborted);
                    if (result.MessageType == System.Net.WebSockets.WebSocketMessageType.Close)
                    {
                        await ws.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "Closing", CancellationToken.None);
                        break;
                    }
                    if (result.Count > 0 && result.MessageType == System.Net.WebSockets.WebSocketMessageType.Binary)
                    {
                        writer.Write(buffer, 0, result.Count);
                    }
                }
            }
            catch (Exception) { }
        });
        app.MapPost("/v1/session", (HttpContext context,SessionCommand command) => { host.Session(context.Connection.ClientCertificate!,command.Active,command.PreventSleep); return Results.Ok(new { sleepPrevented = host.Power.Active }); });
        app.MapPost("/v1/forget", async (HttpContext context) =>
        {
            await host.Forget(context.Connection.ClientCertificate!);
            return Results.Ok(new { forgotten = true });
        });
        await app.StartAsync();
    }
    public async ValueTask DisposeAsync() { if (app != null) { await app.StopAsync(); await app.DisposeAsync(); app = null; } }
    public sealed record MonitorCommand(string Id);
    public sealed record LiveMonitorCommand(Guid Ticket);
    public sealed record MediaCommand(string Action);
    public sealed record AudioRoutingCommand(string Mode);
    public sealed record CinemaLaunchCommand(string? Service, string? Url);
    public sealed record EdgeHwAccelCommand(bool Enabled, bool Restart = true);
    public sealed record BrowserHwAccelCommand(string BrowserId, bool Enabled, bool Restart = true);
    public sealed record PowerCommand(string Action);
    public sealed record ClipboardCommand(string? Text);
    public sealed record WindowFocusCommand(long Hwnd);
    public sealed record SessionCommand(bool Active, bool PreventSleep);
}
