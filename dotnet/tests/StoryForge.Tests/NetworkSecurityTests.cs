using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Users;

namespace StoryForge.Tests;

public sealed class NetworkSecurityTests
{
    [Fact]
    public async Task Network_mode_refuses_to_start_without_an_owner()
    {
        using var data = new TempDirectory();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => new WebCommand().StartAsync(NetworkOptions(data.Path)));
    }

    [Fact]
    public async Task Setup_needs_the_one_time_token()
    {
        using var data = new TempDirectory();
        await using var local = await StartLocalAsync(data.Path);
        using var client = local.CreateClient();

        var empty = await client.PostAsJsonAsync("/api/auth/setup", new { });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);

        var wrong = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new { token = "not-the-token", name = "owner", password = "correct horse battery" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);

        var ok = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new { token = local.SetupToken, name = "owner", password = "correct horse battery" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        var again = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new { token = local.SetupToken, name = "owner", password = "correct horse battery" });
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
    }

    [Fact]
    public async Task An_unauthenticated_client_is_refused()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var client = Client(server);

        var response = await client.GetAsync("/api/workflows");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Public_readiness_summary_needs_no_session_but_full_checks_need_read()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var anonymous = Client(server);

        using var summary = await anonymous.GetAsync("/api/health/ready/summary");
        Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
        var raw = await summary.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(raw);
        var property = Assert.Single(document.RootElement.EnumerateObject());
        Assert.Equal("status", property.Name);
        var status = property.Value.GetString();
        Assert.True(status is "ready" or "degraded");
        Assert.DoesNotContain("checks", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(data.Path, raw, StringComparison.OrdinalIgnoreCase);

        using var fullAnonymous = await anonymous.GetAsync("/api/health/ready");
        Assert.Equal(HttpStatusCode.Unauthorized, fullAnonymous.StatusCode);

        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner);
        using var fullOwner = await owner.GetAsync("/api/health/ready");
        Assert.Equal(HttpStatusCode.OK, fullOwner.StatusCode);
        using var fullDocument = JsonDocument.Parse(
            await fullOwner.Content.ReadAsStringAsync());
        Assert.True(
            fullDocument.RootElement.GetProperty("checks").GetArrayLength() > 0);

        var runToken = await CreateTokenAsync(owner, csrf, ["run"]);
        using var runner = Client(server);
        runner.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", runToken);
        using var fullWithoutRead = await runner.GetAsync("/api/health/ready");
        Assert.Equal(HttpStatusCode.Forbidden, fullWithoutRead.StatusCode);
    }

    [Fact]
    public async Task Mixed_case_api_paths_are_gated()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var client = Client(server);

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await client.GetAsync("/API/workflows")).StatusCode);

        using var create = new HttpRequestMessage(HttpMethod.Post, "/API/auth/tokens")
        {
            Content = JsonContent.Create(new { name = "audit", scopes = new[] { "admin" } }),
        };
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(create)).StatusCode);
    }

    [Fact]
    public async Task An_empty_login_body_is_a_bad_request()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var client = Client(server);

        var response = await client.PostAsJsonAsync("/api/auth/login", new { });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Any_bind_certificate_covers_the_advertised_host()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await new WebCommand().StartAsync(
            NetworkOptions(data.Path) with { Host = "0.0.0.0", CreateCertificate = true });

        var password = File
            .ReadAllText(Path.Combine(data.Path, "certs", "host.pfx.password"))
            .Trim();
        using var certificate = new System.Security.Cryptography.X509Certificates.X509Certificate2(
            Path.Combine(data.Path, "certs", "host.pfx"),
            password);
        var san = certificate.Extensions
            .OfType<System.Security.Cryptography.X509Certificates.X509SubjectAlternativeNameExtension>()
            .Single();

        var advertised = IPAddress.Parse(server.BaseAddress.Host);
        Assert.Contains(san.EnumerateIPAddresses(), address => address.Equals(advertised));
        Assert.Contains(
            Environment.MachineName,
            san.EnumerateDnsNames(),
            StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Create_cert_reuses_an_existing_certificate()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);

        string first;
        await using (var start = await StartNetworkAsync(data.Path))
        {
            first = start.Fingerprint!;
        }

        await using var again = await StartNetworkAsync(data.Path);
        Assert.Equal(first, again.Fingerprint);
    }

    [Fact]
    public async Task Login_sets_a_session_and_logout_revokes_it()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var client = Client(server);

        var (login, csrf) = await LoginAsync(client);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        Assert.Equal(
            HttpStatusCode.OK,
            (await client.GetAsync("/api/workflows")).StatusCode);

        using var logout = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        logout.Headers.Add("X-CSRF-Token", csrf);
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(logout)).StatusCode);

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await client.GetAsync("/api/workflows")).StatusCode);
    }

    [Fact]
    public async Task An_unsafe_request_needs_csrf()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var client = Client(server);
        var (_, csrf) = await LoginAsync(client);

        using var missing = new HttpRequestMessage(HttpMethod.Post, "/api/runs/missing/cancel");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(missing)).StatusCode);

        using var present = new HttpRequestMessage(HttpMethod.Post, "/api/runs/missing/cancel");
        present.Headers.Add("X-CSRF-Token", csrf);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(present)).StatusCode);
    }

    [Fact]
    public async Task Provider_credential_needs_csrf_and_admin_scope()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner);
        const string secret = "sk-network-secret";

        using var missing = new HttpRequestMessage(
            HttpMethod.Put,
            "/api/settings/providers/local-fake/credential")
        {
            Content = JsonContent.Create(new { apiKey = secret }),
        };
        var refused = await owner.SendAsync(missing);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.DoesNotContain(
            secret,
            await refused.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);

        var readToken = await CreateTokenAsync(owner, csrf, ["read"]);
        using var reader = Client(server);
        reader.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", readToken);
        using var scoped = new HttpRequestMessage(
            HttpMethod.Put,
            "/api/settings/providers/local-fake/credential")
        {
            Content = JsonContent.Create(new { apiKey = secret }),
        };
        var forbidden = await reader.SendAsync(scoped);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.DoesNotContain(
            secret,
            await forbidden.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);

        using var invalid = new HttpRequestMessage(
            HttpMethod.Put,
            "/api/settings/providers/local-fake/credential")
        {
            Content = JsonContent.Create(new { }),
        };
        invalid.Headers.Add("X-CSRF-Token", csrf);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.SendAsync(invalid)).StatusCode);
    }

    [Fact]
    public async Task A_paired_device_needs_csrf_and_a_bearer_token_does_not()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner);

        using var create = new HttpRequestMessage(HttpMethod.Post, "/api/auth/pairing-codes")
        {
            Content = JsonContent.Create(
                new { scopes = new[] { "read", "run" }, deviceName = "tablet" }),
        };
        create.Headers.Add("X-CSRF-Token", csrf);
        var created = await owner.SendAsync(create);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var grant = await created.Content.ReadFromJsonAsync<PairingResponse>();
        Assert.NotNull(grant);

        using var device = Client(server, allowRedirect: false);
        var paired = await device.PostAsync(
            "/pair",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["code"] = grant!.Code,
                ["deviceName"] = "tablet",
            }));
        Assert.Equal(HttpStatusCode.Found, paired.StatusCode);
        var deviceCsrf = ReadCsrf(paired);

        using var missing = new HttpRequestMessage(HttpMethod.Post, "/api/runs/missing/cancel");
        Assert.Equal(HttpStatusCode.Forbidden, (await device.SendAsync(missing)).StatusCode);

        using var wrong = new HttpRequestMessage(HttpMethod.Post, "/api/runs/missing/cancel");
        wrong.Headers.Add("X-CSRF-Token", "wrong-token");
        Assert.Equal(HttpStatusCode.Forbidden, (await device.SendAsync(wrong)).StatusCode);

        // CSRF and scope pass, so the missing run reaches the handler as a 404.
        using var valid = new HttpRequestMessage(HttpMethod.Post, "/api/runs/missing/cancel");
        valid.Headers.Add("X-CSRF-Token", deviceCsrf);
        Assert.Equal(HttpStatusCode.NotFound, (await device.SendAsync(valid)).StatusCode);

        // A bearer token has no session cookie and still needs no CSRF token.
        var runToken = await CreateTokenAsync(owner, csrf, ["run"]);
        using var bearer = Client(server);
        bearer.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", runToken);
        using var tokenCancel = new HttpRequestMessage(HttpMethod.Post, "/api/runs/missing/cancel");
        Assert.Equal(HttpStatusCode.NotFound, (await bearer.SendAsync(tokenCancel)).StatusCode);
    }

    [Fact]
    public async Task A_wrong_origin_is_refused()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var client = Client(server);
        var (_, csrf) = await LoginAsync(client);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/runs/missing/cancel");
        request.Headers.Add("Origin", "https://attacker.example");
        request.Headers.Add("X-CSRF-Token", csrf);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task A_client_that_does_not_trust_the_certificate_is_refused()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var client = Client(server, trustCertificate: false);

        await Assert.ThrowsAsync<HttpRequestException>(
            () => client.GetAsync("/api/workflows"));
    }

    [Fact]
    public async Task Pairing_creates_a_limited_device_session_that_can_be_revoked()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner);

        using var create = new HttpRequestMessage(HttpMethod.Post, "/api/auth/pairing-codes")
        {
            Content = JsonContent.Create(new { scopes = new[] { "read", "run" }, deviceName = "tablet" }),
        };
        create.Headers.Add("X-CSRF-Token", csrf);
        var created = await owner.SendAsync(create);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var grant = await created.Content.ReadFromJsonAsync<PairingResponse>();
        Assert.NotNull(grant);
        Assert.False(string.IsNullOrWhiteSpace(grant!.Code));

        using var device = Client(server, allowRedirect: false);
        var page = await device.GetAsync($"/pair?code={grant.Code}");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var pageText = await page.Content.ReadAsStringAsync();
        Assert.Contains("Pair a device", pageText, StringComparison.Ordinal);
        Assert.Contains("Confirm this device", pageText, StringComparison.Ordinal);
        Assert.DoesNotContain("must approve", pageText, StringComparison.Ordinal);

        var paired = await device.PostAsync(
            "/pair",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["code"] = grant.Code,
                ["deviceName"] = "tablet",
            }));
        Assert.Equal(HttpStatusCode.Found, paired.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await device.GetAsync("/api/workflows")).StatusCode);

        // A device session has read and run, not admin.
        using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, "/api/auth/tokens")
        {
            Content = JsonContent.Create(new { name = "cli", scopes = new[] { "read" } }),
        };
        tokenRequest.Headers.Add("X-CSRF-Token", ReadCsrf(paired));
        Assert.Equal(HttpStatusCode.Forbidden, (await device.SendAsync(tokenRequest)).StatusCode);

        var devices = await owner.GetFromJsonAsync<DeviceResponse[]>("/api/auth/devices");
        Assert.NotNull(devices);
        var tablet = Assert.Single(devices!, item => item.Actor == "tablet");
        using var revoke = new HttpRequestMessage(
            HttpMethod.Delete,
            $"/api/auth/devices/{tablet.Id}");
        revoke.Headers.Add("X-CSRF-Token", csrf);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.SendAsync(revoke)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await device.GetAsync("/api/workflows")).StatusCode);
    }

    [Fact]
    public async Task Pairing_page_shows_scopes_and_refuses_a_mismatched_fingerprint()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner);

        using var create = new HttpRequestMessage(HttpMethod.Post, "/api/auth/pairing-codes")
        {
            Content = JsonContent.Create(
                new { scopes = new[] { "read", "run" }, deviceName = "tablet" }),
        };
        create.Headers.Add("X-CSRF-Token", csrf);
        var created = await owner.SendAsync(create);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var grant = await created.Content.ReadFromJsonAsync<PairingResponse>();
        Assert.NotNull(grant);
        Assert.False(string.IsNullOrWhiteSpace(grant!.Fingerprint));

        using var device = Client(server, allowRedirect: false);
        var mismatch = await device.GetAsync(
            $"/pair?code={grant.Code}&fingerprint=not-the-host");
        Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);
        var mismatchText = await mismatch.Content.ReadAsStringAsync();
        Assert.Contains("does not match", mismatchText, StringComparison.Ordinal);
        Assert.DoesNotContain("<form", mismatchText, StringComparison.Ordinal);

        var page = await device.GetAsync(
            $"/pair?code={grant.Code}&fingerprint={Uri.EscapeDataString(grant.Fingerprint)}");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var pageText = await page.Content.ReadAsStringAsync();
        Assert.Contains(grant.Fingerprint, pageText, StringComparison.Ordinal);
        Assert.Contains("read, run", pageText, StringComparison.Ordinal);
        Assert.Contains("Start and cancel runs.", pageText, StringComparison.Ordinal);

        var wrongPost = await device.PostAsync(
            "/pair",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["code"] = grant.Code,
                ["deviceName"] = "tablet",
                ["fingerprint"] = "not-the-host",
            }));
        Assert.Equal(HttpStatusCode.BadRequest, wrongPost.StatusCode);

        var paired = await device.PostAsync(
            "/pair",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["code"] = grant.Code,
                ["deviceName"] = "tablet",
                ["fingerprint"] = grant.Fingerprint,
            }));
        Assert.Equal(HttpStatusCode.Found, paired.StatusCode);
    }

    [Fact]
    public async Task A_paired_device_with_approve_can_decide_a_run()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner);

        using var create = new HttpRequestMessage(HttpMethod.Post, "/api/auth/pairing-codes")
        {
            Content = JsonContent.Create(
                new { scopes = new[] { "read", "run", "approve" }, deviceName = "tablet" }),
        };
        create.Headers.Add("X-CSRF-Token", csrf);
        var created = await owner.SendAsync(create);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var grant = await created.Content.ReadFromJsonAsync<PairingResponse>();
        Assert.NotNull(grant);

        using var device = Client(server, allowRedirect: false);
        var paired = await device.PostAsync(
            "/pair",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["code"] = grant!.Code,
                ["deviceName"] = "tablet",
            }));
        Assert.Equal(HttpStatusCode.Found, paired.StatusCode);

        using var decision = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/runs/missing/steps/review/decision")
        {
            Content = JsonContent.Create(new { decision = "approved" }),
        };
        decision.Headers.Add("X-CSRF-Token", ReadCsrf(paired));
        var allowed = await device.SendAsync(decision);

        // The approve scope passes, so the request reaches the handler and the
        // missing run is a 404. A 401/403 here would mean the device could not decide.
        Assert.Equal(HttpStatusCode.NotFound, allowed.StatusCode);
    }

    [Fact]
    public async Task An_expired_session_is_refused()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);

        var raw = "expired-token";
        var store = new SecurityStore(Path.Combine(data.Path, "app.db"));
        var now = DateTimeOffset.UtcNow;
        store.CreateSession(new SessionRecord(
            PasswordHash.Hash(raw),
            "owner",
            ["read", "run", "admin"],
            null,
            "owner",
            now.AddHours(-13),
            now.AddHours(-1),
            null));

        using var client = Client(server);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/workflows");
        request.Headers.Add("Cookie", $"{SecurityService.SessionCookie}={raw}");

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Five_bad_logins_lock_the_address()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var client = Client(server);

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var response = await client.PostAsJsonAsync(
                "/api/auth/login",
                new { name = "owner", password = "wrong-password" });
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        var locked = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { name = "owner", password = "wrong-password" });
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
        Assert.Contains(
            "Too many",
            await locked.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Viewer_success_does_not_clear_owner_failed_login_lockout()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        CreateUser(data.Path, "viewer", "viewer password 12345");
        await using var server = await StartNetworkAsync(data.Path);
        using var client = Client(server);

        for (var attempt = 0; attempt < 4; attempt++)
        {
            using var failed = await client.PostAsJsonAsync(
                "/api/auth/login",
                new { name = "owner", password = "wrong-password" });
            Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        }

        using (var viewerLogin = await client.PostAsJsonAsync(
                   "/api/auth/login",
                   new { name = "viewer", password = "viewer password 12345" }))
        {
            Assert.Equal(HttpStatusCode.OK, viewerLogin.StatusCode);
        }

        var limiter = new LoginLimiter(data.Path, "login");
        Assert.Equal(4, limiter.FailureCount("account|owner|127.0.0.1"));
        Assert.Equal(0, limiter.FailureCount("account|viewer|127.0.0.1"));
        Assert.Equal(4, limiter.FailureCount("address|127.0.0.1"));

        using (var ownerFailedAgain = await client.PostAsJsonAsync(
                   "/api/auth/login",
                   new { name = "owner", password = "wrong-password" }))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, ownerFailedAgain.StatusCode);
            Assert.Contains(
                "wrong",
                await ownerFailedAgain.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        using var locked = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { name = "owner", password = "wrong-password" });
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
        Assert.Contains(
            "Too many",
            await locked.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Successful_login_clears_matching_account_bucket_but_not_address_bucket()
    {
        using var data = new TempDirectory();
        var security = new SecurityService(
            SecurityMode.LocalOwner,
            data.Path,
            "127.0.0.1",
            null,
            null,
            false);
        Assert.Null(security.TrySetup(
            security.SetupToken!, "owner", "correct horse battery", isLoopback: true));
        var (salt, hash) = PasswordHash.Create("viewer password 12345");
        security.Store.CreateUserAccount("Viewer", "viewer", salt, hash);

        for (var attempt = 0; attempt < 4; attempt++)
        {
            var (failedGrant, failedError) = security.Login(
                "viewer", "wrong-password", "10.0.0.1");
            Assert.Null(failedGrant);
            Assert.Equal("The name or password is wrong.", failedError);
        }

        var limiter = new LoginLimiter(data.Path, "login");
        Assert.Equal(4, limiter.FailureCount("account|viewer|10.0.0.1"));
        Assert.Equal(4, limiter.FailureCount("address|10.0.0.1"));

        var (grant, error) = security.Login(
            "viewer", "viewer password 12345", "10.0.0.1");
        Assert.NotNull(grant);
        Assert.Null(error);
        Assert.Equal(0, limiter.FailureCount("account|viewer|10.0.0.1"));
        Assert.Equal(4, limiter.FailureCount("address|10.0.0.1"));
    }

    [Fact]
    public void Login_failures_verify_one_password_hash_and_share_the_same_error()
    {
        using var data = new TempDirectory();
        var verifications = new List<(string Salt, string Hash)>();
        var security = new SecurityService(
            SecurityMode.LocalOwner,
            data.Path,
            "127.0.0.1",
            null,
            null,
            false,
            verifyPassword: (password, salt, hash) =>
            {
                verifications.Add((salt, hash));
                return PasswordHash.Verify(password, salt, hash);
            });
        Assert.Null(security.TrySetup(
            security.SetupToken!, "owner", "correct horse battery", isLoopback: true));
        var owner = security.Store.GetOwner()!;
        var (viewerSalt, viewerHash) = PasswordHash.Create("viewer password 12345");
        security.Store.CreateUserAccount("Viewer", "viewer", viewerSalt, viewerHash);
        var (inactiveSalt, inactiveHash) = PasswordHash.Create("inactive password 12345");
        var inactive = security.Store.CreateUserAccount(
            "Inactive", "inactive", inactiveSalt, inactiveHash);
        DisableUser(data.Path, inactive.UserId);

        var errors = new List<string?>();
        var (grant, error) = security.Login("missing", "wrong-password", "127.0.0.1");
        Assert.Null(grant);
        errors.Add(error);
        var unknownVerification = Assert.Single(verifications);
        Assert.Equal(SecurityService.DummyPasswordSalt, unknownVerification.Salt);
        Assert.Equal(SecurityService.DummyPasswordHash, unknownVerification.Hash);

        verifications.Clear();
        (grant, error) = security.Login(
            "inactive", "inactive password 12345", "127.0.0.1");
        Assert.Null(grant);
        errors.Add(error);
        Assert.Equal(
            (inactiveSalt, inactiveHash),
            Assert.Single(verifications));

        verifications.Clear();
        (grant, error) = security.Login("owner", "wrong-password", "127.0.0.1");
        Assert.Null(grant);
        errors.Add(error);
        Assert.Equal((owner.Salt, owner.Hash), Assert.Single(verifications));

        Assert.All(
            errors,
            value => Assert.Equal("The name or password is wrong.", value));
    }

    [Fact]
    public async Task Login_failure_response_is_same_for_unknown_inactive_and_wrong_password()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        var (inactiveSalt, inactiveHash) = PasswordHash.Create("inactive password 12345");
        var inactive = new SecurityStore(Path.Combine(data.Path, "app.db"))
            .CreateUserAccount("Inactive", "inactive", inactiveSalt, inactiveHash);
        DisableUser(data.Path, inactive.UserId);
        await using var server = await StartNetworkAsync(data.Path);
        using var client = Client(server);

        async Task<string> FailAsync(string name, string password)
        {
            using var response = await client.PostAsJsonAsync(
                "/api/auth/login",
                new { name, password });
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(text);
            Assert.Single(document.RootElement.EnumerateObject());
            Assert.Equal(
                "The name or password is wrong.",
                document.RootElement.GetProperty("error").GetString());
            return text;
        }

        var unknown = await FailAsync("missing", "wrong password 12345");
        var inactiveBody = await FailAsync("inactive", "inactive password 12345");
        var existing = await FailAsync("owner", "wrong password 12345");

        Assert.Equal(unknown, inactiveBody);
        Assert.Equal(unknown, existing);
    }

    [Fact]
    public async Task Five_bad_pairing_posts_lock_the_address()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var client = Client(server);

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var response = await client.PostAsync(
                "/pair",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["code"] = "wrong-code",
                    ["deviceName"] = "tablet",
                }));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains(
                "invalid",
                await response.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        var locked = await client.PostAsync(
            "/pair",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["code"] = "wrong-code",
                ["deviceName"] = "tablet",
            }));
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
        Assert.Contains(
            "Too many",
            await locked.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);

        var failures = File.ReadAllLines(Path.Combine(data.Path, "auth.log"))
            .Select(line => JsonDocument.Parse(line).RootElement)
            .Count(element =>
                element.GetProperty("event").GetString() == "pairing"
                && element.GetProperty("result").GetString() == "failure");
        Assert.True(failures >= 5);
    }

    [Fact]
    public async Task Five_bad_pairing_pages_lock_the_address()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var client = Client(server);

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var response = await client.GetAsync("/pair?code=wrong-code");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains(
                "invalid",
                await response.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        var locked = await client.GetAsync("/pair?code=wrong-code");
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
        Assert.Contains(
            "Too many",
            await locked.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);

        var failures = File.ReadAllLines(Path.Combine(data.Path, "auth.log"))
            .Select(line => JsonDocument.Parse(line).RootElement)
            .Count(element =>
                element.GetProperty("event").GetString() == "pairing"
                && element.GetProperty("result").GetString() == "failure");
        Assert.True(failures >= 5);
    }

    [Fact]
    public async Task A_run_token_cannot_decide_a_run()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner);
        var runToken = await CreateTokenAsync(owner, csrf, ["run"]);
        var approveToken = await CreateTokenAsync(owner, csrf, ["approve"]);
        var adminToken = await CreateTokenAsync(owner, csrf, ["admin"]);

        using var denied = await DecideAsync(server, runToken);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        // The scope passes, so the request reaches the handler and the missing
        // run is a 404. A 401/403 here would mean the decision was never checked.
        using var allowed = await DecideAsync(server, approveToken);
        Assert.Equal(HttpStatusCode.NotFound, allowed.StatusCode);
        using var admin = await DecideAsync(server, adminToken);
        Assert.Equal(HttpStatusCode.NotFound, admin.StatusCode);
    }

    [Fact]
    public async Task A_read_token_cannot_change_the_host_certificate()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner);
        var readToken = await CreateTokenAsync(owner, csrf, ["read"]);

        using var client = Client(server);
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", readToken);
        using var response = await client.PostAsync("/api/settings/tls/generate", null);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        using var ca = await client.GetAsync("/api/settings/tls/ca");
        Assert.Equal(HttpStatusCode.Forbidden, ca.StatusCode);

        using var import = await client.PostAsync("/api/settings/tls/import", null);
        Assert.Equal(HttpStatusCode.Forbidden, import.StatusCode);
    }

    [Fact]
    public async Task Read_only_tokens_and_devices_cannot_read_installation_metadata_or_report_full_permissions()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner);

        var installationReads = new[]
        {
            "/api/settings",
            "/api/settings/tls",
            "/api/settings/backups",
            "/api/settings/full-instance-backups",
            "/api/settings/models",
            "/api/diagnostics/occurrences",
        };
        var forbiddenPermissions = new[]
        {
            RbacPermissions.InstallationRead,
            RbacPermissions.InstallationManage,
            RbacPermissions.AuthManage,
            RbacPermissions.WorkflowExecute,
            RbacPermissions.ApprovalReview,
            RbacPermissions.AuditRead,
        };

        void AssertReadOnlyMe(JsonDocument me)
        {
            var permissions = me.RootElement.GetProperty("permissions")
                .EnumerateArray()
                .Select(item => item.GetString()!)
                .ToArray();
            Assert.Contains(RbacPermissions.ProjectRead, permissions);
            Assert.Contains(RbacPermissions.WorkflowRead, permissions);
            Assert.Contains(RbacPermissions.ArtifactRead, permissions);
            Assert.All(
                forbiddenPermissions,
                permission => Assert.DoesNotContain(permission, permissions));
        }

        var readToken = await CreateTokenAsync(owner, csrf, ["read"]);
        using var tokenClient = Client(server);
        tokenClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", readToken);
        foreach (var path in installationReads)
        {
            using var response = await tokenClient.GetAsync(path);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        using var tokenMe = JsonDocument.Parse(
            await tokenClient.GetStringAsync("/api/auth/me"));
        AssertReadOnlyMe(tokenMe);

        using var create = new HttpRequestMessage(HttpMethod.Post, "/api/auth/pairing-codes")
        {
            Content = JsonContent.Create(
                new { scopes = new[] { "read" }, deviceName = "read-tablet" }),
        };
        create.Headers.Add("X-CSRF-Token", csrf);
        using var created = await owner.SendAsync(create);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var grant = await created.Content.ReadFromJsonAsync<PairingResponse>();
        Assert.NotNull(grant);

        using var device = Client(server, allowRedirect: false);
        var paired = await device.PostAsync(
            "/pair",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["code"] = grant!.Code,
                ["deviceName"] = "read-tablet",
            }));
        Assert.Equal(HttpStatusCode.Found, paired.StatusCode);
        foreach (var path in installationReads)
        {
            using var response = await device.GetAsync(path);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        using var deviceMe = JsonDocument.Parse(
            await device.GetStringAsync("/api/auth/me"));
        AssertReadOnlyMe(deviceMe);

        // An admin-scoped token from the installation owner still reads settings.
        var adminToken = await CreateTokenAsync(owner, csrf, ["admin"]);
        using var admin = Client(server);
        admin.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", adminToken);
        using var settings = await admin.GetAsync("/api/settings");
        Assert.Equal(HttpStatusCode.OK, settings.StatusCode);
    }

    [Fact]
    public async Task Archive_and_restore_need_admin_scope()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner);

        using var create = new HttpRequestMessage(HttpMethod.Post, "/api/projects")
        {
            Content = JsonContent.Create(new { name = "Guarded project" }),
        };
        create.Headers.Add("X-CSRF-Token", csrf);
        using var created = await owner.SendAsync(create);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var projectId = body.RootElement.GetProperty("projectId").GetString();
        Assert.False(string.IsNullOrWhiteSpace(projectId));

        // A paired device with the default read and run scopes cannot archive or restore.
        var now = DateTimeOffset.UtcNow;
        var store = new SecurityStore(Path.Combine(data.Path, "app.db"));
        store.CreateSession(new SessionRecord(
            PasswordHash.Hash("device-cookie"),
            "tablet",
            ["read", "run"],
            PasswordHash.Hash("device-csrf"),
            "device",
            now,
            now.AddDays(1),
            null));
        using var device = Client(server);
        device.DefaultRequestHeaders.Add("Cookie", "sf_session=device-cookie; sf_csrf=device-csrf");
        foreach (var action in new[] { "archive", "restore" })
        {
            using var denied = new HttpRequestMessage(
                HttpMethod.Post,
                $"/api/projects/{projectId}/{action}");
            denied.Headers.Add("X-CSRF-Token", "device-csrf");
            Assert.Equal(HttpStatusCode.Forbidden, (await device.SendAsync(denied)).StatusCode);
        }

        // An admin token can archive and restore the project.
        var adminToken = await CreateTokenAsync(owner, csrf, ["admin"]);
        using var admin = Client(server);
        admin.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", adminToken);
        using var archived = await admin.PostAsync(
            $"/api/projects/{projectId}/archive",
            null);
        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
        using var restored = await admin.PostAsync(
            $"/api/projects/{projectId}/restore",
            null);
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
    }

    [Fact]
    public async Task An_owner_import_needs_a_restart()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner);

        using var key = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=imported-host",
            key,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddYears(1));

        using var import = new HttpRequestMessage(HttpMethod.Post, "/api/settings/tls/import")
        {
            Content = JsonContent.Create(new
            {
                certificatePem = certificate.ExportCertificatePem(),
                privateKeyPem = key.ExportPkcs8PrivateKeyPem(),
            }),
        };
        import.Headers.Add("X-CSRF-Token", csrf);
        using var imported = await owner.SendAsync(import);
        Assert.Equal(HttpStatusCode.OK, imported.StatusCode);
        using var body = JsonDocument.Parse(await imported.Content.ReadAsStringAsync());
        Assert.True(body.RootElement.GetProperty("restartRequired").GetBoolean());

        using var status = await owner.GetAsync("/api/settings/tls");
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        using var statusBody = JsonDocument.Parse(await status.Content.ReadAsStringAsync());
        Assert.True(statusBody.RootElement.GetProperty("restartRequired").GetBoolean());
        Assert.Contains(
            "imported-host",
            statusBody.RootElement.GetProperty("subject").GetString()!,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_run_mutation_declares_its_scope()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);

        var endpoints = ((IEndpointRouteBuilder)server.App).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .ToList();

        // Any new run write must declare a scope; a route added without one would
        // otherwise fall back to admin and silently lose its intended gate.
        var runWrites = endpoints
            .Where(endpoint => (endpoint.RoutePattern.RawText ?? string.Empty)
                .StartsWith("/api/runs", StringComparison.Ordinal))
            .Where(endpoint => endpoint.Metadata
                .GetMetadata<HttpMethodMetadata>()?
                .HttpMethods.Any(method => method != "GET") == true)
            .ToList();
        Assert.NotEmpty(runWrites);
        Assert.All(runWrites, endpoint => Assert.NotNull(
            endpoint.Metadata.GetMetadata<RequiredScope>()));

        var routes = endpoints
            .Select(endpoint => (
                Pattern: endpoint.RoutePattern.RawText ?? string.Empty,
                Scope: endpoint.Metadata.GetMetadata<RequiredScope>()?.Scope))
            .ToList();

        Assert.Contains(
            routes,
            route => route.Pattern == "/api/runs" && route.Scope == "run");
        Assert.Contains(
            routes,
            route => route.Pattern == "/api/runs/{runId}/cancel" && route.Scope == "run");
        Assert.Contains(
            routes,
            route => route.Pattern == "/api/runs/{runId}/steps/{stepId}/decision"
                && route.Scope == "approve");
        Assert.DoesNotContain(
            routes,
            route => route.Pattern.StartsWith("/api/runs", StringComparison.Ordinal)
                && route.Pattern.Contains("/decision", StringComparison.Ordinal)
                && route.Scope != "approve");
        Assert.Contains(
            routes,
            route => route.Pattern == "/api/operations/work-items/{workItemId}/decision"
                && route.Scope is null);
    }

    [Fact]
    public async Task Host_data_and_databases_are_private_on_unix()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var data = new TempDirectory();
        await using var server = await StartLocalAsync(data.Path);

        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            new DirectoryInfo(data.Path).UnixFileMode);
        foreach (var name in new[] { "app.db", "runs.db" })
        {
            var path = Path.Combine(data.Path, name);
            Assert.True(File.Exists(path), $"{name} was not created");
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(path));
        }
    }

    [Fact]
    public void The_setup_token_file_is_private_and_removed_after_setup()
    {
        using var data = new TempDirectory();
        var security = new SecurityService(
            SecurityMode.LocalOwner,
            data.Path,
            "127.0.0.1",
            null,
            null,
            false);
        Assert.Null(security.PrepareSetupToken(data.Path, outputRedirected: false));
        var path = security.PrepareSetupToken(data.Path, outputRedirected: true);
        Assert.NotNull(path);

        Assert.True(File.Exists(path));
        Assert.Equal(security.SetupToken, File.ReadAllText(path));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(path));
        }

        var error = security.TrySetup(
            security.SetupToken!,
            "owner",
            "correct horse battery",
            true);
        Assert.Null(error);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Setup_token_message_hides_the_token_when_a_file_is_used()
    {
        var logLine = WebCommand.SetupMessage("super-secret", "/data/setup-token");
        Assert.DoesNotContain("super-secret", logLine, StringComparison.Ordinal);
        Assert.Contains("/data/setup-token", logLine, StringComparison.Ordinal);

        var terminal = WebCommand.SetupMessage("super-secret", null);
        Assert.Contains("super-secret", terminal, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_token_can_be_created_with_a_chosen_lifetime()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/tokens")
        {
            Content = JsonContent.Create(
                new { name = "week", scopes = new[] { "read" }, expiresInDays = 7 }),
        };
        request.Headers.Add("X-CSRF-Token", csrf);
        var response = await owner.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<CreatedTokenResponse>();
        Assert.NotNull(created);
        Assert.InRange(
            created!.ExpiresAt,
            DateTimeOffset.UtcNow.AddDays(6),
            DateTimeOffset.UtcNow.AddDays(8));

        using var invalid = new HttpRequestMessage(HttpMethod.Post, "/api/auth/tokens")
        {
            Content = JsonContent.Create(
                new { name = "bad", scopes = new[] { "read" }, expiresInDays = 0 }),
        };
        invalid.Headers.Add("X-CSRF-Token", csrf);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await owner.SendAsync(invalid)).StatusCode);
    }

    [Fact]
    public void A_token_expires_and_last_use_is_recorded()
    {
        using var data = new TempDirectory();
        var security = new SecurityService(
            SecurityMode.LocalOwner,
            data.Path,
            "127.0.0.1",
            null,
            null,
            false);

        var lasting = security.CreateToken("long", ["read"]);
        Assert.InRange(
            lasting.ExpiresAt,
            DateTimeOffset.UtcNow.AddDays(89),
            DateTimeOffset.UtcNow.AddDays(91));

        var usedToken = security.CreateToken(
            "used",
            ["read"],
            TimeSpan.FromMinutes(1));
        var usedContext = new DefaultHttpContext();
        usedContext.Request.Headers.Authorization = $"Bearer {usedToken.Token}";
        Assert.NotNull(security.Authenticate(usedContext));
        var firstUse = security.Store.ListTokens()
            .Single(token => token.TokenId == usedToken.TokenId)
            .LastUsedAt;

        Thread.Sleep(30);
        Assert.NotNull(security.Authenticate(usedContext));
        var secondUse = security.Store.ListTokens()
            .Single(token => token.TokenId == usedToken.TokenId)
            .LastUsedAt;
        Assert.NotNull(firstUse);
        Assert.NotNull(secondUse);
        Assert.True(secondUse > firstUse);

        var shortLived = security.CreateToken(
            "short",
            ["read"],
            TimeSpan.FromMilliseconds(50));
        var shortContext = new DefaultHttpContext();
        shortContext.Request.Headers.Authorization = $"Bearer {shortLived.Token}";

        Thread.Sleep(150);
        Assert.Null(security.Authenticate(shortContext));
    }

    [Fact]
    public async Task An_expired_token_is_refused_by_the_host()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        var store = new SecurityStore(Path.Combine(data.Path, "app.db"));
        var now = DateTimeOffset.UtcNow;
        store.CreateToken(
            new TokenRecord(
                "expired",
                "expired",
                "sf_expired",
                ["read"],
                now.AddDays(-2),
                now.AddDays(-1),
                null,
                null),
            PasswordHash.Hash("expired-secret"));

        using var client = Client(server);
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", "expired-secret");

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await client.GetAsync("/api/workflows")).StatusCode);
    }

    [Fact]
    public void An_older_token_table_gains_the_expiry_columns()
    {
        using var data = new TempDirectory();
        var path = Path.Combine(data.Path, "app.db");
        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE api_tokens (
                    token_id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    prefix TEXT NOT NULL,
                    hash TEXT NOT NULL UNIQUE,
                    scopes TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    revoked_at TEXT NULL
                );
                INSERT INTO api_tokens
                    (token_id, name, prefix, hash, scopes, created_at)
                VALUES ('old', 'old', 'sf_old', 'hash', 'read',
                    '2026-01-01T00:00:00.0000000+00:00');
                """;
            command.ExecuteNonQuery();
        }

        var store = new SecurityStore(path);
        var token = store.FindToken("hash");

        Assert.NotNull(token);
        Assert.Null(token!.ExpiresAt);
        Assert.Null(token.LastUsedAt);
    }

    [Fact]
    public async Task Authentication_events_are_written_without_secrets()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        string token;
        string csrf;

        await using (var server = await StartNetworkAsync(data.Path))
        {
            using var client = Client(server);
            var failed = await client.PostAsJsonAsync(
                "/api/auth/login",
                new { name = "owner", password = "wrong-password" });
            Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);

            var (login, csrfValue) = await LoginAsync(client);
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            csrf = csrfValue;
            token = await CreateTokenAsync(client, csrf, ["read"]);

            using var pairing = new HttpRequestMessage(
                HttpMethod.Post,
                "/api/auth/pairing-codes")
            {
                Content = JsonContent.Create(
                    new { scopes = new[] { "read" }, deviceName = "tablet" }),
            };
            pairing.Headers.Add("X-CSRF-Token", csrf);
            Assert.Equal(
                HttpStatusCode.OK,
                (await client.SendAsync(pairing)).StatusCode);

            using var revoke = new HttpRequestMessage(
                HttpMethod.Delete,
                "/api/auth/tokens/missing");
            revoke.Headers.Add("X-CSRF-Token", csrf);
            Assert.Equal(
                HttpStatusCode.NotFound,
                (await client.SendAsync(revoke)).StatusCode);
        }

        var path = Path.Combine(data.Path, "auth.log");
        var lines = File.ReadAllLines(path);
        var names = lines
            .Select(line => JsonDocument.Parse(line).RootElement)
            .Select(element => element.GetProperty("event").GetString())
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("setup", names);
        Assert.Contains("login", names);
        Assert.Contains("token_create", names);
        Assert.Contains("token_revoke", names);
        Assert.Contains("pairing_code", names);

        var failure = lines
            .Select(line => JsonDocument.Parse(line).RootElement)
            .Single(element => element.GetProperty("event").GetString() == "login"
                && element.GetProperty("result").GetString() == "failure");
        Assert.Equal("owner", failure.GetProperty("actor").GetString());
        Assert.False(
            string.IsNullOrWhiteSpace(
                failure.GetProperty("remoteAddress").GetString()));

        var text = string.Join('\n', lines);
        Assert.DoesNotContain("wrong-password", text, StringComparison.Ordinal);
        Assert.DoesNotContain("correct horse battery", text, StringComparison.Ordinal);
        Assert.DoesNotContain(token, text, StringComparison.Ordinal);
        Assert.DoesNotContain(csrf, text, StringComparison.Ordinal);

        await using (var restarted = await StartNetworkAsync(data.Path))
        {
            Assert.NotNull(restarted.BaseAddress);
        }

        Assert.True(File.ReadAllLines(path).Length >= lines.Length);
    }

    [Fact]
    public async Task Html_responses_get_security_headers_and_api_json_does_not()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var client = Client(server);

        var page = await client.GetAsync("/pair?code=invalid");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal(
            "max-age=31536000",
            page.Headers.GetValues("Strict-Transport-Security").Single());
        Assert.Equal(
            "nosniff",
            page.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", page.Headers.GetValues("X-Frame-Options").Single());
        var policy = page.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("frame-ancestors 'none'", policy, StringComparison.Ordinal);
        Assert.Contains("script-src 'self'", policy, StringComparison.Ordinal);

        var api = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, api.StatusCode);
        Assert.Equal(
            "max-age=31536000",
            api.Headers.GetValues("Strict-Transport-Security").Single());
        Assert.False(api.Headers.Contains("X-Frame-Options"));
        Assert.False(api.Headers.Contains("X-Content-Type-Options"));
        Assert.False(api.Headers.Contains("Content-Security-Policy"));
    }

    [Fact]
    public async Task Local_owner_sends_no_hsts()
    {
        using var data = new TempDirectory();
        await using var server = await StartLocalAsync(data.Path);
        using var client = server.CreateClient();

        var response = await client.GetAsync("/api/auth/me");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
    }

    [Fact]
    public async Task A_password_file_loads_an_encrypted_certificate()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);

        string fingerprint;
        await using (var first = await StartNetworkAsync(data.Path))
        {
            fingerprint = first.Fingerprint!;
        }

        var certificate = Path.Combine(data.Path, "certs", "host.pfx");
        var password = File
            .ReadAllText(certificate + ".password")
            .Trim();
        var passwordFile = Path.Combine(data.Path, "cert-password");
        File.WriteAllText(passwordFile, password + Environment.NewLine);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                passwordFile,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        await using var server = await new WebCommand().StartAsync(
            NetworkOptions(data.Path) with
            {
                CertificatePath = certificate,
                CertificatePasswordFile = passwordFile,
            });

        Assert.Equal(fingerprint, server.Fingerprint);
    }

    [Fact]
    public async Task A_shared_certificate_password_file_is_refused()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using (var first = await StartNetworkAsync(data.Path))
        {
            Assert.NotNull(first.Fingerprint);
        }

        var certificate = Path.Combine(data.Path, "certs", "host.pfx");
        var passwordFile = Path.Combine(data.Path, "shared-password");
        File.WriteAllText(passwordFile, "secret");
        File.SetUnixFileMode(
            passwordFile,
            UnixFileMode.UserRead
            | UnixFileMode.UserWrite
            | UnixFileMode.GroupRead
            | UnixFileMode.OtherRead);

        await Assert.ThrowsAsync<ArgumentException>(
            () => new WebCommand().StartAsync(
                NetworkOptions(data.Path) with
                {
                    CertificatePath = certificate,
                    CertificatePasswordFile = passwordFile,
                }));
    }

    [Fact]
    public async Task The_owner_can_change_the_password_and_other_sessions_stop()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner);
        using var other = Client(server);
        var (otherLogin, _) = await LoginAsync(other);
        Assert.Equal(HttpStatusCode.OK, otherLogin.StatusCode);

        var now = DateTimeOffset.UtcNow;
        var store = new SecurityStore(Path.Combine(data.Path, "app.db"));
        store.CreateSession(new SessionRecord(
            PasswordHash.Hash("device-cookie"),
            "tablet",
            ["read"],
            PasswordHash.Hash("device-csrf"),
            "device",
            now,
            now.AddDays(1),
            null));
        using var device = Client(server);
        device.DefaultRequestHeaders.Add("Cookie", "sf_session=device-cookie");
        Assert.Equal(
            HttpStatusCode.OK,
            (await device.GetAsync("/api/workflows")).StatusCode);

        using var change = new HttpRequestMessage(HttpMethod.Post, "/api/auth/password")
        {
            Content = JsonContent.Create(new
            {
                currentPassword = "correct horse battery",
                newPassword = "new correct horse battery",
            }),
        };
        change.Headers.Add("X-CSRF-Token", csrf);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.SendAsync(change)).StatusCode);

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await other.GetAsync("/api/workflows")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await device.GetAsync("/api/workflows")).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await owner.GetAsync("/api/workflows")).StatusCode);

        using var oldLogin = Client(server);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await oldLogin.PostAsJsonAsync(
                "/api/auth/login",
                new { name = "owner", password = "correct horse battery" })).StatusCode);
        using var newLogin = Client(server);
        Assert.Equal(
            HttpStatusCode.OK,
            (await newLogin.PostAsJsonAsync(
                "/api/auth/login",
                new { name = "owner", password = "new correct horse battery" })).StatusCode);
    }

    [Fact]
    public async Task A_wrong_current_password_changes_nothing()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner);
        using var other = Client(server);
        await LoginAsync(other);

        using var change = new HttpRequestMessage(HttpMethod.Post, "/api/auth/password")
        {
            Content = JsonContent.Create(new
            {
                currentPassword = "wrong password",
                newPassword = "new correct horse battery",
            }),
        };
        change.Headers.Add("X-CSRF-Token", csrf);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await owner.SendAsync(change)).StatusCode);

        Assert.Equal(
            HttpStatusCode.OK,
            (await other.GetAsync("/api/workflows")).StatusCode);
        using var oldLogin = Client(server);
        Assert.Equal(
            HttpStatusCode.OK,
            (await oldLogin.PostAsJsonAsync(
                "/api/auth/login",
                new { name = "owner", password = "correct horse battery" })).StatusCode);
    }

    [Fact]
    public async Task Reset_owner_keeps_runs_and_prints_a_new_setup_token()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        var runs = Path.Combine(data.Path, "runs.db");
        Assert.True(File.Exists(runs));

        using var output = new StringWriter();
        var code = await WebCommand.ResetOwnerAsync(
            new WebCommandOptions
            {
                Host = "127.0.0.1",
                DataDirectory = data.Path,
                ResetOwner = true,
            },
            output,
            outputRedirected: false);

        Assert.Equal(0, code);
        Assert.Contains("owner reset", output.ToString(), StringComparison.Ordinal);
        Assert.True(File.Exists(runs));
        Assert.Contains(
            "\"owner_reset\"",
            File.ReadAllText(Path.Combine(data.Path, "auth.log")),
            StringComparison.Ordinal);

        await using var local = await StartLocalAsync(data.Path);
        Assert.False(string.IsNullOrWhiteSpace(local.SetupToken));
        using var client = local.CreateClient();
        var setup = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new
            {
                token = local.SetupToken,
                name = "owner",
                password = "a different password",
            });
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
    }

    [Fact]
    public async Task Reset_owner_from_the_cli_returns_after_reset()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        using var output = new StringWriter();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var busyPort = ((IPEndPoint)listener.LocalEndpoint).Port;

        var code = await new WebCommand().RunAsync(
            new WebCommandOptions
            {
                Host = "127.0.0.1",
                Port = busyPort,
                DataDirectory = data.Path,
                WorkflowsDirectory = RepositoryPath("workflows"),
                UiDirectory = Path.Combine(data.Path, "no-ui"),
                ResetOwner = true,
            },
            output);

        Assert.Equal(0, code);
        Assert.Contains("owner reset", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void An_older_security_database_gains_the_local_user_and_links_credentials()
    {
        using var data = new TempDirectory();
        var path = System.IO.Path.Combine(data.Path, "app.db");
        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE owners (
                    id INTEGER PRIMARY KEY CHECK (id = 1),
                    name TEXT NOT NULL,
                    salt TEXT NOT NULL,
                    hash TEXT NOT NULL,
                    created_at TEXT NOT NULL
                );
                INSERT INTO owners (id, name, salt, hash, created_at)
                VALUES (1, 'old owner', 'salt', 'hash', '2026-01-01T00:00:00.0000000+00:00');
                CREATE TABLE sessions (
                    id_hash TEXT PRIMARY KEY,
                    actor TEXT NOT NULL,
                    scopes TEXT NOT NULL,
                    csrf_hash TEXT NULL,
                    kind TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    expires_at TEXT NOT NULL,
                    revoked_at TEXT NULL
                );
                INSERT INTO sessions (
                    id_hash, actor, scopes, csrf_hash, kind, created_at,
                    expires_at, revoked_at)
                VALUES ('session_hash', 'tablet', 'read', NULL, 'device',
                    '2026-01-01T00:00:00.0000000+00:00',
                    '2099-01-01T00:00:00.0000000+00:00', NULL);
                CREATE TABLE api_tokens (
                    token_id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    prefix TEXT NOT NULL,
                    hash TEXT NOT NULL UNIQUE,
                    scopes TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    revoked_at TEXT NULL
                );
                INSERT INTO api_tokens (
                    token_id, name, prefix, hash, scopes, created_at)
                VALUES ('old-token', 'old', 'sf_old', 'token_hash', 'read',
                    '2026-01-01T00:00:00.0000000+00:00');
                CREATE TABLE pairing_codes (
                    code_hash TEXT PRIMARY KEY,
                    scopes TEXT NOT NULL,
                    device_name TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    expires_at TEXT NOT NULL,
                    used_at TEXT NULL
                );
                INSERT INTO pairing_codes (
                    code_hash, scopes, device_name, created_at, expires_at, used_at)
                VALUES ('code_hash', 'read', 'tablet',
                    '2026-01-01T00:00:00.0000000+00:00',
                    '2099-01-01T00:00:00.0000000+00:00', NULL);
                """;
            command.ExecuteNonQuery();
        }

        var store = new SecurityStore(path);

        var owner = store.GetOwner();
        Assert.NotNull(owner);
        Assert.Equal(UserIds.LocalOwner, owner!.UserId);
        var user = store.GetUser(UserIds.LocalOwner);
        Assert.NotNull(user);
        Assert.Equal("old owner", user.DisplayName);
        Assert.Equal("active", user.Status);
        var token = store.FindToken("token_hash");
        Assert.NotNull(token);
        Assert.Equal(UserIds.LocalOwner, token!.UserId);
        Assert.Null(token.ExpiresAt);
        var session = store.FindSession("session_hash", DateTimeOffset.UtcNow);
        Assert.NotNull(session);
        Assert.Equal(UserIds.LocalOwner, session!.UserId);
        var pairing = store.FindPairingCode("code_hash", DateTimeOffset.UtcNow, use: false);
        Assert.NotNull(pairing);
        Assert.Equal(UserIds.LocalOwner, pairing!.UserId);
    }

    [Fact]
    public async Task Auth_me_reports_user_id_and_display_name()
    {
        using var data = new TempDirectory();
        await using (var local = await StartLocalAsync(data.Path))
        {
            using var client = local.CreateClient();
            using var me = JsonDocument.Parse(await client.GetStringAsync("/api/auth/me"));
            Assert.Equal(
                UserIds.LocalOwner,
                me.RootElement.GetProperty("userId").GetString());
            Assert.Equal(
                "Local owner",
                me.RootElement.GetProperty("displayName").GetString());
        }

        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner);
        using var sessionMe = JsonDocument.Parse(await owner.GetStringAsync("/api/auth/me"));
        Assert.Equal(
            UserIds.LocalOwner,
            sessionMe.RootElement.GetProperty("userId").GetString());
        Assert.Equal(
            "owner",
            sessionMe.RootElement.GetProperty("displayName").GetString());

        var token = await CreateTokenAsync(owner, csrf, ["read"]);
        using var tokenClient = Client(server);
        tokenClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token);
        using var tokenMe = JsonDocument.Parse(await tokenClient.GetStringAsync("/api/auth/me"));
        Assert.Equal(
            UserIds.LocalOwner,
            tokenMe.RootElement.GetProperty("userId").GetString());
        Assert.Equal(
            "owner",
            tokenMe.RootElement.GetProperty("displayName").GetString());
        Assert.Equal("token", tokenMe.RootElement.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task Preferences_are_versioned_safe_and_need_admin_to_change()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner);
        var readToken = await CreateTokenAsync(owner, csrf, ["read"]);
        using var readClient = Client(server);
        readClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", readToken);

        using (var empty = JsonDocument.Parse(await readClient.GetStringAsync("/api/user/preferences")))
        {
            Assert.Equal(1, empty.RootElement.GetProperty("version").GetInt32());
        }

        using (var update = new HttpRequestMessage(HttpMethod.Patch, "/api/user/preferences")
        {
            Content = JsonContent.Create(new { version = 1, theme = "dark", locale = "en-US" }),
        })
        {
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await readClient.SendAsync(update)).StatusCode);
        }

        using (var update = new HttpRequestMessage(HttpMethod.Patch, "/api/user/preferences")
        {
            Content = JsonContent.Create(new { theme = "dark", locale = "en-US" }),
        })
        {
            update.Headers.Add("X-CSRF-Token", csrf);
            Assert.Equal(HttpStatusCode.OK, (await owner.SendAsync(update)).StatusCode);
        }

        using (var current = JsonDocument.Parse(await owner.GetStringAsync("/api/user/preferences")))
        {
            Assert.Equal("dark", current.RootElement.GetProperty("theme").GetString());
            Assert.Equal("en-US", current.RootElement.GetProperty("locale").GetString());
        }

        using var wrapped = new HttpRequestMessage(HttpMethod.Patch, "/api/user/preferences")
        {
            Content = JsonContent.Create(new
            {
                preferences = new { theme = (string?)null, timezone = "UTC" },
            }),
        };
        wrapped.Headers.Add("X-CSRF-Token", csrf);
        Assert.Equal(HttpStatusCode.OK, (await owner.SendAsync(wrapped)).StatusCode);
        using (var current = JsonDocument.Parse(await owner.GetStringAsync("/api/user/preferences")))
        {
            Assert.False(current.RootElement.TryGetProperty("theme", out _));
            Assert.Equal("UTC", current.RootElement.GetProperty("timezone").GetString());
        }

        foreach (var bad in new object[]
                 {
                     new { mystery = "value" },
                     new { apiKey = "value" },
                     new { host = "0.0.0.0" },
                     new { theme = "sk-1234567890abcdefghijklmnopqrstuvwxyz" },
                     new { version = 2 },
                     new { theme = "dark\nlight" },
                 })
        {
            using var request = new HttpRequestMessage(HttpMethod.Patch, "/api/user/preferences")
            {
                Content = JsonContent.Create(bad),
            };
            request.Headers.Add("X-CSRF-Token", csrf);
            Assert.Equal(
                HttpStatusCode.BadRequest,
                (await owner.SendAsync(request)).StatusCode);
        }

        var adminToken = await CreateTokenAsync(owner, csrf, ["admin"]);
        using var admin = Client(server);
        admin.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", adminToken);
        using var adminUpdate = new HttpRequestMessage(HttpMethod.Patch, "/api/user/preferences")
        {
            Content = JsonContent.Create(new { theme = "light" }),
        };
        Assert.Equal(HttpStatusCode.OK, (await admin.SendAsync(adminUpdate)).StatusCode);
    }

    [Fact]
    public async Task Reset_owner_keeps_user_preferences_and_projects()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using (var local = await StartLocalAsync(data.Path))
        {
            using var client = local.CreateClient();
            var project = await client.PostAsJsonAsync(
                "/api/projects",
                new { name = "Kept project" });
            Assert.Equal(HttpStatusCode.Created, project.StatusCode);
            var preferences = await client.PatchAsJsonAsync(
                "/api/user/preferences",
                new { theme = "dark" });
            Assert.Equal(HttpStatusCode.OK, preferences.StatusCode);
        }

        using var output = new StringWriter();
        var code = await WebCommand.ResetOwnerAsync(
            new WebCommandOptions
            {
                Host = "127.0.0.1",
                DataDirectory = data.Path,
                ResetOwner = true,
            },
            output,
            outputRedirected: false);
        Assert.Equal(0, code);

        await using (var local = await StartLocalAsync(data.Path))
        {
            using var client = local.CreateClient();
            using var projects = JsonDocument.Parse(await client.GetStringAsync("/api/projects"));
            Assert.Contains(
                projects.RootElement.EnumerateArray(),
                project => project.GetProperty("name").GetString() == "Kept project");
            using var preferences = JsonDocument.Parse(
                await client.GetStringAsync("/api/user/preferences"));
            Assert.Equal(
                "dark",
                preferences.RootElement.GetProperty("theme").GetString());
        }

        var store = new SecurityStore(System.IO.Path.Combine(data.Path, "app.db"));
        Assert.NotNull(store.GetUser(UserIds.LocalOwner));
    }

    [Fact]
    public async Task Projects_owned_by_another_user_are_hidden_and_return_not_found()
    {
        using var data = new TempDirectory();
        await using var server = await StartLocalAsync(data.Path);
        var projects = new ProjectStore(System.IO.Path.Combine(data.Path, "runs.db"));
        var runs = new WorkflowRunStore(projects.DatabasePath);
        var foreign = projects.Create("Other user's project", null, null, "user_other");
        using (var connection = new SqliteConnection($"Data Source={projects.DatabasePath}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE projects SET organization_id = 'org_other' WHERE project_id = $id;";
            command.Parameters.AddWithValue("$id", foreign.ProjectId);
            command.ExecuteNonQuery();
        }

        using var client = server.CreateClient();

        using (var list = JsonDocument.Parse(await client.GetStringAsync("/api/projects")))
        {
            Assert.Equal(0, list.RootElement.GetArrayLength());
        }

        var created = await client.PostAsJsonAsync(
            "/api/projects",
            new { name = "My project" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var createdJson = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var mine = createdJson.RootElement.GetProperty("projectId").GetString();
        Assert.Equal(
            UserIds.LocalOwner,
            projects.Get(mine!)!.OwnerUserId);

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/projects/{foreign.ProjectId}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.PatchAsJsonAsync(
                $"/api/projects/{foreign.ProjectId}",
                new { name = "Taken" })).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.PostAsync(
                $"/api/projects/{foreign.ProjectId}/archive",
                null)).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/runs?projectId={foreign.ProjectId}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/projects/{foreign.ProjectId}/runs")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.PostAsJsonAsync(
                "/api/runs",
                new
                {
                    workflowId = "example-story",
                    version = "1.0.0",
                    projectId = foreign.ProjectId,
                    inputs = new { },
                })).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.PostAsJsonAsync(
                "/api/batches",
                new
                {
                    projectId = foreign.ProjectId,
                    workflowId = "example-story",
                    version = "1.0.0",
                    items = new[] { new { inputs = new { } } },
                })).StatusCode);

        RevisionFixture.Seed(
            runs,
            foreign.ProjectId,
            "run_foreign",
            "outline",
            "{\"title\":\"Foreign\"}");
        var artifactId = WorkflowRunStore.FamilyId("artifact-test", "outline");
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.PostAsJsonAsync(
                $"/api/artifacts/{artifactId}/versions/1/decision",
                new { decision = "approved", actor = "tester" })).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync(
                $"/api/artifacts/{artifactId}/versions/1/ratings")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.PostAsJsonAsync(
                $"/api/artifacts/{artifactId}/versions/1/ratings",
                new { score = 5, actor = "tester" })).StatusCode);

        var bytes = System.Text.Encoding.UTF8.GetBytes("{\"title\":\"Changed\"}");
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        runs.AddArtifactRevision(
            "qrev_foreign",
            foreign.ProjectId,
            artifactId,
            1,
            "Change it.",
            "tester",
            "application/json",
            ProjectStorage.ArtifactRelativePath(foreign.ProjectId, hash + ".json"),
            bytes.LongLength,
            hash);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.PostAsJsonAsync(
                "/api/revisions/qrev_foreign/accept",
                new { actor = "tester" })).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.PostAsJsonAsync(
                "/api/revisions/qrev_foreign/reject",
                new { actor = "tester" })).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.PostAsJsonAsync(
                "/api/revisions/qrev_foreign/rollback",
                new { actor = "tester" })).StatusCode);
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

    private static async Task<WebServerHandle> StartLocalAsync(string data) =>
        await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
        });

    private static void CreateUser(string data, string loginName, string password)
    {
        var (salt, hash) = PasswordHash.Create(password);
        new SecurityStore(Path.Combine(data, "app.db"))
            .CreateUserAccount(loginName, loginName, salt, hash);
    }

    private static void DisableUser(string data, string userId)
    {
        using var connection = new SqliteConnection(
            $"Data Source={Path.Combine(data, "app.db")};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE users SET status = 'disabled' WHERE user_id = $id;";
        command.Parameters.AddWithValue("$id", userId);
        Assert.Equal(1, command.ExecuteNonQuery());
    }

    private static async Task SetupOwnerAsync(string data)
    {
        await using var local = await StartLocalAsync(data);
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

    private static HttpClient Client(
        WebServerHandle server,
        bool trustCertificate = true,
        bool allowRedirect = true)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = allowRedirect,
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                trustCertificate
                && certificate is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(new System.Security.Cryptography.X509Certificates.X509Certificate2(certificate)),
                    server.Fingerprint,
                    StringComparison.Ordinal),
        };
        return new HttpClient(handler) { BaseAddress = server.BaseAddress };
    }

    private static async Task<(HttpResponseMessage Response, string Csrf)> LoginAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { name = "owner", password = "correct horse battery" });
        return (response, ReadCsrf(response));
    }

    private static string ReadCsrf(HttpResponseMessage response)
    {
        var cookie = response.Headers
            .GetValues("Set-Cookie")
            .SelectMany(value => value.Split(','))
            .First(value => value.TrimStart().StartsWith($"{SecurityService.CsrfCookie}=", StringComparison.Ordinal));
        var pair = cookie.TrimStart().Split(';')[0];
        return pair[(pair.IndexOf('=') + 1)..];
    }

    private static async Task<string> CreateTokenAsync(
        HttpClient owner,
        string csrf,
        string[] scopes)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/tokens")
        {
            Content = JsonContent.Create(new { name = "test", scopes }),
        };
        request.Headers.Add("X-CSRF-Token", csrf);
        var response = await owner.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<CreatedTokenResponse>();
        Assert.NotNull(created);
        return created!.Token;
    }

    private static async Task<HttpResponseMessage> DecideAsync(
        WebServerHandle server,
        string token)
    {
        using var client = Client(server);
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token);
        return await client.PostAsJsonAsync(
            "/api/runs/missing/steps/review/decision",
            new { decision = "approved" });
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
            directory?.FullName ?? throw new InvalidOperationException("Repository root was not found."),
            relative);
    }

    private sealed record PairingResponse(string Code, string Url, string Fingerprint);

    private sealed record DeviceResponse(string Id, string Actor, string[] Scopes);

    private sealed record CreatedTokenResponse(string Token, DateTimeOffset ExpiresAt);

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-security-" + Guid.NewGuid().ToString("N"));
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
                // A failed test must not hide behind cleanup.
            }
        }
    }
}
