using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using InferencePlatform.Generated.Models;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;
using StoryForge.App.Web.Connections;
using StoryForge.App.Web.Settings;
using StoryForge.Conductor.Projects;

namespace StoryForge.Tests;

/// <summary>Connection metadata, vault credential proxy and project grant boundaries.</summary>
public sealed class ConnectionApiTests
{
    [Fact]
    public async Task Host_maps_installation_defaults_additively_and_creates_vault_only_connections()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime();
        try
        {
            await using var server = await StartAsync(data, runtime);
            using var client = server.CreateClient();

            var listed = await client.GetStringAsync("/api/connections");
            using (var document = JsonDocument.Parse(listed))
            {
                var connections = document.RootElement
                    .GetProperty("connections")
                    .EnumerateArray()
                    .ToArray();
                var openai = connections.Single(entry =>
                    entry.GetProperty("connectionId").GetString() == "default-inference-openai");
                Assert.Equal(JsonValueKind.Null, openai.GetProperty("ownerUserId").ValueKind);
                Assert.Equal("inference:openai", openai.GetProperty("serviceKind").GetString());
                Assert.True(openai.GetProperty("secretSet").GetBoolean());
                Assert.DoesNotContain("default-inference-ollama", listed, StringComparison.Ordinal);

                var deepgram = connections.Single(entry =>
                    entry.GetProperty("connectionId").GetString() == "default-media-deepgram-aura-2");
                Assert.Equal(JsonValueKind.Null, deepgram.GetProperty("ownerUserId").ValueKind);
                Assert.Equal("media:deepgram-aura-2", deepgram.GetProperty("serviceKind").GetString());
                Assert.False(deepgram.GetProperty("secretSet").GetBoolean());
                Assert.DoesNotContain("sk-runtime-secret", listed, StringComparison.Ordinal);
            }

            using var secretResponse = await client.PostAsJsonAsync(
                "/api/connections",
                new
                {
                    serviceKind = "inference:openai",
                    label = "Work account",
                    accountLabel = "acme",
                    publicConfig = new { organization = "acme", service_tier = "flex" },
                });
            Assert.Equal(HttpStatusCode.Created, secretResponse.StatusCode);
            var createdBody = await secretResponse.Content.ReadAsStringAsync();
            using var created = JsonDocument.Parse(createdBody);
            var connectionId = created.RootElement.GetProperty("connectionId").GetString()!;
            Assert.StartsWith("conn-", connectionId, StringComparison.Ordinal);
            Assert.Equal("user_local_owner", created.RootElement.GetProperty("ownerUserId").GetString());
            Assert.Equal("inference:openai", created.RootElement.GetProperty("serviceKind").GetString());
            Assert.Equal("Work account", created.RootElement.GetProperty("label").GetString());
            Assert.Equal("acme", created.RootElement.GetProperty("accountLabel").GetString());
            Assert.False(created.RootElement.GetProperty("secretSet").GetBoolean());
            Assert.False(created.RootElement.TryGetProperty("secretRef", out _));
            using (var check = new SqliteConnection(
                       new SqliteConnectionStringBuilder
                       {
                           DataSource = Path.Combine(data, "app.db"),
                           Mode = SqliteOpenMode.ReadOnly,
                           Pooling = false,
                       }.ToString()))
            {
                check.Open();
                using var command = check.CreateCommand();
                command.CommandText =
                    "SELECT secret_ref, public_config_json FROM service_connections WHERE connection_id = $id";
                command.Parameters.AddWithValue("$id", connectionId);
                using var reader = command.ExecuteReader();
                Assert.True(reader.Read());
                Assert.Equal("connection-" + connectionId, reader.GetString(0));
                Assert.Contains("\"organization\":\"acme\"", reader.GetString(1), StringComparison.Ordinal);
                Assert.Contains("\"service_tier\":\"flex\"", reader.GetString(1), StringComparison.Ordinal);
                reader.Close();
                using var defaults = check.CreateCommand();
                defaults.CommandText =
                    "SELECT owner_user_id, secret_ref FROM service_connections WHERE connection_id = 'default-inference-openai'";
                using var defaultReader = defaults.ExecuteReader();
                Assert.True(defaultReader.Read());
                Assert.True(defaultReader.IsDBNull(0));
                Assert.Equal("openai", defaultReader.GetString(1));
            }

            using var secretField = await client.PostAsJsonAsync(
                "/api/connections",
                new
                {
                    serviceKind = "inference:openai",
                    label = "Bad",
                    apiKey = "sk-body-secret",
                });
            Assert.Equal(HttpStatusCode.BadRequest, secretField.StatusCode);
            Assert.DoesNotContain(
                "sk-body-secret",
                await secretField.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);

            foreach (var body in new object[]
                     {
                         new { serviceKind = "other:openai", label = "Bad" },
                         new { serviceKind = "inference:not-in-catalog", label = "Bad" },
                         new { serviceKind = "inference:openai", label = "" },
                         new
                         {
                             serviceKind = "inference:openai",
                             label = "Bad",
                             publicConfig = new { apiKey = "sk-config-secret" },
                         },
                         new
                         {
                             serviceKind = "inference:openai",
                             label = "Bad",
                             publicConfig = new { baseUrl = "http://127.0.0.1:9999" },
                         },
                         new
                         {
                             serviceKind = "inference:openai",
                             label = "Bad",
                             publicConfig = new { region = "eu" },
                         },
                         new
                         {
                             serviceKind = "inference:openai",
                             label = "Bad",
                             publicConfig = new { organization = 42 },
                         },
                         new
                         {
                             serviceKind = "inference:openai",
                             label = "Bad",
                             publicConfig = new { service_tier = "turbo" },
                         },
                     })
            {
                using var rejected = await client.PostAsJsonAsync("/api/connections", body);
                Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
                var text = await rejected.Content.ReadAsStringAsync();
                Assert.DoesNotContain("sk-config-secret", text, StringComparison.Ordinal);
            }

            using var second = await client.PostAsJsonAsync(
                "/api/connections",
                new { serviceKind = "inference:openai", label = "Second account" });
            Assert.Equal(HttpStatusCode.Created, second.StatusCode);
            using var secondDocument = JsonDocument.Parse(
                await second.Content.ReadAsStringAsync());
            var secondId = secondDocument.RootElement.GetProperty("connectionId").GetString();
            Assert.NotEqual(connectionId, secondId);

            using var updated = await client.PatchAsJsonAsync(
                $"/api/connections/{connectionId}",
                new { label = "Renamed", accountLabel = "new-account" });
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
            using var updatedDocument = JsonDocument.Parse(
                await updated.Content.ReadAsStringAsync());
            Assert.Equal("Renamed", updatedDocument.RootElement.GetProperty("label").GetString());
            Assert.Equal("new-account", updatedDocument.RootElement.GetProperty("accountLabel").GetString());

            using var badConfigPatch = await client.PatchAsJsonAsync(
                $"/api/connections/{connectionId}",
                new { publicConfig = new { endpoint = "https://example.invalid" } });
            Assert.Equal(HttpStatusCode.BadRequest, badConfigPatch.StatusCode);
            using var unknownConfigPatch = await client.PatchAsJsonAsync(
                $"/api/connections/{connectionId}",
                new { publicConfig = new { region = "eu" } });
            Assert.Equal(HttpStatusCode.BadRequest, unknownConfigPatch.StatusCode);

            using var secretPatch = await client.PatchAsJsonAsync(
                $"/api/connections/{connectionId}",
                new { apiKey = "sk-patch-secret" });
            Assert.Equal(HttpStatusCode.BadRequest, secretPatch.StatusCode);
            var patchText = await secretPatch.Content.ReadAsStringAsync();
            Assert.Contains("credential route", patchText, StringComparison.Ordinal);
            Assert.DoesNotContain("sk-patch-secret", patchText, StringComparison.Ordinal);

            using var defaultPatch = await client.PatchAsJsonAsync(
                "/api/connections/default-inference-openai",
                new { label = "Cannot change default" });
            Assert.Equal(HttpStatusCode.Conflict, defaultPatch.StatusCode);
            using var defaultDelete = await client.DeleteAsync(
                "/api/connections/default-inference-openai");
            Assert.Equal(HttpStatusCode.Conflict, defaultDelete.StatusCode);

            var secret = "sk-connection-secret-value";
            using var credential = await client.PutAsJsonAsync(
                $"/api/connections/{connectionId}/credential",
                new { apiKey = secret });
            Assert.Equal(HttpStatusCode.OK, credential.StatusCode);
            var credentialBody = await credential.Content.ReadAsStringAsync();
            Assert.DoesNotContain(secret, credentialBody, StringComparison.Ordinal);
            using var credentialDocument = JsonDocument.Parse(credentialBody);
            Assert.True(credentialDocument.RootElement.GetProperty("apiKeySet").GetBoolean());
            Assert.Equal(
                "managed",
                credentialDocument.RootElement.GetProperty("apiKeySource").GetString());
            Assert.Contains(
                runtime.Requests,
                request => request.Method == HttpMethod.Put
                    && request.Path == $"/v1/admin/connections/{connectionId}/credential"
                    && request.Body.Contains(secret, StringComparison.Ordinal));

            var secondSecret = "sk-second-connection-secret";
            using var secondCredential = await client.PutAsJsonAsync(
                $"/api/connections/{secondId}/credential",
                new { apiKey = secondSecret });
            Assert.Equal(HttpStatusCode.OK, secondCredential.StatusCode);
            Assert.DoesNotContain(
                secondSecret,
                await secondCredential.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);

            var afterSet = await client.GetStringAsync("/api/connections");
            Assert.DoesNotContain(secret, afterSet, StringComparison.Ordinal);
            Assert.DoesNotContain(secondSecret, afterSet, StringComparison.Ordinal);
            using var afterDocument = JsonDocument.Parse(afterSet);
            var items = afterDocument.RootElement
                .GetProperty("connections")
                .EnumerateArray()
                .ToDictionary(entry => entry.GetProperty("connectionId").GetString()!);
            Assert.True(items[connectionId].GetProperty("secretSet").GetBoolean());
            Assert.True(items[secondId!].GetProperty("secretSet").GetBoolean());

            Assert.DoesNotContain(
                secret,
                await ReadFileSharedAsync(Path.Combine(data, "app.db")),
                StringComparison.Ordinal);
            Assert.DoesNotContain(
                secondSecret,
                await ReadFileSharedAsync(Path.Combine(data, "app.db")),
                StringComparison.Ordinal);
            Assert.DoesNotContain(
                secret,
                await ReadFileSharedAsync(Path.Combine(data, "runs.db")),
                StringComparison.Ordinal);
            Assert.DoesNotContain(secret, ReadHostLogs(data), StringComparison.Ordinal);

            using var removed = await client.PutAsJsonAsync(
                $"/api/connections/{connectionId}/credential",
                new { apiKey = (string?)null });
            Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
            using var removedDocument = JsonDocument.Parse(
                await removed.Content.ReadAsStringAsync());
            Assert.False(removedDocument.RootElement.GetProperty("apiKeySet").GetBoolean());
            var afterRemove = await client.GetStringAsync("/api/connections");
            using var afterRemoveDocument = JsonDocument.Parse(afterRemove);
            var remaining = afterRemoveDocument.RootElement
                .GetProperty("connections")
                .EnumerateArray()
                .ToDictionary(entry => entry.GetProperty("connectionId").GetString()!);
            Assert.False(remaining[connectionId].GetProperty("secretSet").GetBoolean());
            Assert.True(remaining[secondId!].GetProperty("secretSet").GetBoolean());
            var audit = await AuditEventsAsync(
                client,
                "connection.created",
                "connection.updated",
                "connection.credential.updated");
            Assert.DoesNotContain(secret, audit, StringComparison.Ordinal);
            Assert.DoesNotContain(secondSecret, audit, StringComparison.Ordinal);
        }
        finally
        {
            runtime.Dispose();
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_project_grants_enforce_project_connection_and_operation_boundaries()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime();
        try
        {
            await using var server = await StartAsync(data, runtime);
            using var client = server.CreateClient();

            var projectA = await CreateProjectAsync(client, "Project A");
            var projectB = await CreateProjectAsync(client, "Project B");
            var connectionId = await CreateConnectionAsync(client, "inference:openai");

            using var noSecretGrant = await client.PutAsJsonAsync(
                $"/api/projects/{projectA}/connections/{connectionId}",
                new { operations = new[] { "chat" } });
            Assert.Equal(HttpStatusCode.OK, noSecretGrant.StatusCode);
            var grantBody = await noSecretGrant.Content.ReadAsStringAsync();
            using var grantDocument = JsonDocument.Parse(grantBody);
            Assert.False(grantDocument.RootElement.TryGetProperty("secretRef", out _));
            Assert.DoesNotContain("sk-connection-secret", grantBody, StringComparison.Ordinal);

            using (var transport = new ProviderSettingsTransport(
                       new Uri("http://127.0.0.1:8080"),
                       httpClient: new HttpClient(runtime, disposeHandler: false)))
            {
                var service = new ConnectionService(
                    new ConnectionStore(Path.Combine(data, "app.db")),
                    transport,
                    new ProjectStore(Path.Combine(data, "runs.db")));
                var missing = await Assert.ThrowsAsync<ConnectionException>(() =>
                    service.RequireUseAsync(projectA, connectionId, "chat"));
                Assert.Equal(409, missing.StatusCode);
                Assert.Contains("no available credential", missing.Message, StringComparison.Ordinal);

                using var setCredential = await client.PutAsJsonAsync(
                    $"/api/connections/{connectionId}/credential",
                    new { apiKey = "sk-connection-secret" });
                Assert.Equal(HttpStatusCode.OK, setCredential.StatusCode);

                var allowed = await service.RequireUseAsync(projectA, connectionId, "chat");
                Assert.Equal(connectionId, allowed.ConnectionId);
                Assert.True(allowed.SecretSet);

                var crossed = await Assert.ThrowsAsync<ConnectionException>(() =>
                    service.RequireUseAsync(projectB, connectionId, "chat"));
                Assert.Equal(403, crossed.StatusCode);
                Assert.Contains("no active grant", crossed.Message, StringComparison.Ordinal);

                var wrongOperation = await Assert.ThrowsAsync<ConnectionException>(() =>
                    service.RequireUseAsync(projectA, connectionId, "list_models"));
                Assert.Equal(403, wrongOperation.StatusCode);

                using var updatedGrant = await client.PutAsJsonAsync(
                    $"/api/projects/{projectA}/connections/{connectionId}",
                    new { operations = new[] { "chat", "health" } });
                Assert.Equal(HttpStatusCode.OK, updatedGrant.StatusCode);
                using var updatedDocument = JsonDocument.Parse(
                    await updatedGrant.Content.ReadAsStringAsync());
                Assert.Equal(
                    2,
                    updatedDocument.RootElement.GetProperty("operations").GetArrayLength());
                var active = await service.RequireUseAsync(projectA, connectionId, "health");
                Assert.Equal(connectionId, active.ConnectionId);

                using var revokedGrant = await client.DeleteAsync(
                    $"/api/projects/{projectA}/connections/{connectionId}");
                Assert.Equal(HttpStatusCode.NoContent, revokedGrant.StatusCode);
                var revokedUse = await Assert.ThrowsAsync<ConnectionException>(() =>
                    service.RequireUseAsync(projectA, connectionId, "chat"));
                Assert.Equal(403, revokedUse.StatusCode);
                Assert.Contains("no active grant", revokedUse.Message, StringComparison.Ordinal);
            }

            var projectAGrants = await client.GetStringAsync(
                $"/api/projects/{projectA}/connections");
            using (var listA = JsonDocument.Parse(projectAGrants))
            {
                Assert.Equal(0, listA.RootElement.GetProperty("grants").GetArrayLength());
            }

            var projectBGrants = await client.GetStringAsync(
                $"/api/projects/{projectB}/connections");
            using (var listB = JsonDocument.Parse(projectBGrants))
            {
                Assert.Equal(0, listB.RootElement.GetProperty("grants").GetArrayLength());
            }

            using var unknownProject = await client.GetAsync("/api/projects/project_missing/connections");
            Assert.Equal(HttpStatusCode.NotFound, unknownProject.StatusCode);
            using var unknownOperation = await client.PutAsJsonAsync(
                $"/api/projects/{projectA}/connections/{connectionId}",
                new { operations = new[] { "generate" } });
            Assert.Equal(HttpStatusCode.BadRequest, unknownOperation.StatusCode);

            using var unknownSecretField = await client.PutAsJsonAsync(
                $"/api/projects/{projectA}/connections/{connectionId}",
                new { operations = new[] { "chat" }, apiKey = "sk-grant-secret" });
            Assert.Equal(HttpStatusCode.BadRequest, unknownSecretField.StatusCode);
            Assert.DoesNotContain(
                "sk-grant-secret",
                await unknownSecretField.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);

            using var deleteConnection = await client.DeleteAsync($"/api/connections/{connectionId}");
            Assert.Equal(HttpStatusCode.NoContent, deleteConnection.StatusCode);
            var disabledGrants = await client.GetStringAsync(
                $"/api/projects/{projectA}/connections");
            using (var afterDisable = JsonDocument.Parse(disabledGrants))
            {
                Assert.Equal(0, afterDisable.RootElement.GetProperty("grants").GetArrayLength());
            }

            using var grantDisabled = await client.PutAsJsonAsync(
                $"/api/projects/{projectA}/connections/{connectionId}",
                new { operations = new[] { "chat" } });
            Assert.Equal(HttpStatusCode.BadRequest, grantDisabled.StatusCode);

            using var check = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(data, "app.db"),
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                }.ToString());
            check.Open();
            using var command = check.CreateCommand();
            command.CommandText = "SELECT revoked_at FROM project_connection_grants";
            using var reader = command.ExecuteReader();
            Assert.True(reader.Read());
            Assert.False(reader.IsDBNull(0));
            var audit = await AuditEventsAsync(
                client,
                "project.connection.granted",
                "project.connection.revoked",
                "connection.disabled");
            Assert.DoesNotContain("sk-grant-secret", audit, StringComparison.Ordinal);
        }
        finally
        {
            runtime.Dispose();
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_sets_and_clears_project_defaults_and_clears_them_on_revoke_and_disable()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime();
        try
        {
            await using var server = await StartAsync(data, runtime);
            using var client = server.CreateClient();
            var projectId = await CreateProjectAsync(client, "Defaults project");
            var firstId = await CreateConnectionAsync(client, "inference:openai");
            var secondId = await CreateConnectionAsync(client, "inference:openai");

            using var firstDefault = await client.PutAsJsonAsync(
                $"/api/projects/{projectId}/connections/{firstId}",
                new { operations = new[] { "chat" }, @default = true });
            Assert.Equal(HttpStatusCode.OK, firstDefault.StatusCode);
            using (var body = JsonDocument.Parse(
                       await firstDefault.Content.ReadAsStringAsync()))
            {
                Assert.True(body.RootElement.GetProperty("isDefault").GetBoolean());
            }

            using var secondDefault = await client.PutAsJsonAsync(
                $"/api/projects/{projectId}/connections/{secondId}",
                new { operations = new[] { "chat" }, @default = true });
            Assert.Equal(HttpStatusCode.OK, secondDefault.StatusCode);
            using (var list = JsonDocument.Parse(
                       await client.GetStringAsync($"/api/projects/{projectId}/connections")))
            {
                var grants = list.RootElement.GetProperty("grants")
                    .EnumerateArray()
                    .ToArray();
                Assert.False(grants.Single(grant =>
                        grant.GetProperty("connectionId").GetString() == firstId)
                    .GetProperty("isDefault").GetBoolean());
                Assert.True(grants.Single(grant =>
                        grant.GetProperty("connectionId").GetString() == secondId)
                    .GetProperty("isDefault").GetBoolean());
            }

            using var updateFirst = await client.PutAsJsonAsync(
                $"/api/projects/{projectId}/connections/{firstId}",
                new { operations = new[] { "chat", "list_models" } });
            Assert.Equal(HttpStatusCode.OK, updateFirst.StatusCode);
            using (var body = JsonDocument.Parse(
                       await updateFirst.Content.ReadAsStringAsync()))
            {
                Assert.False(body.RootElement.GetProperty("isDefault").GetBoolean());
            }

            using (var list = JsonDocument.Parse(
                       await client.GetStringAsync($"/api/projects/{projectId}/connections")))
            {
                Assert.True(list.RootElement.GetProperty("grants")
                    .EnumerateArray()
                    .Single(grant =>
                        grant.GetProperty("connectionId").GetString() == secondId)
                    .GetProperty("isDefault").GetBoolean());
            }

            using var clearFirst = await client.PutAsJsonAsync(
                $"/api/projects/{projectId}/connections/{firstId}",
                new { operations = new[] { "chat" }, @default = false });
            Assert.Equal(HttpStatusCode.OK, clearFirst.StatusCode);
            using (var list = JsonDocument.Parse(
                       await client.GetStringAsync($"/api/projects/{projectId}/connections")))
            {
                Assert.True(list.RootElement.GetProperty("grants")
                    .EnumerateArray()
                    .Single(grant =>
                        grant.GetProperty("connectionId").GetString() == secondId)
                    .GetProperty("isDefault").GetBoolean());
            }

            using var clearSecond = await client.PutAsJsonAsync(
                $"/api/projects/{projectId}/connections/{secondId}",
                new { operations = new[] { "chat" }, @default = false });
            Assert.Equal(HttpStatusCode.OK, clearSecond.StatusCode);
            using (var body = JsonDocument.Parse(
                       await clearSecond.Content.ReadAsStringAsync()))
            {
                Assert.False(body.RootElement.GetProperty("isDefault").GetBoolean());
            }

            using var setFirstDefault = await client.PutAsJsonAsync(
                $"/api/projects/{projectId}/connections/{firstId}",
                new { operations = new[] { "chat" }, @default = true });
            Assert.Equal(HttpStatusCode.OK, setFirstDefault.StatusCode);
            using var revoke = await client.DeleteAsync(
                $"/api/projects/{projectId}/connections/{firstId}");
            Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
            Assert.Equal(0, CountDefaults(data));

            using var setSecondDefault = await client.PutAsJsonAsync(
                $"/api/projects/{projectId}/connections/{secondId}",
                new { operations = new[] { "chat" }, @default = true });
            Assert.Equal(HttpStatusCode.OK, setSecondDefault.StatusCode);
            using var disable = await client.DeleteAsync($"/api/connections/{secondId}");
            Assert.Equal(HttpStatusCode.NoContent, disable.StatusCode);
            Assert.Equal(0, CountDefaults(data));

            var thirdId = await CreateConnectionAsync(client, "inference:openai");
            using var disableThird = await client.DeleteAsync($"/api/connections/{thirdId}");
            Assert.Equal(HttpStatusCode.NoContent, disableThird.StatusCode);
            using var disabledDefault = await client.PutAsJsonAsync(
                $"/api/projects/{projectId}/connections/{thirdId}",
                new { operations = new[] { "chat" }, @default = true });
            Assert.Equal(HttpStatusCode.BadRequest, disabledDefault.StatusCode);
        }
        finally
        {
            runtime.Dispose();
            Delete(data);
        }
    }

    [Fact]
    public void Store_refuses_default_for_disabled_connection_or_service_kind_mismatch()
    {
        var data = TemporaryDirectory();
        try
        {
            var store = new ConnectionStore(Path.Combine(data, "app.db"));
            var now = DateTimeOffset.UtcNow;
            var connectionId = "conn-default-check";
            store.CreateUserConnection(new ConnectionRecord(
                connectionId,
                ConnectionService.LocalOwnerUserId,
                "inference:openai",
                "Default check",
                null,
                "bearer",
                "{}",
                "connection-" + connectionId,
                "active",
                now,
                now,
                null));

            var mismatch = Assert.Throws<ConnectionException>(() =>
                store.UpsertGrant(
                    "project-default-check",
                    connectionId,
                    "inference:anthropic",
                    ["chat"],
                    ConnectionService.LocalOwnerUserId,
                    now,
                    isDefault: true));
            Assert.Equal(400, mismatch.StatusCode);

            store.UpdateUserConnection(
                connectionId,
                "Default check",
                null,
                "disabled",
                "{}",
                now,
                revokeGrants: false);
            var disabled = Assert.Throws<ConnectionException>(() =>
                store.UpsertGrant(
                    "project-default-check",
                    connectionId,
                    "inference:openai",
                    ["chat"],
                    ConnectionService.LocalOwnerUserId,
                    now,
                    isDefault: true));
            Assert.Equal(400, disabled.StatusCode);
            Assert.Null(store.FindDefault("project-default-check", "inference:openai"));
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_syncs_installation_defaults_before_grant_and_use_and_refreshes_disabled_state()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime();
        try
        {
            await using var server = await StartAsync(data, runtime);
            using var client = server.CreateClient();
            var projectA = await CreateProjectAsync(client, "Default A");
            var projectB = await CreateProjectAsync(client, "Default B");

            using var defaultGrant = await client.PutAsJsonAsync(
                $"/api/projects/{projectA}/connections/default-inference-openai",
                new { operations = new[] { "chat" } });
            Assert.Equal(HttpStatusCode.OK, defaultGrant.StatusCode);

            using (var transport = new ProviderSettingsTransport(
                       new Uri("http://127.0.0.1:8080"),
                       httpClient: new HttpClient(runtime, disposeHandler: false)))
            {
                var service = new ConnectionService(
                    new ConnectionStore(Path.Combine(data, "app.db")),
                    transport,
                    new ProjectStore(Path.Combine(data, "runs.db")));
                var granted = await service.RequireUseAsync(
                    projectA,
                    "default-inference-openai",
                    "chat");
                Assert.Equal("default-inference-openai", granted.ConnectionId);
                var implicitDefault = await service.RequireUseAsync(
                    projectB,
                    "default-inference-openai",
                    "chat");
                Assert.Equal("default-inference-openai", implicitDefault.ConnectionId);

                runtime.OpenAiEnabled = false;
                var disabled = await Assert.ThrowsAsync<ConnectionException>(() =>
                    service.RequireUseAsync(
                        projectA,
                        "default-inference-openai",
                        "chat"));
                Assert.Equal(409, disabled.StatusCode);
                Assert.Contains("disabled", disabled.Message, StringComparison.Ordinal);
            }

            var grants = await client.GetStringAsync(
                $"/api/projects/{projectA}/connections");
            using var document = JsonDocument.Parse(grants);
            Assert.Equal(0, document.RootElement.GetProperty("grants").GetArrayLength());
        }
        finally
        {
            runtime.Dispose();
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_maps_a_corrupt_vault_to_503_without_leaking_runtime_details()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime();
        try
        {
            await using var server = await StartAsync(data, runtime);
            using var client = server.CreateClient();
            var projectId = await CreateProjectAsync(client, "Vault project");
            var connectionId = await CreateConnectionAsync(client, "inference:openai");
            runtime.FailCredentialWith500 = true;

            using var failed = await client.PutAsJsonAsync(
                $"/api/connections/{connectionId}/credential",
                new { apiKey = "sk-corrupt-vault-secret" });
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
            var body = await failed.Content.ReadAsStringAsync();
            Assert.Contains("vault is unavailable", body, StringComparison.Ordinal);
            Assert.DoesNotContain("sk-corrupt-vault-secret", body, StringComparison.Ordinal);
            Assert.DoesNotContain("runtime-internal-vault-error", body, StringComparison.Ordinal);

            using var transport = new ProviderSettingsTransport(
                new Uri("http://127.0.0.1:8080"),
                httpClient: new HttpClient(runtime, disposeHandler: false));
            var service = new ConnectionService(
                new ConnectionStore(Path.Combine(data, "app.db")),
                transport,
                new ProjectStore(Path.Combine(data, "runs.db")));
            using var grant = await client.PutAsJsonAsync(
                $"/api/projects/{projectId}/connections/{connectionId}",
                new { operations = new[] { "chat" } });
            Assert.Equal(HttpStatusCode.OK, grant.StatusCode);
            var corrupt = await Assert.ThrowsAsync<ConnectionException>(() =>
                service.RequireUseAsync(projectId, connectionId, "chat"));
            Assert.Equal(503, corrupt.StatusCode);
            Assert.Contains("vault is unavailable", corrupt.Message, StringComparison.Ordinal);
        }
        finally
        {
            runtime.Dispose();
            Delete(data);
        }
    }

    [Fact]
    public void Store_adds_verification_json_to_a_legacy_connection_table()
    {
        var data = TemporaryDirectory();
        try
        {
            var databasePath = Path.Combine(data, "app.db");
            using (var connection = new SqliteConnection(
                       new SqliteConnectionStringBuilder
                       {
                           DataSource = databasePath,
                           Pooling = false,
                       }.ToString()))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE service_connections (
                        connection_id TEXT PRIMARY KEY,
                        owner_user_id TEXT NULL,
                        service_kind TEXT NOT NULL,
                        label TEXT NOT NULL,
                        account_label TEXT NULL,
                        auth_scheme TEXT NOT NULL,
                        public_config_json TEXT NOT NULL,
                        secret_ref TEXT NOT NULL,
                        status TEXT NOT NULL,
                        created_at TEXT NOT NULL,
                        updated_at TEXT NOT NULL,
                        verified_at TEXT NULL
                    );
                    INSERT INTO service_connections (
                        connection_id, owner_user_id, service_kind, label,
                        account_label, auth_scheme, public_config_json, secret_ref,
                        status, created_at, updated_at, verified_at)
                    VALUES (
                        'conn-legacy', 'user_local_owner', 'inference:openai',
                        'Legacy', NULL, 'bearer', '{}', 'connection-conn-legacy',
                        'active', '2026-12-16T18:00:00.0000000+00:00',
                        '2026-12-16T18:00:00.0000000+00:00', NULL)
                    """;
                command.ExecuteNonQuery();
            }

            var store = new ConnectionStore(databasePath);
            var legacy = store.FindConnection("conn-legacy");
            Assert.NotNull(legacy);
            Assert.Null(legacy!.VerificationJson);
            Assert.Null(legacy.VerifiedAt);
            Assert.Null(store.FindDefault("project-legacy", "inference:openai"));

            var checkedAt = DateTimeOffset.Parse("2026-12-16T19:00:00+00:00");
            var updated = store.RecordVerification(
                "conn-legacy",
                true,
                checkedAt,
                "{\"passed\":true}",
                DateTimeOffset.Parse("2026-12-16T19:00:01+00:00"));
            Assert.NotNull(updated);
            Assert.Equal("{\"passed\":true}", updated!.VerificationJson);
            Assert.Equal(checkedAt, updated.VerifiedAt);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_backup_omits_connection_metadata_and_project_grants()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime();
        try
        {
            await using var server = await StartAsync(data, runtime);
            using var client = server.CreateClient();
            var projectId = await CreateProjectAsync(client, "Backup project");
            var connectionId = await CreateConnectionAsync(client, "inference:openai");
            using var grant = await client.PutAsJsonAsync(
                $"/api/projects/{projectId}/connections/{connectionId}",
                new { operations = new[] { "chat" }, @default = true });
            Assert.Equal(HttpStatusCode.OK, grant.StatusCode);

            using var created = await client.PostAsync("/api/settings/backups", null);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var document = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            var backupId = document.RootElement.GetProperty("backupId").GetString()!;
            var archivePath = Path.Combine(data, "backups", backupId + ".zip");
            using var archive = ZipFile.OpenRead(archivePath);
            var entry = archive.GetEntry("app.db");
            Assert.NotNull(entry);
            var copied = Path.Combine(data, "backup-check.db");
            entry!.ExtractToFile(copied, overwrite: true);
            using var check = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = copied,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                }.ToString());
            check.Open();
            using var command = check.CreateCommand();
            command.CommandText = """
                SELECT
                    (SELECT COUNT(*) FROM service_connections),
                    (SELECT COUNT(*) FROM project_connection_grants),
                    (SELECT COUNT(*) FROM project_connection_defaults)
                """;
            using var reader = command.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal(0, reader.GetInt64(0));
            Assert.Equal(0, reader.GetInt64(1));
            Assert.Equal(0, reader.GetInt64(2));
            var copiedBytes = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(copied));
            Assert.DoesNotContain(connectionId, copiedBytes, StringComparison.Ordinal);
            Assert.DoesNotContain("Test connection", copiedBytes, StringComparison.Ordinal);
        }
        finally
        {
            runtime.Dispose();
            Delete(data);
        }
    }

    [Fact]
    public async Task Verify_checks_user_connections_records_summary_and_keeps_verified_time()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime
        {
            VerifyErrorStatus = HttpStatusCode.NotFound,
            VerifyErrorMessage = "The connection credential is missing from the managed vault",
        };
        try
        {
            await using var server = await StartAsync(data, runtime);
            using var client = server.CreateClient();

            using var defaultVerify = await client.PostAsync(
                "/api/connections/default-inference-openai/verify",
                null);
            Assert.Equal(HttpStatusCode.Conflict, defaultVerify.StatusCode);
            Assert.Equal(0, runtime.VerifyCalls);

            using var unknownVerify = await client.PostAsync(
                "/api/connections/conn-missing/verify",
                null);
            Assert.Equal(HttpStatusCode.NotFound, unknownVerify.StatusCode);
            Assert.Equal(0, runtime.VerifyCalls);

            var connectionId = await CreateConnectionAsync(client, "inference:openai");
            using var missing = await client.PostAsync(
                $"/api/connections/{connectionId}/verify",
                null);
            Assert.Equal(HttpStatusCode.Conflict, missing.StatusCode);
            Assert.Contains(
                "managed vault",
                await missing.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
            using (var before = JsonDocument.Parse(
                       await client.GetStringAsync("/api/connections")))
            {
                var item = before.RootElement
                    .GetProperty("connections")
                    .EnumerateArray()
                    .Single(entry =>
                        entry.GetProperty("connectionId").GetString() == connectionId);
                Assert.Equal(JsonValueKind.Null, item.GetProperty("verifiedAt").ValueKind);
                Assert.Equal(JsonValueKind.Null, item.GetProperty("verification").ValueKind);
            }

            var secret = "sk-verify-secret-value";
            using var credential = await client.PutAsJsonAsync(
                $"/api/connections/{connectionId}/credential",
                new { apiKey = secret });
            Assert.Equal(HttpStatusCode.OK, credential.StatusCode);

            runtime.VerifyErrorStatus = null;
            runtime.VerifyStatusCode = 401;
            using var firstFailed = await client.PostAsync(
                $"/api/connections/{connectionId}/verify",
                null);
            Assert.Equal(HttpStatusCode.OK, firstFailed.StatusCode);
            using (var firstFailedDocument = JsonDocument.Parse(
                       await firstFailed.Content.ReadAsStringAsync()))
            {
                var firstFailedRoot = firstFailedDocument.RootElement;
                Assert.Equal(
                    JsonValueKind.Null,
                    firstFailedRoot.GetProperty("verifiedAt").ValueKind);
                Assert.False(
                    firstFailedRoot.GetProperty("verification").GetProperty("passed").GetBoolean());
            }

            runtime.VerifyStatusCode = 200;
            using var verified = await client.PostAsync(
                $"/api/connections/{connectionId}/verify",
                null);
            Assert.Equal(HttpStatusCode.OK, verified.StatusCode);
            var verifiedBody = await verified.Content.ReadAsStringAsync();
            Assert.DoesNotContain(secret, verifiedBody, StringComparison.Ordinal);
            using var verifiedDocument = JsonDocument.Parse(verifiedBody);
            var root = verifiedDocument.RootElement;
            Assert.Equal("inference:openai", root.GetProperty("serviceKind").GetString());
            var verifiedAt = root.GetProperty("verifiedAt").GetDateTimeOffset();
            var verification = root.GetProperty("verification");
            Assert.True(verification.GetProperty("passed").GetBoolean());
            Assert.Equal(200, verification.GetProperty("statusCode").GetInt32());
            Assert.Equal(12.5, verification.GetProperty("latencyMs").GetDouble());
            Assert.Equal(
                "Health route answered HTTP 200.",
                verification.GetProperty("detail").GetString());
            var verifyRequest = runtime.Requests.Last(request =>
                request.Method == HttpMethod.Post
                && request.Path == $"/v1/admin/connections/{connectionId}/verify");
            Assert.Contains("inference:openai", verifyRequest.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, verifyRequest.Body, StringComparison.Ordinal);

            runtime.VerifyStatusCode = 401;
            using var failed = await client.PostAsync(
                $"/api/connections/{connectionId}/verify",
                null);
            Assert.Equal(HttpStatusCode.OK, failed.StatusCode);
            var failedBody = await failed.Content.ReadAsStringAsync();
            Assert.DoesNotContain(secret, failedBody, StringComparison.Ordinal);
            using var failedDocument = JsonDocument.Parse(failedBody);
            var failedRoot = failedDocument.RootElement;
            Assert.Equal(verifiedAt, failedRoot.GetProperty("verifiedAt").GetDateTimeOffset());
            var failedSummary = failedRoot.GetProperty("verification");
            Assert.False(failedSummary.GetProperty("passed").GetBoolean());
            Assert.Equal(401, failedSummary.GetProperty("statusCode").GetInt32());

            using (var listed = JsonDocument.Parse(
                       await client.GetStringAsync("/api/connections")))
            {
                var item = listed.RootElement
                    .GetProperty("connections")
                    .EnumerateArray()
                    .Single(entry =>
                        entry.GetProperty("connectionId").GetString() == connectionId);
                Assert.Equal(
                    verifiedAt,
                    item.GetProperty("verifiedAt").GetDateTimeOffset());
                Assert.False(
                    item.GetProperty("verification").GetProperty("passed").GetBoolean());
                Assert.Equal(
                    401,
                    item.GetProperty("verification").GetProperty("statusCode").GetInt32());
            }

            runtime.VerifyErrorStatus = HttpStatusCode.InternalServerError;
            runtime.VerifyErrorMessage = "runtime-internal-vault-error";
            using var unavailable = await client.PostAsync(
                $"/api/connections/{connectionId}/verify",
                null);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
            var unavailableBody = await unavailable.Content.ReadAsStringAsync();
            Assert.Contains("vault is unavailable", unavailableBody, StringComparison.Ordinal);
            Assert.DoesNotContain(
                "runtime-internal-vault-error",
                unavailableBody,
                StringComparison.Ordinal);
            Assert.DoesNotContain(secret, unavailableBody, StringComparison.Ordinal);

            runtime.VerifyErrorStatus = HttpStatusCode.GatewayTimeout;
            runtime.VerifyErrorMessage = "The inference provider timed out";
            using var timedOut = await client.PostAsync(
                $"/api/connections/{connectionId}/verify",
                null);
            Assert.Equal(HttpStatusCode.GatewayTimeout, timedOut.StatusCode);
            var timedOutBody = await timedOut.Content.ReadAsStringAsync();
            Assert.DoesNotContain(secret, timedOutBody, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, ReadHostLogs(data), StringComparison.Ordinal);
            Assert.DoesNotContain(
                secret,
                await ReadFileSharedAsync(Path.Combine(data, "app.db")),
                StringComparison.Ordinal);
            var audit = await AuditEventsAsync(client, "connection.verified");
            Assert.DoesNotContain(secret, audit, StringComparison.Ordinal);
        }
        finally
        {
            Delete(data);
        }
    }

    private static async Task<string> AuditEventsAsync(
        HttpClient client,
        params string[] expectedEventTypes)
    {
        using var response = await client.GetAsync("/api/audit/events?limit=200");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        var types = document.RootElement.GetProperty("items")
            .EnumerateArray()
            .Select(item => item.GetProperty("eventType").GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var expected in expectedEventTypes)
        {
            Assert.Contains(expected, types);
        }
        return text;
    }

    private static async Task<string> CreateProjectAsync(HttpClient client, string name)
    {
        using var response = await client.PostAsJsonAsync("/api/projects", new { name });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("projectId").GetString()!;
    }

    private static async Task<string> CreateConnectionAsync(HttpClient client, string serviceKind)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/connections",
            new { serviceKind, label = "Test connection" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("connectionId").GetString()!;
    }

    private static long CountDefaults(string data)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(data, "app.db"),
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM project_connection_defaults";
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static async Task<WebServerHandle> StartAsync(string data, HttpMessageHandler http)
    {
        var ui = Path.Combine(data, "ui");
        Directory.CreateDirectory(ui);
        var handler = (StubRuntime)http;
        return await new WebCommand().StartAsync(new WebCommandOptions
        {
            Port = 0,
            WorkflowsDirectory = Path.Combine(RepositoryRoot(), "workflows"),
            DataDirectory = data,
            UiDirectory = ui,
            RuntimeHttpClient = new HttpClient(handler, disposeHandler: false),
            ProviderTimeout = TimeSpan.FromSeconds(2),
        });
    }

    private static async Task<string> ReadFileSharedAsync(string path)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    private static string ReadHostLogs(string data)
    {
        var logs = Path.Combine(data, "logs");
        if (!Directory.Exists(logs))
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        foreach (var path in Directory.EnumerateFiles(logs))
        {
            try
            {
                using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                builder.AppendLine(reader.ReadToEnd());
            }
            catch (IOException)
            {
            }
        }

        return builder.ToString();
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("The repository root was not found.");
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-connections-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(path, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class StubRuntime : HttpMessageHandler
    {
        private readonly HashSet<string> _connectionSecrets = new(StringComparer.Ordinal);

        public bool OpenAiEnabled { get; set; } = true;

        public bool FailCredentialWith500 { get; set; }

        public HttpStatusCode? VerifyErrorStatus { get; set; }

        public string VerifyErrorMessage { get; set; } = "safe runtime verification error";

        public int VerifyStatusCode { get; set; } = 200;

        public int VerifyCalls { get; private set; }

        public List<(HttpMethod Method, string Path, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method, request.RequestUri!.AbsolutePath, body));

            if (request.Method == HttpMethod.Get
                && request.RequestUri.AbsolutePath == "/v1/admin/config")
            {
                return Json(JsonSerializer.Serialize(new
                {
                    config = new { providers = new { openai = true } },
                    integrations = new object[]
                    {
                        new
                        {
                            definition_id = "openai",
                            display_name = "OpenAI",
                            enabled = OpenAiEnabled,
                            accepts_api_key = true,
                            api_key_set = true,
                            api_key_source = "environment",
                            restart_required = false,
                            warning = (string?)null,
                            verified = true,
                            verified_at = "2026-12-16T18:00:00Z",
                            public_config = new object[]
                            {
                                new { name = "organization", type = "string" },
                                new { name = "project", type = "string" },
                                new
                                {
                                    name = "service_tier",
                                    type = "string",
                                    allowed = new[] { "auto", "default", "flex", "priority" },
                                },
                            },
                        },
                        new
                        {
                            definition_id = "ollama",
                            display_name = "Ollama",
                            enabled = true,
                            accepts_api_key = false,
                            api_key_set = false,
                            api_key_source = "unset",
                            restart_required = false,
                            warning = (string?)null,
                            verified = false,
                            verified_at = (string?)null,
                        },
                    },
                    media_integrations = new object[]
                    {
                        new
                        {
                            definition_id = "deepgram-aura-2",
                            display_name = "Deepgram Aura-2 (hosted)",
                            api_key_set = false,
                            api_key_source = "unset",
                            restart_required = false,
                            warning = (string?)null,
                        },
                    },
                }));
            }

            var parts = request.RequestUri.AbsolutePath.Split('/');
            if (parts.Length == 6
                && parts[1] == "v1"
                && parts[2] == "admin"
                && parts[3] == "connections"
                && parts[5] == "verify"
                && request.Method == HttpMethod.Post)
            {
                VerifyCalls++;
                if (VerifyErrorStatus is { } errorStatus)
                {
                    return new HttpResponseMessage(errorStatus)
                    {
                        Content = new StringContent(
                            JsonSerializer.Serialize(new
                            {
                                error = new
                                {
                                    code = "verification_error",
                                    message = VerifyErrorMessage,
                                },
                            }),
                            Encoding.UTF8,
                            "application/json"),
                    };
                }

                using var document = JsonDocument.Parse(body);
                var serviceKind = document.RootElement
                    .GetProperty("service_kind")
                    .GetString();
                return Json(JsonSerializer.Serialize(new
                {
                    service_kind = serviceKind,
                    passed = VerifyStatusCode == 200,
                    status_code = VerifyStatusCode,
                    latency_ms = 12.5,
                    checked_at = "2026-12-16T19:00:00Z",
                    detail = $"Health route answered HTTP {VerifyStatusCode}.",
                }));
            }

            if (parts.Length == 6
                && parts[1] == "v1"
                && parts[2] == "admin"
                && parts[3] == "connections"
                && parts[5] == "credential")
            {
                var connectionId = parts[4];
                if (FailCredentialWith500)
                {
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError)
                    {
                        Content = new StringContent(
                            """{"error":{"code":"secret_vault_error","message":"runtime-internal-vault-error"}}""",
                            Encoding.UTF8,
                            "application/json"),
                    };
                }

                if (request.Method == HttpMethod.Get)
                {
                    return ConnectionStatus(connectionId);
                }

                if (request.Method == HttpMethod.Put)
                {
                    using var document = JsonDocument.Parse(body);
                    var key = document.RootElement.GetProperty("api_key");
                    if (key.ValueKind == JsonValueKind.Null)
                    {
                        _connectionSecrets.Remove(connectionId);
                    }
                    else
                    {
                        _connectionSecrets.Add(connectionId);
                    }

                    return ConnectionStatus(connectionId);
                }
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent(
                    """{"error":{"code":"not_found","message":"No such route."}}""",
                    Encoding.UTF8,
                    "application/json"),
            };
        }

        private HttpResponseMessage ConnectionStatus(string connectionId)
        {
            var set = _connectionSecrets.Contains(connectionId);
            return Json(JsonSerializer.Serialize(new
            {
                api_key_set = set,
                api_key_source = set ? "managed" : "unset",
                restart_required = false,
                warning = (string?)null,
            }));
        }

        private static HttpResponseMessage Json(string body) =>
            new(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
    }
}
