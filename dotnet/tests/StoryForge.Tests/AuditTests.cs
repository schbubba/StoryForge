using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.Settings;
using StoryForge.Conductor.Projects;

namespace StoryForge.Tests;

public sealed class AuditTests
{
    [Fact]
    public void Append_is_idempotent_hash_chained_and_append_only()
    {
        using var data = new TempDirectory();
        var store = new AuditStore(Path.Combine(data.Path, "audit.db"));
        var submission = Submission("project.created", "projects", "create");

        var first = store.Append(submission, AuditService.HostProducer, out var duplicate);
        var second = store.Append(
            Submission("project.updated", "projects", "update"),
            AuditService.HostProducer,
            out _);

        Assert.False(duplicate);
        Assert.Equal(1, first.Sequence);
        Assert.Equal(AuditStore.GenesisHash, first.PreviousHash);
        Assert.Equal(2, second.Sequence);
        Assert.Equal(first.Hash, second.PreviousHash);
        Assert.NotEqual(first.Hash, second.Hash);

        var replayed = store.Append(submission, AuditService.HostProducer, out duplicate);
        Assert.True(duplicate);
        Assert.Equal(1, replayed.Sequence);
        var conflict = Assert.Throws<AuditRequestException>(
            () => store.Append(
                submission with { Action = "different" },
                AuditService.HostProducer,
                out _));
        Assert.Equal(409, conflict.StatusCode);

        var report = store.VerifyIntegrity();
        Assert.True(report.Valid, report.Failure);
        Assert.Equal(2, report.EventsChecked);

        using var connection = new SqliteConnection($"Data Source={store.DatabasePath}");
        connection.Open();
        using (var update = connection.CreateCommand())
        {
            update.CommandText = "UPDATE audit_events SET action = 'tampered' WHERE sequence = 1";
            Assert.Throws<SqliteException>(() => update.ExecuteNonQuery());
        }

        using (var delete = connection.CreateCommand())
        {
            delete.CommandText = "DELETE FROM audit_events";
            Assert.Throws<SqliteException>(() => delete.ExecuteNonQuery());
        }

        using (var tamper = connection.CreateCommand())
        {
            tamper.CommandText = """
                DROP TRIGGER audit_events_no_update;
                UPDATE audit_events SET action = 'tampered' WHERE sequence = 1;
                """;
            tamper.ExecuteNonQuery();
        }

        var tampered = store.VerifyIntegrity();
        Assert.False(tampered.Valid);
        Assert.Contains("Hash mismatch", tampered.Failure, StringComparison.Ordinal);
    }

