using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.App.Web.Workflows;

namespace StoryForge.App.Web;

/// <summary>Where the local review UI listens and which projects it reads.</summary>
public sealed record WebCommandOptions
{
    public string ProjectsDirectory { get; init; } = ProjectStoreOptions.DefaultDirectory;

    /// <summary>Workflow package directory; relative paths resolve from the process directory.</summary>
    public string WorkflowsDirectory { get; init; } = "workflows";

    /// <summary>Loopback interface only; the UI has no authentication.</summary>
    public string Host { get; init; } = "127.0.0.1";

    /// <summary>Port to bind; zero asks the operating system for a free port.</summary>
    public int Port { get; init; } = 5180;

    /// <summary>Parses <c>web [--projects &lt;dir&gt;] [--workflows &lt;dir&gt;] [--host &lt;loopback&gt;] [--port &lt;n&gt;]</c>.</summary>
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
                case "--projects":
                    options = options with
                    {
                        ProjectsDirectory = RequireValue(argument, value),
                    };
                    index++;
                    break;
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

    internal WebServerHandle(WebApplication app, Uri baseAddress)
    {
        _app = app;
        BaseAddress = baseAddress;
    }

    public Uri BaseAddress { get; }

    public HttpClient CreateClient() => new() { BaseAddress = BaseAddress };

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync().ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>
/// Serves a local review page, the workflow API and their JSON endpoints. The
/// UI reads the same project database, artifact graph, draft records, QA
/// reports and job records as the CLI; it never calls an inference provider.
/// </summary>
public sealed class WebCommand
{
    private readonly SqliteProjectStore _projects;
    private readonly TimeProvider _clock;
    private readonly IWebArtifactContent _content;

    public WebCommand(
        SqliteProjectStore projects,
        TimeProvider clock,
        IWebArtifactContent? content = null)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(clock);

        _projects = projects;
        _clock = clock;
        _content = content ?? new ProjectArtifactContentView(clock);
    }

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
        await output
            .WriteLineAsync(
                $"web: {server.BaseAddress} (projects: {_projects.Directory}, "
                + $"workflows: {options.WorkflowsDirectory})")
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
    /// Starts a server. Tests pass port zero and a fixture content reader; the
    /// returned handle exposes the actual loopback address.
    /// </summary>
    public async Task<WebServerHandle> StartAsync(
        WebCommandOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!IsLoopback(options.Host))
        {
            throw new ArgumentException(
                "The review UI has no authentication and must bind to a loopback host.",
                nameof(options));
        }

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            ApplicationName = typeof(WebCommand).Assembly.GetName().Name,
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
                        "The request Host is not this review server.")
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

        WebEndpoints.Map(app, _projects, _clock, _content);
        WorkflowApiEndpoints.Map(app, new WorkflowApiService(options.WorkflowsDirectory));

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
            throw new InvalidOperationException("The review UI did not report a listening address.");
        }

        return new WebServerHandle(app, new Uri(address));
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
