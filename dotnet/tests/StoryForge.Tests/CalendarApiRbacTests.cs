using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.Core.Organizations;

namespace StoryForge.Tests;

/// <summary>
/// Network-mode host tests for calendar RBAC, shared/personal/project scope,
/// private event busy projection, participant detail access and cross-org 404s.
/// </summary>
public sealed class CalendarApiRbacTests
{
    [Fact]
    public async Task Calendar_api_enforces_shared_personal_project_privacy_rbac_and_cross_org_isolation()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(owner, "owner", "correct horse battery");

        var manager = await CreateUserAsync(
            server,
            owner,
            ownerCsrf,
            "Calendar manager",
            "calmanager1",
            "calmanager-pass-12345",
            [RbacRoles.Manager]);
        var contributor = await CreateUserAsync(
            server,
            owner,
            ownerCsrf,
            "Calendar contributor",
            "calcontrib1",
            "calcontrib-pass-12345",
            [RbacRoles.Contributor]);
        var viewer = await CreateUserAsync(
            server,
            owner,
            ownerCsrf,
            "Calendar viewer",
            "calviewer1",
            "calviewer-pass-12345",
            [RbacRoles.Viewer]);
        var participant = await CreateUserAsync(
            server,
            owner,
            ownerCsrf,
            "Calendar participant",
            "calparticipant1",
            "calparticipant-pass-12345",
            [RbacRoles.Viewer]);
        using var managerClient = manager.Client;
        using var contributorClient = contributor.Client;
        using var viewerClient = viewer.Client;
        using var participantClient = participant.Client;

        // Shared organization calendar: managed by manager/owner, written by
        // contributor, read-only for viewers.
        string sharedCalendarId;
        string sharedCalendarEtag;
        using (var create = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/calendar/calendars",
                   new { name = "Team calendar", timeZone = "UTC", scope = "organization" },
                   ownerCsrf,
                   "shared-cal-create"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            sharedCalendarEtag = create.Headers.ETag?.Tag ?? string.Empty;
            sharedCalendarId = ReadId(create, "calendarId");
        }

        using (var contributorCreateShared = await SendNetworkAsync(
                   contributorClient,
                   HttpMethod.Post,
                   "/api/calendar/calendars",
                   new { name = "Contributor shared", timeZone = "UTC", scope = "organization" },
                   contributor.Csrf,
                   "contributor-shared-create"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, contributorCreateShared.StatusCode);
            await AssertProblemAsync(contributorCreateShared, "calendar.forbidden");
        }