    [Fact]
    public void Tail_deletion_is_detected_by_the_head_checkpoint()
    {
        using var data = new TempDirectory();
        var store = new AuditStore(Path.Combine(data.Path, "audit.db"));
        for (var index = 0; index < 3; index++)
        {
            store.Append(
                Submission("project.updated", "projects", "update"),
                AuditService.HostProducer,
                out _);
        }

        using (var connection = new SqliteConnection($"Data Source={store.DatabasePath}"))
        {
            connection.Open();
            using var delete = connection.CreateCommand();
            delete.CommandText = """
                DROP TRIGGER audit_events_no_delete;
                DELETE FROM audit_events WHERE sequence = 3;
                """;
            delete.ExecuteNonQuery();
        }

        var report = store.VerifyIntegrity();
        Assert.False(report.Valid);
        Assert.Contains("truncated", report.Failure, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Retention_moves_the_anchor_and_keeps_the_chain_verifiable()
    {
        using var data = new TempDirectory();
        var store = new AuditStore(Path.Combine(data.Path, "audit.db"));
        var first = store.Append(
            Submission("project.created", "projects", "create"),
            AuditService.HostProducer,
            out _);
        Thread.Sleep(30);
        var cutoff = DateTimeOffset.UtcNow;
        Thread.Sleep(10);
        store.Append(
            Submission("project.updated", "projects", "update"),
            AuditService.HostProducer,
            out _);
        store.Append(
            Submission("project.archived", "projects", "archive"),
            AuditService.HostProducer,
            out _);

        var result = store.PurgeBefore(cutoff, "owner", AuditService.HostProducer);

        Assert.Equal(1, result.DeletedCount);
        Assert.Equal(1, result.AnchorSequence);
        Assert.Equal(first.Hash, result.AnchorHash);
        var report = store.VerifyIntegrity();
        Assert.True(report.Valid, report.Failure);
        Assert.Equal(1, report.AnchorSequence);
        Assert.Equal(2, report.FirstSequence);
        var response = store.Query(new AuditQuery());
        Assert.DoesNotContain(response.Items, item => item.Sequence == 1);
        Assert.Contains(response.Items, item => item.EventType == "audit.retention.purged");
    }

    [Fact]
    public void Backup_and_restore_verify_the_chain()
    {
        using var data = new TempDirectory();
        var database = Path.Combine(data.Path, "audit.db");
        var store = new AuditStore(database);
        store.Append(
            Submission("project.created", "projects", "create"),
            AuditService.HostProducer,
            out _);
        var backup = Path.Combine(data.Path, "backup", "audit.ndjson");
        store.BackupTo(backup);
        Assert.True(AuditStore.VerifyFile(backup).Valid);

        var restoredPath = Path.Combine(data.Path, "restored", "audit.db");
        AuditStore.RestoreFrom(backup, restoredPath, force: false);
        var restored = new AuditStore(restoredPath);
        Assert.True(restored.VerifyIntegrity().Valid);
        Assert.Equal(1, restored.Query(new AuditQuery()).Count);

        Assert.Throws<IOException>(
            () => AuditStore.RestoreFrom(backup, restoredPath, force: false));
        Assert.Throws<InvalidOperationException>(() => store.BackupTo(database));
        Assert.Throws<ArgumentException>(
            () => AuditStore.RestoreFrom(backup, backup, force: true));
        Assert.True(AuditStore.VerifyFile(backup).Valid);

        using (var connection = new SqliteConnection($"Data Source={backup}"))
        {
            connection.Open();
            using var tamper = connection.CreateCommand();
            tamper.CommandText = """
                DROP TRIGGER audit_events_no_update;
                UPDATE audit_events SET action = 'tampered';
                """;
            tamper.ExecuteNonQuery();
        }

        var target = Path.Combine(data.Path, "tampered-restore.db");
        Assert.Throws<InvalidDataException>(
            () => AuditStore.RestoreFrom(backup, target, force: false));
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void Integrity_verifier_checks_connection_file_and_hash_chain()
    {
        using var data = new TempDirectory();
        var database = Path.Combine(data.Path, "audit.db");
        var store = new AuditStore(database);
        store.Append(
            Submission("project.created", "projects", "create"),
            AuditService.HostProducer,
            out _);

        using (var connection = new SqliteConnection($"Data Source={database}"))
        {
            connection.Open();
            var report = AuditIntegrityVerifier.VerifyConnection(connection);
            Assert.True(report.Valid, report.Failure);
            Assert.Equal(1, report.EventsChecked);
        }

        var fileReport = AuditIntegrityVerifier.VerifyFile(database);
        Assert.True(fileReport.Valid, fileReport.Failure);
        Assert.Equal(1, fileReport.EventsChecked);

        using (var connection = new SqliteConnection($"Data Source={database}"))
        {
            connection.Open();
            using var tamper = connection.CreateCommand();
            tamper.CommandText = """
                DROP TRIGGER audit_events_no_update;
                UPDATE audit_events SET action = 'tampered' WHERE sequence = 1;
                """;
            tamper.ExecuteNonQuery();
        }

        var tampered = AuditIntegrityVerifier.VerifyFile(database);
        Assert.False(tampered.Valid);
        Assert.Contains("Hash mismatch", tampered.Failure, StringComparison.Ordinal);
    }

    [Fact]
    public void Audit_backup_unit_restores_and_rejects_invalid_paths()
    {
        using var data = new TempDirectory();
        var database = Path.Combine(data.Path, "audit.db");
        var store = new AuditStore(database);
        store.Append(
            Submission("project.created", "projects", "create"),
            AuditService.HostProducer,
            out _);

        var backup = Path.Combine(data.Path, "nested", "audit-backup.db");
        AuditBackup.BackupTo(store, backup);
        Assert.True(AuditIntegrityVerifier.VerifyFile(backup).Valid);

        var restoredPath = Path.Combine(data.Path, "restored", "audit.db");
        AuditBackup.RestoreFrom(backup, restoredPath, force: false);
        var restored = new AuditStore(restoredPath);
        Assert.True(restored.VerifyIntegrity().Valid);
        Assert.Equal(1, restored.Query(new AuditQuery()).Count);

        Assert.Throws<InvalidOperationException>(
            () => AuditBackup.BackupTo(store, database));
        Assert.Throws<ArgumentException>(
            () => AuditBackup.RestoreFrom(backup, backup, force: true));
        Assert.Throws<IOException>(
            () => AuditBackup.RestoreFrom(backup, restoredPath, force: false));
        Assert.Throws<FileNotFoundException>(
            () => AuditBackup.RestoreFrom(
                Path.Combine(data.Path, "missing.db"),
                Path.Combine(data.Path, "missing-restore.db"),
                force: true));
    }

    [Fact]
    public async Task Audit_server_enforces_roles_and_keeps_access_evidence()
    {
        using var data = new TempDirectory();
        await using var audit = await AuditServer.StartAsync(data.Path);
        using var client = new HttpClient { BaseAddress = audit.BaseAddress };

        using (var health = await client.GetAsync("/v1/health"))
        {
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
            Assert.Contains(
                "\"contract\":\"storyforge.audit/v1\"",
                await health.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        var eventJson = JsonSerializer.Serialize(
            Submission("project.created", "projects", "create"),
            AuditContract.Json);
        using (var missing = await client.PostAsync(
                   "/v1/events",
                   new StringContent(eventJson, Encoding.UTF8, "application/json")))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        }

        using (var readerPost = await PostAsync(
                   client,
                   "/v1/events",
                   audit.Tokens.ReaderToken,
                   eventJson))
        {
            Assert.Equal(HttpStatusCode.Forbidden, readerPost.StatusCode);
        }

        using (var preflight = await PostAsync(
                   client,
                   "/v1/events/preflight",
                   audit.Tokens.ProducerToken,
                   eventJson))
        {
            Assert.Equal(HttpStatusCode.NoContent, preflight.StatusCode);
        }

        using (var preflightDenied = await PostAsync(
                   client,
                   "/v1/events/preflight",
                   audit.Tokens.ReaderToken,
                   eventJson))
        {
            Assert.Equal(HttpStatusCode.Forbidden, preflightDenied.StatusCode);
        }

        using (var futurePreflight = await PostAsync(
                   client,
                   "/v1/events/preflight",
                   audit.Tokens.ProducerToken,
                   JsonSerializer.Serialize(
                       Submission("project.updated", "projects", "update") with
                       {
                           OccurredAt = DateTimeOffset.UtcNow.AddDays(2),
                       },
                       AuditContract.Json)))
        {
            Assert.Equal(HttpStatusCode.BadRequest, futurePreflight.StatusCode);
        }

        var created = await PostAsync(
            client,
            "/v1/events",
            audit.Tokens.ProducerToken,
            eventJson);
        using (created)
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var doc = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            Assert.True(doc.RootElement.GetProperty("sequence").GetInt64() >= 1);
        }

        using (var unknownField = await PostAsync(
                   client,
                   "/v1/events",
                   audit.Tokens.ProducerToken,
                   eventJson.Insert(eventJson.LastIndexOf('}'), ",\"unexpected\":true")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, unknownField.StatusCode);
        }

        using (var invalidMetadata = await PostAsync(
                   client,
                   "/v1/events",
                   audit.Tokens.ProducerToken,
                   JsonSerializer.Serialize(
                       Submission("project.updated", "projects", "update") with
                       {
                           Metadata = JsonSerializer.SerializeToElement(
                               new
                               {
                                   password = "plain-secret-value",
                                   apiKey = "sk-hidden-value",
                                   privateKey = "private-key-value",
                                   prompt = "private prompt",
                                   safe = "kept",
                               }),
                       },
                       AuditContract.Json)))
        {
            Assert.Equal(HttpStatusCode.Created, invalidMetadata.StatusCode);
        }

        using (var duplicate = await PostAsync(
                   client,
                   "/v1/events",
                   audit.Tokens.ProducerToken,
                   eventJson))
        {
            Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
        }

        using (var wrongProducer = await PostAsync(
                   client,
                   "/v1/events",
                   audit.Tokens.ProducerToken,
                   JsonSerializer.Serialize(
                       Submission(
                           "project.updated",
                           "projects",
                           "update",
                           service: "workflow-runtime"),
                       AuditContract.Json)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, wrongProducer.StatusCode);
        }

        using (var producerRead = await GetAsync(
                   client,
                   "/v1/events",
                   audit.Tokens.ProducerToken))
        {
            Assert.Equal(HttpStatusCode.Forbidden, producerRead.StatusCode);
        }

        using (var forgedQueryRequest = new HttpRequestMessage(
                   HttpMethod.Get,
                   "/v1/events?eventType=project.created"))
        {
            forgedQueryRequest.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", audit.Tokens.ReaderToken);
            forgedQueryRequest.Headers.Add("X-Audit-Actor", "forged-owner");
            forgedQueryRequest.Headers.Add("X-Audit-Actor-Kind", "human");
            forgedQueryRequest.Headers.Add("X-Audit-Actor-Id", "forged-id");
            forgedQueryRequest.Headers.Add("X-Audit-Session-Id", "forged-session");
            forgedQueryRequest.Headers.Add("X-Audit-Remote-Address", "203.0.113.9");
            using var query = await client.SendAsync(forgedQueryRequest);
            Assert.Equal(HttpStatusCode.OK, query.StatusCode);
            using var doc = JsonDocument.Parse(await query.Content.ReadAsStringAsync());
            Assert.Equal(1, doc.RootElement.GetProperty("count").GetInt32());
            Assert.Equal(
                "project.created",
                doc.RootElement.GetProperty("items")[0]
                    .GetProperty("eventType").GetString());
        }

        var storedEvents = audit.Service.Query(new AuditQuery { EventType = "project.updated" });
        var redacted = storedEvents.Items.Single();
        var metadataText = redacted.Metadata.GetRawText();
        Assert.Contains("[REDACTED]", metadataText, StringComparison.Ordinal);
        Assert.DoesNotContain("plain-secret-value", metadataText, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-hidden-value", metadataText, StringComparison.Ordinal);
        Assert.DoesNotContain("private-key-value", metadataText, StringComparison.Ordinal);
        Assert.DoesNotContain("private prompt", metadataText, StringComparison.Ordinal);
        Assert.Contains("kept", metadataText, StringComparison.Ordinal);

        using (var readerExport = await GetAsync(
                   client,
                   "/v1/export",
                   audit.Tokens.ReaderToken))
        {
            Assert.Equal(HttpStatusCode.Forbidden, readerExport.StatusCode);
        }

        using (var invalidExportLimit = await GetAsync(
                   client,
                   "/v1/export?limit=10001",
                   audit.Tokens.ExporterToken))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalidExportLimit.StatusCode);
        }

        using (var limitedExport = await GetAsync(
                   client,
                   "/v1/export?limit=1",
                   audit.Tokens.ExporterToken))
        {
            Assert.Equal(HttpStatusCode.OK, limitedExport.StatusCode);
            var limitedLines = (await limitedExport.Content.ReadAsStringAsync())
                .Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Single(limitedLines);
        }

        using (var export = await GetAsync(
                   client,
                   "/v1/export",
                   audit.Tokens.ExporterToken))
        {
            Assert.Equal(HttpStatusCode.OK, export.StatusCode);
            var lines = (await export.Content.ReadAsStringAsync())
                .Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Contains(lines, line => line.Contains("project.created", StringComparison.Ordinal));
            Assert.Contains(lines, line => line.Contains("audit.query", StringComparison.Ordinal));
            var auditQuery = lines
                .Select(line => JsonDocument.Parse(line).RootElement.Clone())
                .First(element =>
                    element.GetProperty("eventType").GetString() == "audit.query");
            Assert.Equal(
                "host-reader",
                auditQuery.GetProperty("actor").GetProperty("name").GetString());
            Assert.Equal(
                "service",
                auditQuery.GetProperty("actor").GetProperty("type").GetString());
            Assert.NotEqual(
                "forged-id",
                auditQuery.GetProperty("actor").GetProperty("id").GetString());
            Assert.Equal(
                JsonValueKind.Null,
                auditQuery.GetProperty("source").GetProperty("sessionId").ValueKind);
            Assert.NotEqual(
                "203.0.113.9",
                auditQuery.GetProperty("source").GetProperty("remoteAddress").GetString());
        }

        using (var integrity = await GetAsync(
                   client,
                   "/v1/integrity",
                   audit.Tokens.ReaderToken))
        {
            Assert.Equal(HttpStatusCode.OK, integrity.StatusCode);
            using var doc = JsonDocument.Parse(await integrity.Content.ReadAsStringAsync());
            Assert.True(doc.RootElement.GetProperty("valid").GetBoolean());
        }

        using (var readerPurge = await PostAsync(
                   client,
                   "/v1/retention/purge",
                   audit.Tokens.ReaderToken,
                   JsonSerializer.Serialize(
                       new { before = DateTimeOffset.UtcNow.AddDays(-1) },
                       AuditContract.Json)))
        {
            Assert.Equal(HttpStatusCode.Forbidden, readerPurge.StatusCode);
        }

        using (var purge = await PostAsync(
                   client,
                   "/v1/retention/purge",
                   audit.Tokens.AdminToken,
                   JsonSerializer.Serialize(
                       new { before = DateTimeOffset.UtcNow.AddDays(-1) },
                       AuditContract.Json)))
        {
            Assert.Equal(HttpStatusCode.OK, purge.StatusCode);
        }

        var discoveryPath = Path.Combine(data.Path, "audit-service.json");
        var tokenPath = Path.Combine(data.Path, "audit-runtime-token.json");
        Assert.True(File.Exists(discoveryPath));
        Assert.True(File.Exists(tokenPath));
        using (var discovery = JsonDocument.Parse(await File.ReadAllTextAsync(discoveryPath)))
        {
            Assert.Equal(
                "storyforge.audit/v1",
                discovery.RootElement.GetProperty("contract").GetString());
            Assert.Equal(
                new Uri(audit.BaseAddress, "v1/").ToString(),
                discovery.RootElement.GetProperty("url").GetString());
        }

        using (var tokenDoc = JsonDocument.Parse(await File.ReadAllTextAsync(tokenPath)))
        {
            var runtimeToken = tokenDoc.RootElement.GetProperty("token").GetString()!;
            var runtimeEvent = Submission(
                "workflow.step.executed",
                "workflows",
                "execute",
                service: "workflow-runtime");
            using var runtimePost = await PostAsync(
                client,
                "/v1/events",
                runtimeToken,
                JsonSerializer.Serialize(runtimeEvent, AuditContract.Json));
            Assert.Equal(HttpStatusCode.Created, runtimePost.StatusCode);
            using var runtimeRead = await GetAsync(client, "/v1/events", runtimeToken);
            Assert.Equal(HttpStatusCode.Forbidden, runtimeRead.StatusCode);
        }

        using (var connection = new SqliteConnection(
                   $"Data Source={Path.Combine(data.Path, "audit.db")}"))
        {
            connection.Open();
            using var drop = connection.CreateCommand();
            drop.CommandText = "DROP TABLE audit_events";
            drop.ExecuteNonQuery();
        }

        foreach (var (path, token) in new[]
                 {
                     ("/v1/events", audit.Tokens.ReaderToken),
                     ("/v1/export", audit.Tokens.ExporterToken),
                     ("/v1/integrity", audit.Tokens.ReaderToken),
                 })
        {
            using var unavailable = await GetAsync(client, path, token);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
            Assert.Contains(
                "audit_unavailable",
                await unavailable.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        using (var badHost = new HttpRequestMessage(HttpMethod.Get, "/v1/health"))
        {
            badHost.Headers.Host = "attacker.example";
            Assert.Equal(
                HttpStatusCode.BadRequest,
                (await client.SendAsync(badHost)).StatusCode);
        }

        using (var crossOrigin = new HttpRequestMessage(HttpMethod.Get, "/v1/health"))
        {
            crossOrigin.Headers.Add("Origin", "http://attacker.example");
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await client.SendAsync(crossOrigin)).StatusCode);
        }
    }

    [Fact]
    public async Task Host_audit_api_needs_explicit_scopes_and_fails_closed()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner);

        using var create = new HttpRequestMessage(HttpMethod.Post, "/api/projects")
        {
            Content = JsonContent.Create(new { name = "Audited project" }),
        };
        create.Headers.Add("X-CSRF-Token", csrf);
        create.Headers.Add("X-Request-Id", "req-audit-1");
        using var created = await owner.SendAsync(create);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var createdDoc = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var projectId = createdDoc.RootElement.GetProperty("projectId").GetString()!;

        using var archive = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/projects/{projectId}/archive");
        archive.Headers.Add("X-CSRF-Token", csrf);
        using var archived = await owner.SendAsync(archive);
        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
        using var restore = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/projects/{projectId}/restore");
        restore.Headers.Add("X-CSRF-Token", csrf);
        using var restored = await owner.SendAsync(restore);
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);

