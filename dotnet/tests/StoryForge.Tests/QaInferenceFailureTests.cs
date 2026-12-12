using System.Net;
using System.Net.Sockets;
using System.Text;
using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

[CollectionDefinition("Inference environment", DisableParallelization = true)]
public sealed class InferenceEnvironmentCollection
{
}

[Collection("Inference environment")]
public sealed class QaInferenceFailureTests
{
    private const string FailureEnvelope =
        """
        {"error":{"code":"provider_error","message":"The inference provider failed","retryable":false,"details":{}},"contract_version":"1.0.0"}
        """;

    [Fact]
    public async Task Qa_judge_maps_an_inference_failure_to_exit_four()
    {
        var root = Path.Combine(
            Path.GetTempPath(), $"storyforge-qa-failure-{Guid.NewGuid():N}");
        var (listener, port) = StartListener();
        var server = RespondWithInferenceErrorAsync(listener);
        var previousAddress = Environment.GetEnvironmentVariable(
            "STORYFORGE__INFERENCE__BASEADDRESS");

        try
        {
            Environment.SetEnvironmentVariable(
                "STORYFORGE__INFERENCE__BASEADDRESS",
                $"http://127.0.0.1:{port}");
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var brief = SampleData.BriefWithoutLength();
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var saved = await store.SaveAsync(
                brief, draft, lint, EpisodePromptBuilder.Version);
            var output = new StringWriter();
            var error = new StringWriter();

            var code = await Application.RunAsync(
                    new[] { "qa", "judge", "--id", saved.Record.Id, "--drafts", root },
                    output,
                    error)
                .WaitAsync(TimeSpan.FromSeconds(10));

            await server.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(4, code);
            Assert.Contains("Inference failed:", error.ToString(), StringComparison.Ordinal);
            Assert.Contains("provider_error", error.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            listener.Close();
            Environment.SetEnvironmentVariable(
                "STORYFORGE__INFERENCE__BASEADDRESS", previousAddress);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static (HttpListener Listener, int Port) StartListener()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            try
            {
                listener.Start();
                return (listener, port);
            }
            catch (HttpListenerException)
            {
                listener.Close();
            }
        }

        throw new InvalidOperationException("Could not bind a loopback HTTP listener.");
    }

    private static async Task RespondWithInferenceErrorAsync(HttpListener listener)
    {
        var context = await listener.GetContextAsync();
        var body = Encoding.UTF8.GetBytes(FailureEnvelope);
        context.Response.StatusCode = 500;
        context.Response.ContentType = "application/json";
        context.Response.ContentLength64 = body.Length;
        await context.Response.OutputStream.WriteAsync(body);
        context.Response.Close();
    }
}
