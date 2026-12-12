using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StoryForge.App.Web.Workflows;
using StoryForge.App.Workflows;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Workflows;

namespace StoryForge.App.Web;

/// <summary>Where the local workflow API listens and which packages it reads.</summary>
public sealed record WebCommandOptions
{
    /// <summary>Workflow package directory; relative paths resolve from the process directory.</summary>
    public string WorkflowsDirectory { get; init; } = "workflows";

    /// <summary>Loopback interface only; the API has no authentication.</summary>
    public string Host { get; init; } = "127.0.0.1";

    /// <summary>Port to bind; zero asks the operating system for a free port.</summary>
    public int Port { get; init; } = 5180;

    /// <summary>Directory that holds the run database.</summary>
    public string DataDirectory { get; init; } = "data";

    /// <summary>
    /// Directory that holds the built UI. The host serves it at the root when
    /// it contains <c>index.html</c>; otherwise it serves the API only.
    /// </summary>
    public string UiDirectory { get; init; } = "ui/dist";

    /// <summary>Base address of the Python workflow runtime.</summary>
    public Uri InferenceBaseAddress { get; init; } = new("http://127.0.0.1:8080");

    /// <summary>Bearer token for the runtime, when the service requires one.</summary>
    public string? BearerToken { get; init; }

    /// <summary>Upper bound for one step execution.</summary>
    public TimeSpan InferenceTimeout { get; init; } = TimeSpan.FromMinutes(20);

    /// <summary>
    /// Parses <c>web [--workflows &lt;dir&gt;] [--data &lt;dir&gt;] [--ui &lt;dir&gt;]
    /// [--host &lt;loopback&gt;] [--port &lt;n&gt;]</c>.
    /// </summary>
    public static WebCommandOptions Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var options = new WebCommandOptions();
        for (var index = 0; index < args.Count; index++)
        {
            var argument = args[index];
            var value = index + 1 < args.Count ? args[index + 1] : null;
            switch (argument)
            {
                case "--workflows":
                    options = options with
                    {
                        WorkflowsDirectory = RequireValue(argument, value),
                    };
                    index++;
                    break;
                case "--host":
                    options = options with { Host = RequireValue(argument, value) };
                    index++;
                    break;
                case "--port":
                    if (!NumericArguments.TryParseInteger(
                            RequireValue(argument, value), out var port)
                        || port is < 0 or > 65535)
                    {
                        throw new ArgumentException("--port must be between 0 and 65535.");
                    }

                    options = options with { Port = port };
                    index++;
                    break;
                case "--data":
                    options = options with
                    {
                        DataDirectory = RequireValue(argument, value),
                    };
                    index++;
                    break;
                case "--ui":
                    options = options with
                    {
                        UiDirectory = RequireValue(argument, value),
                    };
                    index++;
                    break;
                default:
                    throw new ArgumentException($"Unknown web option '{argument}'.");
            }
        }

        return options;
    }

    private static string RequireValue(string argument, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{argument} requires a value.");
        }

        return value;
    }
}

/// <summary>A running loopback server; dispose to stop it.</summary>
public sealed class WebServerHandle : IAsyncDisposable
{
    private readonly WebApplication _app;

    internal WebServerHandle(WebApplication app, Uri baseAddress, string? uiRoot)
    {
        _app = app;
        BaseAddress = baseAddress;
        UiRoot = uiRoot;
    }

    public Uri BaseAddress { get; }

    /// <summary>Absolute UI directory served at the root, or null when no build is present.</summary>
    public string? UiRoot { get; }

    public HttpClient CreateClient() => new() { BaseAddress = BaseAddress };

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync().ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>
/// Serves the workflow API on a loopback address. It reads workflow packages
/// and never calls an inference provider.
/// </summary>
public sealed class WebCommand
{
    /// <summary>Starts the server and blocks until cancellation or shutdown.</summary>
    public async Task<int> RunAsync(
        WebCommandOptions options,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);

        await using var server = await StartAsync(options, cancellationToken)
            .ConfigureAwait(false);
        var uiStatus = UiHosting.Describe(server.UiRoot, options.UiDirectory);
        await output
            .WriteLineAsync(
                $"web: {server.BaseAddress} (workflows: {options.WorkflowsDirectory}, "
                + $"data: {options.DataDirectory}, ui: {uiStatus})")
            .ConfigureAwait(false);
        await output.WriteLineAsync("Press Ctrl+C to stop.").ConfigureAwait(false);

        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown from Ctrl+C.
        }

        return 0;
    }

    /// <summary>
    /// Starts a server. Tests pass port zero; the returned handle exposes the
    /// actual loopback address.
    /// </summary>
    public async Task<WebServerHandle> StartAsync(
        WebCommandOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!IsLoopback(options.Host))
        {
            throw new ArgumentException(
                "The workflow API has no authentication and must bind to a loopback host.",
                nameof(options));
        }

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            ApplicationName = typeof(WebCommand).Assembly.GetName().Name,
            // The working directory is not a trusted content root: a package
            // directory can contain its own appsettings.json.
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://{FormatHost(options.Host)}:{options.Port}");

        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            var localPort = context.Connection.LocalPort;
            if (!WebRequestGuard.IsAllowedHost(context.Request.Host.Value, localPort))
            {
                await RejectAsync(
                        context,
                        "The request Host is not this workflow server.")
                    .ConfigureAwait(false);
                return;
            }

            if (WebRequestGuard.IsUnsafeMethod(context.Request.Method)
                && !WebRequestGuard.IsSameOrigin(
                    context.Request.Headers.Origin, localPort))
            {
                await RejectAsync(
                        context,
                        "Cross-origin changes are not allowed.")
                    .ConfigureAwait(false);
                return;
            }

            await next(context).ConfigureAwait(false);
        });

        var uiRoot = UiHosting.Resolve(options.UiDirectory);
        UiHosting.Map(app, uiRoot);

        var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
        var store = new WorkflowRunStore(Path.Combine(options.DataDirectory, "runs.db"));
        var runtime = new WorkflowStepRuntimeClient(
            options.InferenceBaseAddress,
            options.BearerToken,
            options.InferenceTimeout);
        var runs = new WorkflowRunService(store, loader, runtime);
        app.Lifetime.ApplicationStopped.Register(runtime.Dispose);

        WorkflowApiEndpoints.Map(app, new WorkflowApiService(options.WorkflowsDirectory, loader));
        WorkflowRunEndpoints.Map(
            app,
            new WorkflowRunApi(runs, loader),
            options.WorkflowsDirectory);
        _ = Task.Run(async () =>
        {
            try
            {
                await runs.ResumeAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // A resumed run records its own failure in the store.
            }
        });

        await app.StartAsync(cancellationToken).ConfigureAwait(false);
        var addresses = app.Services
            .GetRequiredService<IServer>()
            .Features
            .Get<IServerAddressesFeature>()
            ?.Addresses;
        var address = addresses?.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(address))
        {
            await app.DisposeAsync().ConfigureAwait(false);
            throw new InvalidOperationException("The workflow API did not report a listening address.");
        }

        return new WebServerHandle(app, new Uri(address), uiRoot);
    }

    private static async Task RejectAsync(HttpContext context, string error)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response
            .WriteAsJsonAsync(new { error })
            .ConfigureAwait(false);
    }

    public static bool IsLoopback(string? host) => WebRequestGuard.IsLoopbackHost(host);

    private static string FormatHost(string host) =>
        host.Contains(':', StringComparison.Ordinal) ? $"[{host.Trim('[', ']')}]" : host;
}