        using var settingsRequest = new HttpRequestMessage(HttpMethod.Patch, "/api/settings")
        {
            Content = JsonContent.Create(new { port = 5181 }),
        };
        settingsRequest.Headers.Add("X-CSRF-Token", csrf);
        using var settingsResponse = await owner.SendAsync(settingsRequest);
        Assert.Equal(HttpStatusCode.OK, settingsResponse.StatusCode);

        using var key = RSA.Create(2048);
        var certificateRequest = new CertificateRequest(
            "CN=audited-host",
            key,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        using var certificate = certificateRequest.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddYears(1));
        using var importRequest = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/settings/tls/import")
        {
            Content = JsonContent.Create(new
            {
                certificatePem = certificate.ExportCertificatePem(),
                privateKeyPem = key.ExportPkcs8PrivateKeyPem(),
            }),
        };
        importRequest.Headers.Add("X-CSRF-Token", csrf);
        using var imported = await owner.SendAsync(importRequest);
        Assert.Equal(HttpStatusCode.OK, imported.StatusCode);

        using (var openapiDoc = JsonDocument.Parse(
                   await owner.GetStringAsync("/openapi.app.json")))
        {
            var paths = openapiDoc.RootElement.GetProperty("paths");
            Assert.True(paths.TryGetProperty("/api/audit/events", out _));
            Assert.True(paths.TryGetProperty("/api/audit/export", out _));
            Assert.True(paths.TryGetProperty("/api/audit/retention/purge", out _));
        }

