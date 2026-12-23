using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using StoryForge.App;
using StoryForge.App.UpdateCheck;
using StoryForge.App.Web;

namespace StoryForge.Tests;

/// <summary>Verified update checks reject tampered metadata and fail safely offline.</summary>
public sealed class UpdateCheckTests
{
    private const string MetadataUrl = "https://updates.example.test/releases.json";

    [Fact]
    public async Task Valid_signed_metadata_reports_update_available_and_verifies_artifact()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = key.ExportSubjectPublicKeyInfoPem();
        using var data = new TempDirectory();
        var artifact = Path.Combine(data.Path, "storyforge-2.0.0-win-x64.zip");
        await File.WriteAllBytesAsync(artifact, Encoding.UTF8.GetBytes("artifact bytes"));
        await using var artifactStream = File.OpenRead(artifact);
        var digest = Convert.ToHexString(await SHA256.HashDataAsync(artifactStream))
            .ToLowerInvariant();
        var json = Metadata(
            version: "2.0.0",
            channel: "stable",
            artifacts:
            [
                new UpdateArtifact("win-x64", Path.GetFileName(artifact), digest),
            ]);
        var bytes = Encoding.UTF8.GetBytes(json);
        using var client = ClientFor(bytes, Sign(key, bytes));

        using var service = new UpdateCheckService(
            Options(publicPem),
            client,
            currentVersion: "1.0.0");
        var result = await service.CheckAsync(artifact);

