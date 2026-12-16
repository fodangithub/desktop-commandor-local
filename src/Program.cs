using System.IO.Pipes;
using System.Net;
using DesktopCommanderLocal;
using ModelContextProtocol.AspNetCore;

try
{
    const string usage = """
        DesktopCommanderLocal [init | serve | stop | token show | token rotate] [--port 9999] [--data PATH | --service]
        DesktopCommanderLocal hosts list [--data PATH | --service]
        DesktopCommanderLocal hosts add|remove|set HOST [HOST ...] [--data PATH | --service]
        DesktopCommanderLocal hosts clear [--data PATH | --service]

        Use exact HTTPS proxy DNS names, without schemes, paths, ports or wildcards.
        Changes apply on the next request. Loopback remains available and all clients need the bearer token.
        """;
    var (settings, command) = LocalSettings.Parse(args);
    var pipeName = $"DesktopCommanderLocal.{settings.Port}.stop";
    switch (command)
    {
        case ["--help" or "-h" or "help"]:
        case ["hosts", "--help" or "-h" or "help"]:
            Console.WriteLine(usage);
            return 0;
        case ["hosts"]:
        case ["hosts", "list"]:
            foreach (string host in HostAllowlist.Parse(settings.Hosts.ReadText()))
                Console.WriteLine(host);
            return 0;
        case ["hosts", var operation, .. var names] when
            (operation is "add" or "remove" or "set" && names.Length > 0) ||
            (operation == "clear" && names.Length == 0):
            var updated = settings.Hosts.Edit(operation, names);
            Console.WriteLine($"Saved {updated.Length} HTTPS host(s). Changes apply on the next request.");
            return 0;
        case ["init"]:
            settings.Initialize();
            Console.WriteLine($"Configuration: {settings.WorkspaceFile}");
            return 0;
        case ["token", "show"]:
            Console.WriteLine(settings.ReadToken());
            return 0;
        case ["token", "rotate"]:
            settings.WriteToken(overwrite: true);
            Console.WriteLine("Token rotated. Copy the new token to your client.");
            return 0;
        case ["stop"] when !settings.Service:
            await using (var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous))
            {
                await pipe.ConnectAsync(2000);
            }
            return 0;
        case ["serve"]:
            break;
        default:
            Console.Error.WriteLine(usage);
            return 2;
    }

    _ = settings.ReadToken(); // Fail closed if not initialized or running as the wrong user.
    var workspaces = WorkspaceCatalog.Load(settings);
    var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
    {
        Args = [],
        ContentRootPath = AppContext.BaseDirectory,
        EnvironmentName = Environments.Production
    });
    // Environment settings and local appsettings must never add a network listener.
    builder.Configuration.Sources.Clear();
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.AddServerHeader = false;
        options.Limits.MaxRequestBodySize = 2 * 1024 * 1024;
        options.Limits.MaxConcurrentConnections = 64;
        options.Listen(IPAddress.Loopback, settings.Port);
    });
    if (settings.Service)
        builder.Services.AddWindowsService(o => o.ServiceName = LocalSettings.ServiceName);

    builder.Logging.ClearProviders();
    builder.Logging.AddSimpleConsole();
    builder.Logging.SetMinimumLevel(LogLevel.Warning);
    // Expected tool rejections must not log remote arguments or exception traces.
    builder.Logging.AddFilter("ModelContextProtocol", LogLevel.Critical);
    builder.Services.AddSingleton(workspaces);
    builder.Services.AddSingleton<WorkspaceFiles>();
    builder.Services.AddSingleton<JobManager>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<JobManager>());
    builder.Services.AddMcpServer()
        .WithHttpTransport(o => o.SessionMode = HttpServerSessionMode.Stateless)
        .WithRequestFilters(filters => filters.AddCallToolFilter(next => async (request, token) =>
        {
            if (request.Params is { Name: "start_command", Arguments: { } arguments } &&
                arguments.Keys.Any(key => key is not ("workspace" or "command")))
            {
                return new ModelContextProtocol.Protocol.CallToolResult
                {
                    IsError = true,
                    Content = [new ModelContextProtocol.Protocol.TextContentBlock { Text = "Only workspace and command are accepted." }]
                };
            }
            return await next(request, token);
        }))
        .WithTools<FileTools>()
        .WithTools<CommandTools>();

    await using var app = builder.Build();
    var endpointPolicy = new EndpointPolicy(settings);
    app.Use(async (context, next) =>
    {
        var request = context.Request;
        var response = context.Response;
        response.Headers.CacheControl = "no-store";
        if (endpointPolicy.RejectReason(request.Host.Value, request.Headers.Origin) is { } reason)
        {
            response.StatusCode = StatusCodes.Status403Forbidden;
            await response.WriteAsync(reason);
            return;
        }
        if (!settings.Accepts(request.Headers.Authorization))
        {
            response.StatusCode = StatusCodes.Status401Unauthorized;
            response.Headers.WWWAuthenticate = "Bearer realm=\"DesktopCommanderLocal\"";
            return;
        }
        if (request.Path != "/mcp" || request.QueryString.HasValue)
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        await next(context);
    });
    app.MapMcp("/mcp");

    await app.StartAsync();
    Console.WriteLine($"Listening on http://127.0.0.1:{settings.Port}/mcp with {workspaces.Items.Count} approved workspace(s).");
    if (!settings.Service)
    {
        // A same-user local control pipe lets a hidden console shut down cleanly.
        await using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.In, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.WaitForConnectionAsync(app.Lifetime.ApplicationStopping);
            app.Lifetime.StopApplication();
        }
        catch (OperationCanceledException) when (app.Lifetime.ApplicationStopping.IsCancellationRequested) { }
    }
    await app.WaitForShutdownAsync();
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"DesktopCommanderLocal: {ex.Message}");
    return 1;
}