        var query = await owner.GetStringAsync("/api/audit/events");
        using var queryDoc = JsonDocument.Parse(query);
        var items = queryDoc.RootElement.GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(
            items,
            item => item.GetProperty("eventType").GetString() == "project.created"
                && item.GetProperty("target").GetProperty("id").GetString() == projectId
                && item.GetProperty("source").GetProperty("requestId").GetString() == "req-audit-1");
        Assert.Contains(
            items,
            item => item.GetProperty("eventType").GetString() == "project.archived");
        Assert.Contains(
            items,
            item => item.GetProperty("eventType").GetString() == "project.restored");
        var settingsEvent = items.Single(item =>
            item.GetProperty("eventType").GetString() == "settings.updated");
        Assert.Contains(
            "port",
            settingsEvent.GetProperty("metadata").GetProperty("changed")
                .EnumerateArray().Select(value => value.GetString()));
        Assert.Equal(
            5181,
            settingsEvent.GetProperty("metadata").GetProperty("after")
                .GetProperty("port").GetInt32());
        var certificateEvent = items.Single(item =>
            item.GetProperty("eventType").GetString() == "security.certificate.imported");
        Assert.Equal(
            "deployment",
            certificateEvent.GetProperty("category").GetString());
        Assert.False(string.IsNullOrWhiteSpace(
            certificateEvent.GetProperty("target").GetProperty("id").GetString()));
        Assert.DoesNotContain(
            "PRIVATE KEY",
            certificateEvent.GetProperty("metadata").GetRawText(),
            StringComparison.Ordinal);