        Assert.Equal("1.0.0", result.CurrentVersion);
        Assert.Equal("2.0.0", result.LatestVersion);
        Assert.Equal("stable", result.Channel);
        Assert.True(result.UpdateAvailable);
        Assert.True(result.MetadataVerified);
        Assert.True(result.ArtifactVerified);
        Assert.Equal(digest, result.ArtifactSha256);
        Assert.NotNull(result.PublishedAt);
    }

    [Fact]
    public async Task Up_to_date_metadata_reports_no_update_available()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = key.ExportSubjectPublicKeyInfoPem();
        var bytes = Encoding.UTF8.GetBytes(Metadata("1.0.0", "stable", []));
        using var client = ClientFor(bytes, Sign(key, bytes));
        using var service = new UpdateCheckService(
            Options(publicPem),
            client,
            currentVersion: "1.0.0");

        var result = await service.CheckAsync();

        Assert.False(result.UpdateAvailable);
        Assert.True(result.MetadataVerified);
        Assert.False(result.ArtifactVerified);
    }

    [Fact]
    public void Version_comparison_follows_semantic_ordering()
    {
        var ordered = new[]
        {
            "0.9.9",
            "1.0.0-alpha",
            "1.0.0-alpha.1",
            "1.0.0-alpha.beta",
            "1.0.0-beta",
            "1.0.0-beta.2",
            "1.0.0-beta.11",
            "1.0.0-rc.1",
            "1.0.0",
            "1.0.1",
            "1.1.0",
            "2.0.0",
        };
        for (var index = 1; index < ordered.Length; index++)
        {
            Assert.True(UpdateVersion.TryParse(ordered[index - 1], out var left));
            Assert.True(UpdateVersion.TryParse(ordered[index], out var right));
            Assert.True(left.CompareTo(right) < 0, $"{ordered[index - 1]} < {ordered[index]}");
            Assert.True(right.CompareTo(left) > 0, $"{ordered[index]} > {ordered[index - 1]}");
        }

        Assert.True(UpdateVersion.TryParse("1.2.3+build.7", out var withBuild));
        Assert.True(UpdateVersion.TryParse("1.2.3", out var plain));
        Assert.Equal(0, withBuild.CompareTo(plain));
        Assert.True(UpdateVersion.TryParse("v1.2.3", out var prefixed));
        Assert.Equal(0, prefixed.CompareTo(plain));
        Assert.True(UpdateVersion.TryParse("1.2.3.0", out var fourPart));
        Assert.Equal(0, fourPart.CompareTo(plain));
        foreach (var invalid in new[] { "", " ", "1.x", "1.2.3-", "1.2.3+", "1..2", "one" })
        {
            Assert.False(UpdateVersion.TryParse(invalid, out _), invalid);
        }
    }

    [Fact]
    public async Task Tampered_or_wrong_key_metadata_is_rejected()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = key.ExportSubjectPublicKeyInfoPem();
        var original = Encoding.UTF8.GetBytes(Metadata("2.0.0", "stable", []));
        var tampered = Encoding.UTF8.GetBytes(Metadata("2.0.1", "stable", []));

        using (var client = ClientFor(tampered, Sign(key, original)))
        using (var service = new UpdateCheckService(Options(publicPem), client, "1.0.0"))
        {
            var failed = await Assert.ThrowsAsync<UpdateCheckException>(
                () => service.CheckAsync());
            Assert.Contains("signature", failed.Message, StringComparison.OrdinalIgnoreCase);
        }

        using (var client = ClientFor(original, Sign(otherKey, original)))
        using (var service = new UpdateCheckService(Options(publicPem), client, "1.0.0"))
        {
            var failed = await Assert.ThrowsAsync<UpdateCheckException>(
                () => service.CheckAsync());
            Assert.Contains("signature", failed.Message, StringComparison.OrdinalIgnoreCase);
        }

        using (var client = ClientFor(original, "not-base64"))
        using (var service = new UpdateCheckService(Options(publicPem), client, "1.0.0"))
        {
            var failed = await Assert.ThrowsAsync<UpdateCheckException>(
                () => service.CheckAsync());
            Assert.Contains("signature", failed.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Channel_mismatch_and_malformed_metadata_are_rejected()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = key.ExportSubjectPublicKeyInfoPem();
        var beta = Encoding.UTF8.GetBytes(Metadata("2.0.0", "beta", []));
        using (var client = ClientFor(beta, Sign(key, beta)))
        using (var service = new UpdateCheckService(Options(publicPem), client, "1.0.0"))
        {
            var failed = await Assert.ThrowsAsync<UpdateCheckException>(
                () => service.CheckAsync());
            Assert.Contains("channel", failed.Message, StringComparison.OrdinalIgnoreCase);
        }

        var incomplete = Encoding.UTF8.GetBytes("""{"channel":"stable","artifacts":[]}""");
        using (var client = ClientFor(incomplete, Sign(key, incomplete)))
        using (var service = new UpdateCheckService(Options(publicPem), client, "1.0.0"))
        {
            var failed = await Assert.ThrowsAsync<UpdateCheckException>(
                () => service.CheckAsync());
            Assert.Contains("incomplete", failed.Message, StringComparison.OrdinalIgnoreCase);
        }

        var malformed = Encoding.UTF8.GetBytes(
            """{"version":"2.0.0","channel":"stable","artifacts":[{"name":"a","sha256":"bad"}]}""");
        using (var client = ClientFor(malformed, Sign(key, malformed)))
        using (var service = new UpdateCheckService(Options(publicPem), client, "1.0.0"))
        {
            var failed = await Assert.ThrowsAsync<UpdateCheckException>(
                () => service.CheckAsync());
            Assert.Contains("artifact", failed.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Artifact_hash_mismatch_missing_file_and_empty_artifacts_are_rejected()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = key.ExportSubjectPublicKeyInfoPem();
        using var data = new TempDirectory();
        var artifact = Path.Combine(data.Path, "storyforge-2.0.0-linux-x64.tar.gz");
        await File.WriteAllTextAsync(artifact, "one");
        var otherDigest = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes("different")))
            .ToLowerInvariant();
        var mismatch = Encoding.UTF8.GetBytes(
            Metadata(
                "2.0.0",
                "stable",
                [new UpdateArtifact("linux-x64", "storyforge-2.0.0-linux-x64.tar.gz", otherDigest)]));
        using (var client = ClientFor(mismatch, Sign(key, mismatch)))
        using (var service = new UpdateCheckService(Options(publicPem), client, "1.0.0"))
        {
            var failed = await Assert.ThrowsAsync<UpdateCheckException>(
                () => service.CheckAsync(artifact));
            Assert.Contains("hash", failed.Message, StringComparison.OrdinalIgnoreCase);
        }

        var empty = Encoding.UTF8.GetBytes(Metadata("2.0.0", "stable", []));
        using (var client = ClientFor(empty, Sign(key, empty)))
        using (var service = new UpdateCheckService(Options(publicPem), client, "1.0.0"))
        {
            var failed = await Assert.ThrowsAsync<UpdateCheckException>(
                () => service.CheckAsync(artifact));
            Assert.Contains("no artifacts", failed.Message, StringComparison.OrdinalIgnoreCase);
            var missing = await Assert.ThrowsAsync<UpdateCheckException>(
                () => service.CheckAsync(Path.Combine(data.Path, "missing.zip")));
            Assert.Contains("not found", missing.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Offline_timeout_and_configuration_errors_are_safe()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = key.ExportSubjectPublicKeyInfoPem();
        using (var client = new HttpClient(new StubHandler((_, _) =>
                   throw new HttpRequestException("network down"))))
        using (var service = new UpdateCheckService(Options(publicPem), client, "1.0.0"))
        {
            var failed = await Assert.ThrowsAsync<UpdateCheckException>(
                () => service.CheckAsync());
            Assert.Contains("could not be retrieved", failed.Message, StringComparison.OrdinalIgnoreCase);
        }

        using (var client = new HttpClient(new StubHandler(async (_, token) =>
               {
                   await Task.Delay(Timeout.Infinite, token);
                   return new HttpResponseMessage(HttpStatusCode.OK);
               })))
        using (var service = new UpdateCheckService(
                   Options(publicPem) with { TimeoutSeconds = 1 },
                   client,
                   "1.0.0"))
        {
            var failed = await Assert.ThrowsAsync<UpdateCheckException>(
                () => service.CheckAsync());
            Assert.Contains("timeout", failed.Message, StringComparison.OrdinalIgnoreCase);
        }

        using (var client = new HttpClient(new StubHandler((_, _) =>
                   throw new HttpRequestException("must not be called"))))
        {
            var plain = new UpdateCheckOptions
            {
                MetadataUrl = "http://updates.example.test/releases.json",
                PublicKey = publicPem,
            };
            using var service = new UpdateCheckService(plain, client, "1.0.0");
            var failed = await Assert.ThrowsAsync<UpdateCheckException>(
                () => service.CheckAsync());
            Assert.Contains("HTTPS", failed.Message, StringComparison.OrdinalIgnoreCase);

            var credentials = new UpdateCheckOptions
            {
                MetadataUrl = "https://user:super-secret@updates.example.test/releases.json",
                PublicKey = publicPem,
            };
            using var credentialed = new UpdateCheckService(credentials, client, "1.0.0");
            var credentialError = await Assert.ThrowsAsync<UpdateCheckException>(
                () => credentialed.CheckAsync());
            Assert.Contains("credentials", credentialError.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("super-secret", credentialError.Message, StringComparison.Ordinal);

            var missingKey = new UpdateCheckOptions { MetadataUrl = MetadataUrl };
            using var keyless = new UpdateCheckService(missingKey, client, "1.0.0");
            var keyError = await Assert.ThrowsAsync<UpdateCheckException>(
                () => keyless.CheckAsync());
            Assert.Contains("public key", keyError.Message, StringComparison.OrdinalIgnoreCase);

            var privateKey = key.ExportPkcs8PrivateKeyPem();
            var privateKeyOptions = new UpdateCheckOptions
            {
                MetadataUrl = MetadataUrl,
                PublicKey = privateKey,
            };
            using var privateKeyService = new UpdateCheckService(
                privateKeyOptions,
                client,
                "1.0.0");
            var privateError = await Assert.ThrowsAsync<UpdateCheckException>(
                () => privateKeyService.CheckAsync());
            Assert.Contains("private key", privateError.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("BEGIN PRIVATE KEY", privateError.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Update_command_prints_status_json_and_safe_errors()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = key.ExportSubjectPublicKeyInfoPem();
        var bytes = Encoding.UTF8.GetBytes(Metadata("2.0.0", "stable", []));
        var options = Options(publicPem);

        using (var client = ClientFor(bytes, Sign(key, bytes)))
        {
            var output = new StringWriter();
            var error = new StringWriter();
            var code = await UpdateCommand.ExecuteAsync(
                options,
                UpdateCommandOptions.Parse(["check", "--json"]),
                output,
                error,
                client,
                currentVersion: "1.0.0");
            Assert.Equal(0, code);
            Assert.Equal(string.Empty, error.ToString());
            using var document = JsonDocument.Parse(output.ToString());
            Assert.True(document.RootElement.GetProperty("updateAvailable").GetBoolean());
            Assert.True(document.RootElement.GetProperty("metadataVerified").GetBoolean());
            Assert.Equal("2.0.0", document.RootElement.GetProperty("latestVersion").GetString());

            var textOutput = new StringWriter();
            var codeAgain = await UpdateCommand.ExecuteAsync(
                options,
                UpdateCommandOptions.Parse(["check"]),
                textOutput,
                new StringWriter(),
                client,
                currentVersion: "1.0.0");
            Assert.Equal(0, codeAgain);
            Assert.Contains("available 2.0.0", textOutput.ToString(), StringComparison.Ordinal);
        }

        using (var badClient = ClientFor(bytes, "invalid"))
        {
            var error = new StringWriter();
            var code = await UpdateCommand.ExecuteAsync(
                options,
                UpdateCommandOptions.Parse(["check"]),
                new StringWriter(),
                error,
                badClient,
                currentVersion: "1.0.0");
            Assert.Equal(3, code);
            Assert.Contains("signature", error.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(publicPem, error.ToString(), StringComparison.Ordinal);
        }

        var help = new StringWriter();
        Assert.Equal(
            0,
            await UpdateCommand.ExecuteAsync(
                options,
                UpdateCommandOptions.Parse(["--help"]),
                help,
                new StringWriter()));
        Assert.Contains("update check", help.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Throws<ArgumentException>(() => UpdateCommandOptions.Parse(["unknown"]));
        Assert.Throws<ArgumentException>(() => UpdateCommandOptions.Parse(["check", "--bogus"]));

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["StoryForge:Update:MetadataUrl"] = MetadataUrl,
                    ["StoryForge:Update:PublicKey"] = publicPem,
                    ["StoryForge:Update:Channel"] = "stable",
                    ["StoryForge:Update:TimeoutSeconds"] = "5",
                })
            .Build();
        using (var client = ClientFor(bytes, Sign(key, bytes)))
        {
            var output = new StringWriter();
            var code = await UpdateCommand.RunAsync(
                ["check"],
                output,
                new StringWriter(),
                configuration,
                client);
            Assert.Equal(0, code);
            Assert.Contains("available", output.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        var missingConfiguration = new ConfigurationBuilder().Build();
        var missingError = new StringWriter();
        Assert.Equal(
            3,
            await UpdateCommand.RunAsync(
                ["check"],
                new StringWriter(),
                missingError,
                missingConfiguration));
        Assert.Contains("not configured", missingError.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Documented_public_key_environment_variable_configures_update_check()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = key.ExportSubjectPublicKeyInfoPem();
        var bytes = Encoding.UTF8.GetBytes(Metadata("2.0.0", "stable", []));
        var metadataKey = "STORYFORGE__UPDATE__METADATAURL";
        var publicKeyVariable = "STORYFORGE__UPDATE__PUBLICKEY";
        var previousMetadata = Environment.GetEnvironmentVariable(metadataKey);
        var previousPublicKey = Environment.GetEnvironmentVariable(publicKeyVariable);
        try
        {
            Environment.SetEnvironmentVariable(metadataKey, MetadataUrl);
            Environment.SetEnvironmentVariable(publicKeyVariable, publicPem);
            var configuration = new ConfigurationBuilder()
                .AddEnvironmentVariables()
                .Build();
            using var client = ClientFor(bytes, Sign(key, bytes));
            var output = new StringWriter();
            var error = new StringWriter();
            var code = await UpdateCommand.RunAsync(
                ["check"],
                output,
                error,
                configuration,
                client);
            Assert.Equal(0, code);
            Assert.Contains("available", output.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("missing", error.ToString(), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Environment.SetEnvironmentVariable(metadataKey, previousMetadata);
            Environment.SetEnvironmentVariable(publicKeyVariable, previousPublicKey);
        }
    }

    [Fact]
    public async Task Host_startup_does_not_call_or_block_on_update_configuration()
    {
        using var data = new TempDirectory();
        var keys = new[]
        {
            "STORYFORGE__UPDATE__METADATAURL",
            "STORYFORGE__UPDATE__PUBLICKEYPATH",
            "STORYFORGE__UPDATE__CHANNEL",
        };
        var previous = keys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(
                "STORYFORGE__UPDATE__METADATAURL",
                "https://updates.invalid.example/releases.json");
            Environment.SetEnvironmentVariable(
                "STORYFORGE__UPDATE__PUBLICKEYPATH",
                Path.Combine(data.Path, "missing-public-key.pem"));
            Environment.SetEnvironmentVariable("STORYFORGE__UPDATE__CHANNEL", "stable");
            await using var host = await new WebCommand().StartAsync(new WebCommandOptions
            {
                Port = 0,
                WorkflowsDirectory = WorkflowsDirectory(),
                DataDirectory = data.Path,
                UiDirectory = Path.Combine(data.Path, "no-ui"),
            });
            using var client = host.CreateClient();
            var response = await client.GetAsync("/api/info");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        finally
        {
            foreach (var pair in previous)
            {
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            }
        }
    }

    private static UpdateCheckOptions Options(string publicPem) => new()
    {
        MetadataUrl = MetadataUrl,
        PublicKey = publicPem,
        Channel = "stable",
        TimeoutSeconds = 5,
    };

    private static string Metadata(
        string version,
        string channel,
        IReadOnlyList<UpdateArtifact> artifacts) =>
        JsonSerializer.Serialize(new
        {
            version,
            channel,
            publishedAt = "2026-12-23T00:00:00Z",
            artifacts = artifacts.Select(artifact => new
            {
                runtime = artifact.Runtime,
                name = artifact.Name,
                sha256 = artifact.Sha256,
            }),
        });

    private static string Sign(ECDsa key, byte[] data) =>
        Convert.ToBase64String(
            key.SignData(
                data,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence));

    private static HttpClient ClientFor(byte[] metadata, string signature) =>
        new(new StubHandler((request, _) =>
        {
            var uri = request.RequestUri?.AbsoluteUri ?? string.Empty;
            if (uri == MetadataUrl)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(metadata),
                });
            }

            if (uri == MetadataUrl + ".sig")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(signature, Encoding.ASCII, "text/plain"),
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }));

    private static string WorkflowsDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(
            directory?.FullName
                ?? throw new InvalidOperationException("The repository root was not found."),
            "workflows");
    }

    private sealed record UpdateArtifact(string Runtime, string Name, string Sha256);

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

        public StubHandler(
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => _responder(request, cancellationToken);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-update-check-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