        using (var viewerCreatePersonal = await SendNetworkAsync(
                   viewerClient,
                   HttpMethod.Post,
                   "/api/calendar/calendars",
                   new { name = "Viewer personal", timeZone = "UTC", scope = "personal" },
                   viewer.Csrf,
                   "viewer-personal-create"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, viewerCreatePersonal.StatusCode);
            Assert.Equal(
                "application/json",
                viewerCreatePersonal.Content.Headers.ContentType?.MediaType);
            using var body = JsonDocument.Parse(await viewerCreatePersonal.Content.ReadAsStringAsync());
            Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("error").GetString()));
        }

        var eventStart = DateTimeOffset.UtcNow.AddDays(5);
        var eventEnd = eventStart.AddHours(1);
        string privateEventId;
        using (var create = await SendNetworkAsync(
                   contributorClient,
                   HttpMethod.Post,
                   "/api/calendar/events",
                   new
                   {
                       calendarId = sharedCalendarId,
                       title = "Private board planning",
                       description = "Confidential acquisition notes",
                       location = "Secret room",
                       startAt = FormatUtc(eventStart),
                       endAt = FormatUtc(eventEnd),
                       timeZone = "UTC",
                       visibility = "private",
                       participants = new[]
                       {
                           new { userId = participant.UserId, role = "attendee", response = "accepted" },
                       },
                   },
                   contributor.Csrf,
                   "private-event-create"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            privateEventId = ReadId(create, "eventId");
        }

        // Organizer and invited participant see details; participant is still
        // read-only because the Viewer role has no calendar.write.
        using (var organizerGet = await contributorClient.GetAsync($"/api/calendar/events/{privateEventId}"))
        {
            Assert.Equal(HttpStatusCode.OK, organizerGet.StatusCode);
            using var body = JsonDocument.Parse(await organizerGet.Content.ReadAsStringAsync());
            Assert.Equal("Private board planning", body.RootElement.GetProperty("title").GetString());
            Assert.Equal("private", body.RootElement.GetProperty("visibility").GetString());
            Assert.Equal(1, body.RootElement.GetProperty("participants").GetArrayLength());
        }

        using (var participantGet = await participantClient.GetAsync($"/api/calendar/events/{privateEventId}"))
        {
            Assert.Equal(HttpStatusCode.OK, participantGet.StatusCode);
            using var body = JsonDocument.Parse(await participantGet.Content.ReadAsStringAsync());
            Assert.Equal("Private board planning", body.RootElement.GetProperty("title").GetString());
            Assert.Equal("Secret room", body.RootElement.GetProperty("location").GetString());
            Assert.Equal("private", body.RootElement.GetProperty("visibility").GetString());
        }

        using (var participantExport = await participantClient.GetAsync(
                   $"/api/calendar/events/{privateEventId}/export.ics"))
        {
            Assert.Equal(HttpStatusCode.OK, participantExport.StatusCode);
            Assert.Contains(
                "SUMMARY:Private board planning",
                await participantExport.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        using (var participantWrite = await SendNetworkAsync(
                   participantClient,
                   HttpMethod.Patch,
                   $"/api/calendar/events/{privateEventId}",
                   new { title = "Participant overwrite" },
                   participant.Csrf,
                   "participant-write"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, participantWrite.StatusCode);
        }

        // Non-organizer/non-participant readers get a busy projection only,
        // including managers and owners (no administrator backdoor).
        foreach (var client in new[] { viewerClient, managerClient, owner })
        {
            using var get = await client.GetAsync($"/api/calendar/events/{privateEventId}");
            Assert.Equal(HttpStatusCode.OK, get.StatusCode);
            var raw = await get.Content.ReadAsStringAsync();
            using var body = JsonDocument.Parse(raw);
            Assert.Equal("busy", body.RootElement.GetProperty("visibility").GetString());
            Assert.Equal(privateEventId, body.RootElement.GetProperty("eventId").GetString());
            Assert.Equal(sharedCalendarId, body.RootElement.GetProperty("calendarId").GetString());
            Assert.Equal("confirmed", body.RootElement.GetProperty("status").GetString());
            Assert.Equal(1, body.RootElement.GetProperty("version").GetInt32());
            Assert.False(body.RootElement.TryGetProperty("title", out _));
            Assert.False(body.RootElement.TryGetProperty("description", out _));
            Assert.False(body.RootElement.TryGetProperty("location", out _));
            Assert.False(body.RootElement.TryGetProperty("meetingUrl", out _));
            Assert.False(body.RootElement.TryGetProperty("organizerUserId", out _));
            Assert.False(body.RootElement.TryGetProperty("participants", out _));
            Assert.DoesNotContain("Private board planning", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("Confidential acquisition notes", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("Secret room", raw, StringComparison.Ordinal);
            Assert.DoesNotContain(participant.UserId, raw, StringComparison.Ordinal);
        }

        using (var managerPrivateWrite = await SendNetworkAsync(
                   managerClient,
                   HttpMethod.Patch,
                   $"/api/calendar/events/{privateEventId}",
                   new { title = "Manager overwrite" },
                   manager.Csrf,
                   "manager-private-write"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, managerPrivateWrite.StatusCode);
            await AssertProblemAsync(managerPrivateWrite, "calendar.event.private");
        }

        using (var managerPrivateExport = await managerClient.GetAsync(
                   $"/api/calendar/events/{privateEventId}/export.ics"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, managerPrivateExport.StatusCode);
            await AssertProblemAsync(managerPrivateExport, "calendar.event.private");
        }

        using (var viewerPrivateExport = await viewerClient.GetAsync(
                   $"/api/calendar/events/{privateEventId}/export.ics"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, viewerPrivateExport.StatusCode);
            await AssertProblemAsync(viewerPrivateExport, "calendar.event.private");
        }

        // Default shared events are readable by all calendar readers and
        // writable by contributors and managers.
        string defaultEventId;
        string defaultEventEtag;
        using (var create = await SendNetworkAsync(
                   contributorClient,
                   HttpMethod.Post,
                   "/api/calendar/events",
                   new
                   {
                       calendarId = sharedCalendarId,
                       title = "Team standup",
                       startAt = FormatUtc(eventStart),
                       endAt = FormatUtc(eventEnd),
                       timeZone = "UTC",
                   },
                   contributor.Csrf,
                   "shared-event-create"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            defaultEventEtag = create.Headers.ETag?.Tag ?? string.Empty;
            defaultEventId = ReadId(create, "eventId");
        }

        using (var viewerGet = await viewerClient.GetAsync($"/api/calendar/events/{defaultEventId}"))
        {
            Assert.Equal(HttpStatusCode.OK, viewerGet.StatusCode);
            using var body = JsonDocument.Parse(await viewerGet.Content.ReadAsStringAsync());
            Assert.Equal("Team standup", body.RootElement.GetProperty("title").GetString());
        }

        using (var contributorUpdate = await SendNetworkAsync(
                   contributorClient,
                   HttpMethod.Patch,
                   $"/api/calendar/events/{defaultEventId}",
                   new { title = "Team standup updated" },
                   contributor.Csrf,
                   "shared-event-contributor-update",
                   defaultEventEtag))
        {
            Assert.Equal(HttpStatusCode.OK, contributorUpdate.StatusCode);
            defaultEventEtag = contributorUpdate.Headers.ETag?.Tag ?? string.Empty;
        }

        using (var managerUpdate = await SendNetworkAsync(
                   managerClient,
                   HttpMethod.Patch,
                   $"/api/calendar/events/{defaultEventId}",
                   new { location = "Room 9" },
                   manager.Csrf,
                   "shared-event-manager-update",
                   defaultEventEtag))
        {
            Assert.Equal(HttpStatusCode.OK, managerUpdate.StatusCode);
            defaultEventEtag = managerUpdate.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await managerUpdate.Content.ReadAsStringAsync());
            Assert.Equal("Team standup updated", body.RootElement.GetProperty("title").GetString());
            Assert.Equal("Room 9", body.RootElement.GetProperty("location").GetString());
        }

        using (var viewerUpdate = await SendNetworkAsync(
                   viewerClient,
                   HttpMethod.Patch,
                   $"/api/calendar/events/{defaultEventId}",
                   new { title = "Viewer overwrite" },
                   viewer.Csrf,
                   "shared-event-viewer-update",
                   defaultEventEtag))
        {
            Assert.Equal(HttpStatusCode.Forbidden, viewerUpdate.StatusCode);
        }

        using (var viewerCancel = await SendNetworkAsync(
                   viewerClient,
                   HttpMethod.Post,
                   $"/api/calendar/events/{defaultEventId}/cancel",
                   null,
                   viewer.Csrf,
                   "shared-event-viewer-cancel",
                   defaultEventEtag))
        {
            Assert.Equal(HttpStatusCode.Forbidden, viewerCancel.StatusCode);
        }

        // Shared calendar metadata and archive require calendar.manage.
        using (var contributorRename = await SendNetworkAsync(
                   contributorClient,
                   HttpMethod.Patch,
                   $"/api/calendar/calendars/{sharedCalendarId}",
                   new { name = "Contributor rename" },
                   contributor.Csrf,
                   "shared-cal-contributor-rename",
                   sharedCalendarEtag))
        {
            Assert.Equal(HttpStatusCode.Forbidden, contributorRename.StatusCode);
            await AssertProblemAsync(contributorRename, "calendar.forbidden");
        }

        using (var contributorArchive = await SendNetworkAsync(
                   contributorClient,
                   HttpMethod.Patch,
                   $"/api/calendar/calendars/{sharedCalendarId}",
                   new { status = "archived" },
                   contributor.Csrf,
                   "shared-cal-contributor-archive",
                   sharedCalendarEtag))
        {
            Assert.Equal(HttpStatusCode.Forbidden, contributorArchive.StatusCode);
        }

        using (var managerRename = await SendNetworkAsync(
                   managerClient,
                   HttpMethod.Patch,
                   $"/api/calendar/calendars/{sharedCalendarId}",
                   new { name = "Team calendar renamed" },
                   manager.Csrf,
                   "shared-cal-manager-rename",
                   sharedCalendarEtag))
        {
            Assert.Equal(HttpStatusCode.OK, managerRename.StatusCode);
            sharedCalendarEtag = managerRename.Headers.ETag?.Tag ?? string.Empty;
        }

        using (var managerArchive = await SendNetworkAsync(
                   managerClient,
                   HttpMethod.Patch,
                   $"/api/calendar/calendars/{sharedCalendarId}",
                   new { status = "archived" },
                   manager.Csrf,
                   "shared-cal-manager-archive",
                   sharedCalendarEtag))
        {
            Assert.Equal(HttpStatusCode.OK, managerArchive.StatusCode);
            sharedCalendarEtag = managerArchive.Headers.ETag?.Tag ?? string.Empty;
        }

        using (var managerUnarchive = await SendNetworkAsync(
                   managerClient,
                   HttpMethod.Patch,
                   $"/api/calendar/calendars/{sharedCalendarId}",
                   new { status = "active" },
                   manager.Csrf,
                   "shared-cal-manager-unarchive",
                   sharedCalendarEtag))
        {
            Assert.Equal(HttpStatusCode.OK, managerUnarchive.StatusCode);
            sharedCalendarEtag = managerUnarchive.Headers.ETag?.Tag ?? string.Empty;
        }

        using (var viewerDelete = await SendNetworkAsync(
                   viewerClient,
                   HttpMethod.Delete,
                   $"/api/calendar/calendars/{sharedCalendarId}",
                   null,
                   viewer.Csrf,
                   "shared-cal-viewer-delete",
                   sharedCalendarEtag))
        {
            Assert.Equal(HttpStatusCode.Forbidden, viewerDelete.StatusCode);
        }

        // Personal calendars remain owner-only with no manager/owner backdoor.
        string personalCalendarId;
        using (var create = await SendNetworkAsync(
                   contributorClient,
                   HttpMethod.Post,
                   "/api/calendar/calendars",
                   new { name = "Contributor personal", timeZone = "UTC", scope = "personal" },
                   contributor.Csrf,
                   "contributor-personal-create"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            personalCalendarId = ReadId(create, "calendarId");
        }

        string personalEventId;
        using (var create = await SendNetworkAsync(
                   contributorClient,
                   HttpMethod.Post,
                   "/api/calendar/events",
                   new
                   {
                       calendarId = personalCalendarId,
                       title = "Contributor private note",
                       startAt = FormatUtc(eventStart),
                       endAt = FormatUtc(eventEnd),
                       timeZone = "UTC",
                   },
                   contributor.Csrf,
                   "contributor-personal-event"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            personalEventId = ReadId(create, "eventId");
        }

        foreach (var client in new[] { owner, managerClient, viewerClient })
        {
            using var calendarGet = await client.GetAsync($"/api/calendar/calendars/{personalCalendarId}");
            Assert.Equal(HttpStatusCode.NotFound, calendarGet.StatusCode);
            using var eventGet = await client.GetAsync($"/api/calendar/events/{personalEventId}");
            Assert.Equal(HttpStatusCode.NotFound, eventGet.StatusCode);
            using var eventExport = await client.GetAsync(
                $"/api/calendar/events/{personalEventId}/export.ics");
            Assert.Equal(HttpStatusCode.NotFound, eventExport.StatusCode);
        }

        using (var ownerPersonalPatch = await SendNetworkAsync(
                   owner,
                   HttpMethod.Patch,
                   $"/api/calendar/calendars/{personalCalendarId}",
                   new { name = "Owner override" },
                   ownerCsrf,
                   "owner-personal-patch"))
        {
            Assert.Equal(HttpStatusCode.NotFound, ownerPersonalPatch.StatusCode);
        }

        using (var ownerPersonalDelete = await SendNetworkAsync(
                   owner,
                   HttpMethod.Delete,
                   $"/api/calendar/calendars/{personalCalendarId}",
                   null,
                   ownerCsrf,
                   "owner-personal-delete"))
        {
            Assert.Equal(HttpStatusCode.NotFound, ownerPersonalDelete.StatusCode);
        }

        using (var contributorList = await contributorClient.GetAsync("/api/calendar/calendars"))
        {
            Assert.Equal(HttpStatusCode.OK, contributorList.StatusCode);
            using var body = JsonDocument.Parse(await contributorList.Content.ReadAsStringAsync());
            var ids = body.RootElement.GetProperty("calendars").EnumerateArray()
                .Select(item => item.GetProperty("calendarId").GetString()!)
                .ToArray();
            Assert.Contains(sharedCalendarId, ids);
            Assert.Contains(personalCalendarId, ids);
        }

        // Project calendars require calendar.manage to create and project access
        // to read; contributors can still write events when they can see it.
        string projectId;
        using (var project = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/projects",
                   new { name = "Calendar project" },
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, project.StatusCode);
            projectId = ReadId(project, "projectId");
        }

        using (var contributorProjectCreate = await SendNetworkAsync(
                   contributorClient,
                   HttpMethod.Post,
                   "/api/calendar/calendars",
                   new
                   {
                       name = "Contributor project calendar",
                       timeZone = "UTC",
                       scope = "project",
                       projectId,
                   },
                   contributor.Csrf,
                   "project-cal-contributor-create"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, contributorProjectCreate.StatusCode);
            await AssertProblemAsync(contributorProjectCreate, "calendar.forbidden");
        }

        string projectCalendarId;
        using (var projectCalendar = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/calendar/calendars",
                   new
                   {
                       name = "Project calendar",
                       timeZone = "UTC",
                       scope = "project",
                       projectId,
                   },
                   ownerCsrf,
                   "project-cal-create"))
        {
            Assert.Equal(HttpStatusCode.Created, projectCalendar.StatusCode);
            projectCalendarId = ReadId(projectCalendar, "calendarId");
            using var body = JsonDocument.Parse(await projectCalendar.Content.ReadAsStringAsync());
            Assert.Equal("project", body.RootElement.GetProperty("scope").GetString());
            Assert.Equal(projectId, body.RootElement.GetProperty("projectId").GetString());
        }

        using (var contributorProjectRead = await contributorClient.GetAsync(
                   $"/api/calendar/calendars/{projectCalendarId}"))
        {
            Assert.Equal(HttpStatusCode.OK, contributorProjectRead.StatusCode);
        }

        using (var contributorProjectEvent = await SendNetworkAsync(
                   contributorClient,
                   HttpMethod.Post,
                   "/api/calendar/events",
                   new
                   {
                       calendarId = projectCalendarId,
                       title = "Project milestone review",
                       startAt = FormatUtc(eventStart),
                       endAt = FormatUtc(eventEnd),
                       timeZone = "UTC",
                   },
                   contributor.Csrf,
                   "project-cal-contributor-event"))
        {
            Assert.Equal(HttpStatusCode.Created, contributorProjectEvent.StatusCode);
        }

        // Cross-organization isolation: switching to a second organization makes
        // organization A calendar and event ids resolve as not found.
        string secondOrganizationId;
        using (var second = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/organizations",
                   new { name = "Calendar second organization" },
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, second.StatusCode);
            secondOrganizationId = ReadId(second, "organizationId");
        }

        Assert.NotEqual(OrganizationIds.LocalOrganization, secondOrganizationId);
        using (var switchOrg = await SendNetworkAsync(
                   owner,
                   HttpMethod.Put,
                   "/api/organizations/active",
                   new { organizationId = secondOrganizationId },
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, switchOrg.StatusCode);
        }

        using (var foreignCalendar = await owner.GetAsync($"/api/calendar/calendars/{sharedCalendarId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, foreignCalendar.StatusCode);
        }

        using (var foreignEvent = await owner.GetAsync($"/api/calendar/events/{defaultEventId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, foreignEvent.StatusCode);
        }

        using (var foreignExport = await owner.GetAsync(
                   $"/api/calendar/events/{defaultEventId}/export.ics"))
        {
            Assert.Equal(HttpStatusCode.NotFound, foreignExport.StatusCode);
        }

        using (var foreignPatch = await SendNetworkAsync(
                   owner,
                   HttpMethod.Patch,
                   $"/api/calendar/calendars/{sharedCalendarId}",
                   new { name = "Cross org rename" },
                   ownerCsrf,
                   "cross-org-patch"))
        {
            Assert.Equal(HttpStatusCode.NotFound, foreignPatch.StatusCode);
        }

        using (var foreignList = await owner.GetAsync("/api/calendar/calendars"))
        {
            Assert.Equal(HttpStatusCode.OK, foreignList.StatusCode);
            using var body = JsonDocument.Parse(await foreignList.Content.ReadAsStringAsync());
            Assert.Equal(0, body.RootElement.GetProperty("calendars").GetArrayLength());
        }

        using (var switchBack = await SendNetworkAsync(
                   owner,
                   HttpMethod.Put,
                   "/api/organizations/active",
                   new { organizationId = OrganizationIds.LocalOrganization },
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, switchBack.StatusCode);
        }

        using (var restored = await owner.GetAsync($"/api/calendar/calendars/{sharedCalendarId}"))
        {
            Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        }
    }

    private static async Task<(HttpClient Client, string Csrf, string UserId)> CreateUserAsync(
        WebServerHandle server,
        HttpClient owner,
        string ownerCsrf,
        string displayName,
        string loginName,
        string password,
        string[] roles)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/users")
        {
            Content = JsonContent.Create(new { displayName, loginName, password, roles }),
        };
        request.Headers.Add("X-CSRF-Token", ownerCsrf);
        using var response = await owner.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var userId = ReadId(response, "userId");
        var client = Client(server);
        var (_, csrf) = await LoginAsync(client, loginName, password);
        return (client, csrf, userId);
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, string expectedCode)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(expectedCode, body.RootElement.GetProperty("code").GetString());
        Assert.Equal((int)response.StatusCode, body.RootElement.GetProperty("status").GetInt32());
    }

    private static string ReadId(HttpResponseMessage response, string property)
    {
        using var body = JsonDocument.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
        return body.RootElement.GetProperty(property).GetString()!;
    }

    private static string FormatUtc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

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
        using var response = await client.PostAsJsonAsync(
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
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            Mode = SecurityMode.Network,
            CreateCertificate = true,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
        });

    private static HttpClient Client(WebServerHandle server)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new System.Net.CookieContainer(),
            AllowAutoRedirect = true,
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(
                        new System.Security.Cryptography.X509Certificates.X509Certificate2(certificate)),
                    server.Fingerprint,
                    StringComparison.Ordinal),
        };
        return new HttpClient(handler) { BaseAddress = server.BaseAddress };
    }

    private static async Task<(HttpResponseMessage Response, string Csrf)> LoginAsync(
        HttpClient client,
        string name,
        string password)
    {
        var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { name, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = response.Headers
            .GetValues("Set-Cookie")
            .SelectMany(value => value.Split(','))
            .First(value => value.TrimStart().StartsWith(
                $"{SecurityService.CsrfCookie}=",
                StringComparison.Ordinal));
        var pair = cookie.TrimStart().Split(';')[0];
        return (response, pair[(pair.IndexOf('=') + 1)..]);
    }

    private static async Task<HttpResponseMessage> SendNetworkAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string csrf,
        string? idempotencyKey = null,
        string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("X-CSRF-Token", csrf);
        if (idempotencyKey is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request);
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
                "storyforge-calendar-rbac-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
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