        var adminToken = await CreateTokenAsync(owner, csrf, ["admin"]);
        using var adminClient = Client(server);
        adminClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", adminToken);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await adminClient.GetAsync("/api/audit/events")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await adminClient.GetAsync("/api/audit/integrity")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await adminClient.PostAsJsonAsync(
                "/api/auth/tokens",
                new { name = "escalate", scopes = new[] { "audit-admin" } })).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await adminClient.PostAsJsonAsync(
                "/api/auth/pairing-codes",
                new { scopes = new[] { "audit-read" }, deviceName = "escalate" })).StatusCode);

        var readToken = await CreateTokenAsync(owner, csrf, ["audit-read"]);
        using var readClient = Client(server);
        readClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", readToken);
        using var readQuery = await readClient.GetAsync("/api/audit/events?limit=200");
        Assert.Equal(HttpStatusCode.OK, readQuery.StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await readClient.GetAsync("/api/audit/events?limit=201")).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await readClient.GetAsync("/api/audit/integrity")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await readClient.GetAsync("/api/audit/export")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await readClient.PostAsJsonAsync(
                "/api/audit/retention/purge",
                new { before = DateTimeOffset.UtcNow.AddDays(-1) })).StatusCode);

        var exportToken = await CreateTokenAsync(owner, csrf, ["audit-export"]);
        using var exportClient = Client(server);
        exportClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", exportToken);
        using var export = await exportClient.GetAsync("/api/audit/export");
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        var lines = (await export.Content.ReadAsStringAsync())
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(lines, line => line.Contains("project.created", StringComparison.Ordinal));

        var auditAdminToken = await CreateTokenAsync(owner, csrf, ["audit-admin"]);
        using var auditAdmin = Client(server);
        auditAdmin.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auditAdminToken);
        using var purge = await auditAdmin.PostAsJsonAsync(
            "/api/audit/retention/purge",
            new { before = DateTimeOffset.UtcNow.AddDays(-1) });
        Assert.Equal(HttpStatusCode.OK, purge.StatusCode);

        using var anonymous = Client(server);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync("/api/workflows")).StatusCode);
        var denied = await owner.GetStringAsync(
            "/api/audit/events?eventType=auth.request.denied");
        using var deniedDoc = JsonDocument.Parse(denied);
        Assert.True(deniedDoc.RootElement.GetProperty("count").GetInt32() >= 1);

        var auditPath = System.IO.Path.Combine(data.Path, "audit.db");
        File.Move(auditPath, auditPath + ".bak");
        Directory.CreateDirectory(auditPath);
        using var deniedMutation = new HttpRequestMessage(HttpMethod.Post, "/api/projects")
        {
            Content = JsonContent.Create(new { name = "Must not exist" }),
        };
        deniedMutation.Headers.Add("X-CSRF-Token", csrf);
        using var refused = await owner.SendAsync(deniedMutation);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.Contains(
            "audit store is not available",
            await refused.Content.ReadAsStringAsync(),
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            (await owner.GetStringAsync("/api/projects?includeArchived=true")),
            "Must not exist",
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Audit_server_returns_503_when_the_database_is_corrupt()
    {
        using var data = new TempDirectory();
        await using var audit = await AuditServer.StartAsync(data.Path);
        using var client = new HttpClient { BaseAddress = audit.BaseAddress };
        var database = System.IO.Path.Combine(data.Path, "audit.db");
        File.Move(database, database + ".bak");
        await File.WriteAllTextAsync(database, "not a sqlite database");
        using var response = await GetAsync(
            client,
            "/v1/events",
            audit.Tokens.ReaderToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains(
            "audit_unavailable",
            await response.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Audit_cli_verifies_backs_up_and_restores()
    {
        using var data = new TempDirectory();
        var store = new AuditStore(Path.Combine(data.Path, "audit.db"));
        store.Append(
            Submission("project.created", "projects", "create"),
            AuditService.HostProducer,
            out _);

        using var verifyOutput = new StringWriter();
        var verifyCode = await Application.RunAsync(
            ["audit", "verify", "--data", data.Path],
            verifyOutput,
            new StringWriter());
        Assert.Equal(0, verifyCode);
        Assert.Contains("valid", verifyOutput.ToString(), StringComparison.Ordinal);

        var backup = Path.Combine(data.Path, "backup.ndjson");
        using var backupOutput = new StringWriter();
        var backupCode = await Application.RunAsync(
            ["audit", "backup", "--to", backup, "--data", data.Path],
            backupOutput,
            new StringWriter());
        Assert.Equal(0, backupCode);
        Assert.True(File.Exists(backup));

        using var restoreOutput = new StringWriter();
        var restoreCode = await Application.RunAsync(
            ["audit", "restore", backup, "--data", data.Path, "--force"],
            restoreOutput,
            new StringWriter());
        Assert.Equal(0, restoreCode);
        Assert.Contains("verified", restoreOutput.ToString(), StringComparison.Ordinal);

        using var corrupt = new TempDirectory();
        await File.WriteAllTextAsync(
            Path.Combine(corrupt.Path, "audit.db"),
            "not a sqlite database");
        using var corruptOutput = new StringWriter();
        using var corruptError = new StringWriter();
        var corruptCode = await Application.RunAsync(
            ["audit", "verify", "--data", corrupt.Path],
            corruptOutput,
            corruptError);
        Assert.Equal(3, corruptCode);
        Assert.NotEqual(string.Empty, corruptError.ToString());
    }

    [Fact]
    public void Host_audit_trail_spools_and_replays_when_the_store_fails()
    {
        using var data = new TempDirectory();
        var database = Path.Combine(data.Path, "audit.db");
        var store = new AuditStore(database);
        var service = new AuditService(store);
        var trail = new AuditTrail(service, data.Path);
        File.Move(database, database + ".bak");
        Directory.CreateDirectory(database);
        var submission = Submission("project.updated", "projects", "update") with
        {
            EventId = null,
            Metadata = JsonSerializer.SerializeToElement(
                new { privateKey = "spool-private-secret", safe = "kept" },
                AuditContract.Json),
        };
        trail.Record(submission);
        var outbox = Path.Combine(data.Path, "audit-outbox.ndjson");
        Assert.True(File.Exists(outbox));
        var outboxText = File.ReadAllText(outbox);
        Assert.Contains("project.updated", outboxText, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", outboxText, StringComparison.Ordinal);
        Assert.DoesNotContain("spool-private-secret", outboxText, StringComparison.Ordinal);

        Directory.Delete(database);
        File.Move(database + ".bak", database);
        trail.Attach(service);
        Assert.False(File.Exists(outbox));
        var report = store.VerifyIntegrity();
        Assert.True(report.Valid, report.Failure);
        Assert.Equal(1, report.EventsChecked);
        var replayed = store.Query(new AuditQuery()).Items.Single();
        Assert.Equal("project.updated", replayed.EventType);
        Assert.DoesNotContain(
            "spool-private-secret",
            replayed.Metadata.GetRawText(),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Outbox_replay_quarantines_invalid_lines()
    {
        using var data = new TempDirectory();
        var database = Path.Combine(data.Path, "audit.db");
        var store = new AuditStore(database);
        var service = new AuditService(store);
        var trail = new AuditTrail(service, data.Path);
        var outbox = Path.Combine(data.Path, "audit-outbox.ndjson");
        File.WriteAllText(outbox, "not-json" + Environment.NewLine);

        trail.Attach(service);

        Assert.False(File.Exists(outbox));
        var invalid = Path.Combine(data.Path, "audit-outbox.ndjson.invalid");
        Assert.True(File.Exists(invalid));
        Assert.Contains("not-json", File.ReadAllText(invalid), StringComparison.Ordinal);
        Assert.Equal(0, store.Query(new AuditQuery()).Count);
    }

    [Fact]
    public async Task Host_producer_token_is_rotated_on_restart()
    {
        using var data = new TempDirectory();
        string oldToken;
        await using (var first = await AuditServer.StartAsync(data.Path))
        {
            oldToken = first.Tokens.ProducerToken;
        }

        await using var second = await AuditServer.StartAsync(data.Path);
        using var client = new HttpClient { BaseAddress = second.BaseAddress };
        var eventJson = JsonSerializer.Serialize(
            Submission("project.created", "projects", "create"),
            AuditContract.Json);
        using var oldResponse = await PostAsync(
            client,
            "/v1/events/preflight",
            oldToken,
            eventJson);
        Assert.Equal(HttpStatusCode.Unauthorized, oldResponse.StatusCode);
        using var newResponse = await PostAsync(
            client,
            "/v1/events/preflight",
            second.Tokens.ProducerToken,
            eventJson);
        Assert.Equal(HttpStatusCode.NoContent, newResponse.StatusCode);
    }

    [Fact]
    public void Long_auth_inputs_are_bounded_before_the_audit_event()
    {
        using var data = new TempDirectory();
        var store = new AuditStore(Path.Combine(data.Path, "audit.db"));
        var trail = new AuditTrail(new AuditService(store));
        var log = new AuthEventLog(data.Path, audit: trail);
        log.Write(
            "login",
            "success",
            new string('a', 300),
            deviceId: new string('b', 300),
            remoteAddress: new string('c', 300));
        log.Write(
            "token_create",
            "success",
            new string('d', 300),
            detail: new string('e', 1300));

        var events = store.Query(new AuditQuery()).Items;
        Assert.Equal(2, events.Count);
        var login = events.Single(item => item.EventType == "auth.login");
        Assert.Equal(128, login.Actor.Name.Length);
        Assert.Equal(128, login.Source.Client!.Length);
        Assert.Equal(128, login.Source.RemoteAddress!.Length);
        var token = events.Single(item => item.EventType == "auth.token.created");
        Assert.Equal(128, token.Actor.Name.Length);
        Assert.True(token.Metadata.GetProperty("name").GetString()!.Length <= 1024);
    }

    [Fact]
    public void Host_audit_trail_throws_when_store_and_outbox_fail()
    {
        using var data = new TempDirectory();
        var database = Path.Combine(data.Path, "audit.db");
        var trail = new AuditTrail(new AuditService(new AuditStore(database)), data.Path);
        Directory.CreateDirectory(Path.Combine(data.Path, "audit-outbox.ndjson"));
        File.Move(database, database + ".bak");
        Directory.CreateDirectory(database);
        Assert.Throws<AuditUnavailableException>(
            () => trail.Record(Submission("project.updated", "projects", "update")));
    }

    [Fact]
    public void Rollback_helpers_restore_project_security_and_tls_state()
    {
        using var data = new TempDirectory();
        var projects = new ProjectStore(Path.Combine(data.Path, "runs.db"));
        var project = projects.Create("before", "description");
        projects.SetStatus(project.ProjectId, "archived");
        Assert.Equal("archived", projects.Get(project.ProjectId)!.Status);
        projects.RestoreForAuditRollback(project);
        Assert.Equal("active", projects.Get(project.ProjectId)!.Status);
        projects.DeleteForAuditRollback(project.ProjectId);
        Assert.Null(projects.Get(project.ProjectId));

        var security = new SecurityStore(Path.Combine(data.Path, "app.db"));
        var now = DateTimeOffset.UtcNow;
        var token = new TokenRecord(
            "tok_rollback", "rollback", "prefix", [], now, null, null, null);
        security.CreateToken(token, "token-hash");
        Assert.True(security.RevokeToken(token.TokenId));
        security.RestoreToken(token.TokenId);
        Assert.Null(security.ListTokens()
            .Single(item => item.TokenId == token.TokenId).RevokedAt);
        security.DeleteToken(token.TokenId);
        Assert.DoesNotContain(
            security.ListTokens(),
            item => item.TokenId == token.TokenId);

        var session = new SessionRecord(
            "session-hash", "device", [], null, "device", now,
            now.AddHours(1), null);
        security.CreateSession(session);
        Assert.True(security.RevokeSession(session.IdHash));
        security.RestoreSession(session.IdHash);
        Assert.NotNull(security.FindSession(session.IdHash, now));

        var pairing = new PairingCodeRecord(
            "pairing-hash", [], "device", now, now.AddMinutes(10), null);
        security.CreatePairingCode(pairing);
        security.DeletePairingCode(pairing.CodeHash);
        Assert.Null(security.FindPairingCode(pairing.CodeHash, now, use: false));
        security.CreatePairingCode(pairing);
        Assert.NotNull(security.FindPairingCode(pairing.CodeHash, now, use: true));
        security.RestorePairingCode(pairing.CodeHash);
        Assert.NotNull(security.FindPairingCode(pairing.CodeHash, now, use: false));

        var tls = new TlsSettingsService(data.Path, SecurityMode.Network, "127.0.0.1");
        var empty = tls.Snapshot();
        var certDirectory = Path.Combine(data.Path, "certs");
        Directory.CreateDirectory(certDirectory);
        File.WriteAllText(Path.Combine(certDirectory, "host.crt"), "temporary");
        tls.Restore(empty);
        Assert.False(File.Exists(Path.Combine(certDirectory, "host.crt")));
    }

    [Fact]
    public async Task Audit_backup_refuses_a_missing_database()
    {
        using var data = new TempDirectory();
        var backup = Path.Combine(data.Path, "backup.db");
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await Application.RunAsync(
            ["audit", "backup", "--to", backup, "--data", data.Path],
            output,
            error);
        Assert.Equal(3, code);
        Assert.False(File.Exists(backup));
        Assert.False(File.Exists(Path.Combine(data.Path, "audit.db")));
    }

    [Fact]
    public void Mandatory_auth_audit_failure_is_not_silent()
    {
        using var data = new TempDirectory();
        var databasePath = Path.Combine(data.Path, "audit.db");
        var trail = new AuditTrail(new AuditService(new AuditStore(databasePath)));
        var log = new AuthEventLog(data.Path, audit: trail);
        File.Move(databasePath, databasePath + ".bak");
        Directory.CreateDirectory(databasePath);
        Assert.Throws<AuditUnavailableException>(
            () => log.Write("login", "success", "owner"));
        log.Write("logout", "success", "owner");
    }

    private static AuditEventSubmission Submission(
        string eventType,
        string category,
        string action,
        string service = AuditService.HostProducer) =>
        new(
            AuditContract.SchemaVersion,
            "aud_" + Guid.NewGuid().ToString("N"),
            eventType,
            category,
            DateTimeOffset.UtcNow,
            "success",
            "info",
            new AuditActorRef("human", null, "owner"),
            null,
            new AuditTargetRef("project", "proj_1"),
            action,
            null,
            JsonSerializer.SerializeToElement(
                new { name = "Audited project" },
                AuditContract.Json),
            new AuditSourceRef(service));

    private static async Task<HttpResponseMessage> PostAsync(
        HttpClient client,
        string path,
        string token,
        string json)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> GetAsync(
        HttpClient client,
        string path,
        string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static WebCommandOptions NetworkOptions(string data) => new()
    {
        Host = "127.0.0.1",
        Port = 0,
        Mode = SecurityMode.Network,
        DataDirectory = data,
        WorkflowsDirectory = RepositoryPath("workflows"),
        UiDirectory = Path.Combine(data, "no-ui"),
    };

    private static async Task SetupOwnerAsync(string data)
    {
        await using var local = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
        });
        using var client = local.CreateClient();
        var response = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new
            {
                token = local.SetupToken,
                name = "owner",
                password = "correct horse battery",
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static Task<WebServerHandle> StartNetworkAsync(string data) =>
        new WebCommand().StartAsync(NetworkOptions(data) with { CreateCertificate = true });

    private static HttpClient Client(WebServerHandle server)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(
                        new System.Security.Cryptography.X509Certificates.X509Certificate2(
                            certificate)),
                    server.Fingerprint,
                    StringComparison.Ordinal),
        };
        return new HttpClient(handler) { BaseAddress = server.BaseAddress };
    }

    private static async Task<(HttpResponseMessage Response, string Csrf)> LoginAsync(
        HttpClient client)
    {
        var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { name = "owner", password = "correct horse battery" });
        var cookie = response.Headers
            .GetValues("Set-Cookie")
            .SelectMany(value => value.Split(','))
            .First(value => value.TrimStart().StartsWith(
                $"{SecurityService.CsrfCookie}=",
                StringComparison.Ordinal));
        var pair = cookie.TrimStart().Split(';')[0];
        return (response, pair[(pair.IndexOf('=') + 1)..]);
    }

    private static async Task<string> CreateTokenAsync(
        HttpClient owner,
        string csrf,
        string[] scopes)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/tokens")
        {
            Content = JsonContent.Create(new { name = "audit-test", scopes }),
        };
        request.Headers.Add("X-CSRF-Token", csrf);
        var response = await owner.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("token").GetString()!;
    }

    private static string RepositoryPath(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(
            directory?.FullName
                ?? throw new InvalidOperationException("Repository root was not found."),
            relative);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-audit-" + Guid.NewGuid().ToString("N"));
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
        }
    }
}
