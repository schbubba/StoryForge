using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.Calendar;
using StoryForge.Conductor.Projects;
using StoryForge.Core.Projects;
using StoryForge.Core.Users;

namespace StoryForge.Tests;

/// <summary>
/// Calendar resource-scope checks: personal owner-only access, shared calendar
/// writes, project access, private event detail visibility and cross-organization
/// 404 isolation.
/// </summary>
public sealed class CalendarAccessPolicyTests
{
    [Fact]
    public void Personal_calendars_are_owner_only_with_no_manager_or_admin_backdoor()
    {
        using var fixture = new Fixture();
        var policy = fixture.Policy;

        AssertAllowed(policy.AuthorizeCalendar(
            fixture.Principal(fixture.Contributor),
            fixture.Personal.CalendarId,
            CalendarAccessLevel.Read));
        AssertAllowed(policy.AuthorizeCalendar(
            fixture.Principal(fixture.Contributor),
            fixture.Personal.CalendarId,
            CalendarAccessLevel.Write));
        AssertAllowed(policy.AuthorizeCalendar(
            fixture.Principal(fixture.Contributor),
            fixture.Personal.CalendarId,
            CalendarAccessLevel.Manage));

        foreach (var other in new[]
                 {
                     fixture.Owner,
                     fixture.Admin,
                     fixture.Manager,
                     fixture.Viewer,
                 })
        {
            var decision = policy.AuthorizeCalendar(
                fixture.Principal(other),
                fixture.Personal.CalendarId,
                CalendarAccessLevel.Read);
            Assert.Equal(CalendarAccessOutcome.NotFound, decision.Outcome);
            Assert.Equal(404, decision.StatusCode);
        }

        var viewerRead = policy.AuthorizeCalendar(
            fixture.Principal(fixture.Viewer),
            fixture.ViewerPersonal.CalendarId,
            CalendarAccessLevel.Read);
        AssertAllowed(viewerRead);
        var viewerWrite = policy.AuthorizeCalendar(
            fixture.Principal(fixture.Viewer),
            fixture.ViewerPersonal.CalendarId,
            CalendarAccessLevel.Write);
        Assert.Equal(CalendarAccessOutcome.Forbidden, viewerWrite.Outcome);
        Assert.Equal(403, viewerWrite.StatusCode);

        var personalEvent = policy.AuthorizeEvent(
            fixture.Principal(fixture.Contributor),
            fixture.PersonalEvent.EventId,
            CalendarAccessLevel.Read);
        Assert.True(personalEvent.IsAllowed);
        Assert.True(personalEvent.DetailsVisible);
        Assert.False(personalEvent.IsBusyProjection);
        Assert.NotNull(personalEvent.Event);

        foreach (var other in new[]
                 {
                     fixture.Owner,
                     fixture.Admin,
                     fixture.Manager,
                     fixture.Viewer,
                 })
        {
            var decision = policy.AuthorizeEvent(
                fixture.Principal(other),
                fixture.PersonalEvent.EventId,
                CalendarAccessLevel.Read);
            Assert.Equal(CalendarAccessOutcome.NotFound, decision.Decision.Outcome);
            Assert.Null(decision.Event);
        }
    }

    [Fact]
    public void Shared_calendar_writes_follow_roles_and_viewer_is_read_only()
    {
        using var fixture = new Fixture();
        var policy = fixture.Policy;
        var calendarId = fixture.OrgCalendar.CalendarId;

        foreach (var user in new[]
                 {
                     fixture.Owner,
                     fixture.Admin,
                     fixture.Manager,
                     fixture.Contributor,
                     fixture.Viewer,
                 })
        {
            AssertAllowed(policy.AuthorizeCalendar(
                fixture.Principal(user),
                calendarId,
                CalendarAccessLevel.Read));
        }

        foreach (var user in new[]
                 {
                     fixture.Owner,
                     fixture.Admin,
                     fixture.Manager,
                     fixture.Contributor,
                 })
        {
            AssertAllowed(policy.AuthorizeCalendar(
                fixture.Principal(user),
                calendarId,
                CalendarAccessLevel.Write));
        }

        var viewerWrite = policy.AuthorizeCalendar(
            fixture.Principal(fixture.Viewer),
            calendarId,
            CalendarAccessLevel.Write);
        Assert.Equal(CalendarAccessOutcome.Forbidden, viewerWrite.Outcome);
        var viewerManage = policy.AuthorizeCalendar(
            fixture.Principal(fixture.Viewer),
            calendarId,
            CalendarAccessLevel.Manage);
        Assert.Equal(CalendarAccessOutcome.Forbidden, viewerManage.Outcome);

        foreach (var user in new[]
                 {
                     fixture.Owner,
                     fixture.Admin,
                     fixture.Manager,
                 })
        {
            AssertAllowed(policy.AuthorizeCalendar(
                fixture.Principal(user),
                calendarId,
                CalendarAccessLevel.Manage));
        }

        var contributorManage = policy.AuthorizeCalendar(
            fixture.Principal(fixture.Contributor),
            calendarId,
            CalendarAccessLevel.Manage);
        Assert.Equal(CalendarAccessOutcome.Forbidden, contributorManage.Outcome);

        var viewerEventWrite = policy.AuthorizeEvent(
            fixture.Principal(fixture.Viewer),
            fixture.DefaultEvent.EventId,
            CalendarAccessLevel.Write);
        Assert.Equal(CalendarAccessOutcome.Forbidden, viewerEventWrite.Decision.Outcome);
        AssertAllowed(policy.AuthorizeEvent(
            fixture.Principal(fixture.Contributor),
            fixture.DefaultEvent.EventId,
            CalendarAccessLevel.Write).Decision);
    }

    [Fact]
    public void Private_shared_event_details_stay_with_organizer_and_participants()
    {
        using var fixture = new Fixture();
        var policy = fixture.Policy;

        var organizer = policy.AuthorizeEvent(
            fixture.Principal(fixture.Contributor),
            fixture.PrivateEvent.EventId,
            CalendarAccessLevel.Read);
        Assert.True(organizer.IsAllowed);
        Assert.True(organizer.DetailsVisible);
        Assert.NotNull(organizer.Event);

        var participant = policy.AuthorizeEvent(
            fixture.Principal(fixture.Participant),
            fixture.PrivateEvent.EventId,
            CalendarAccessLevel.Read);
        Assert.True(participant.IsAllowed);
        Assert.True(participant.DetailsVisible);
        Assert.NotNull(participant.Event);

        foreach (var user in new[]
                 {
                     fixture.Owner,
                     fixture.Admin,
                     fixture.Manager,
                     fixture.Viewer,
                 })
        {
            var busy = policy.AuthorizeEvent(
                fixture.Principal(user),
                fixture.PrivateEvent.EventId,
                CalendarAccessLevel.Read);
            Assert.True(busy.IsAllowed);
            Assert.False(busy.DetailsVisible);
            Assert.True(busy.IsBusyProjection);
            Assert.Null(busy.Event);
        }

        var organizerWrite = policy.AuthorizeEvent(
            fixture.Principal(fixture.Contributor),
            fixture.PrivateEvent.EventId,
            CalendarAccessLevel.Write);
        Assert.True(organizerWrite.IsAllowed);
        Assert.True(organizerWrite.DetailsVisible);

        foreach (var user in new[]
                 {
                     fixture.Owner,
                     fixture.Admin,
                     fixture.Manager,
                 })
        {
            var denied = policy.AuthorizeEvent(
                fixture.Principal(user),
                fixture.PrivateEvent.EventId,
                CalendarAccessLevel.Write);
            Assert.Equal(CalendarAccessOutcome.Forbidden, denied.Decision.Outcome);
            Assert.Null(denied.Event);
        }

        // A Viewer participant can read the private details but still cannot
        // write because the role has no calendar.write permission.
        var participantWrite = policy.AuthorizeEvent(
            fixture.Principal(fixture.Participant),
            fixture.PrivateEvent.EventId,
            CalendarAccessLevel.Write);
        Assert.Equal(CalendarAccessOutcome.Forbidden, participantWrite.Decision.Outcome);
    }

    [Fact]
    public void Project_calendar_access_requires_project_access_and_archived_projects_are_read_only()
    {
        using var fixture = new Fixture();
        var policy = fixture.Policy;
        var calendarId = fixture.ProjectCalendar.CalendarId;

        var projectContributor = fixture.Principal(fixture.ProjectContributor);
        AssertAllowed(policy.AuthorizeCalendar(
            projectContributor,
            calendarId,
            CalendarAccessLevel.Read));
        AssertAllowed(policy.AuthorizeCalendar(
            projectContributor,
            calendarId,
            CalendarAccessLevel.Write));
        var manage = policy.AuthorizeCalendar(
            projectContributor,
            calendarId,
            CalendarAccessLevel.Manage);
        Assert.Equal(CalendarAccessOutcome.Forbidden, manage.Outcome);

        var projectManager = fixture.Principal(fixture.ProjectManager);
        AssertAllowed(policy.AuthorizeCalendar(
            projectManager,
            calendarId,
            CalendarAccessLevel.Manage));

        // Organization roles apply to every project in the organization.
        AssertAllowed(policy.AuthorizeCalendar(
            fixture.Principal(fixture.Contributor),
            calendarId,
            CalendarAccessLevel.Write));
        var viewerWrite = policy.AuthorizeCalendar(
            fixture.Principal(fixture.Viewer),
            calendarId,
            CalendarAccessLevel.Write);
        Assert.Equal(CalendarAccessOutcome.Forbidden, viewerWrite.Outcome);

        // A user outside the organization gets 404 for the project calendar.
        var outsider = policy.AuthorizeCalendar(
            fixture.Principal(fixture.OtherOwner),
            calendarId,
            CalendarAccessLevel.Read);
        Assert.Equal(CalendarAccessOutcome.NotFound, outsider.Outcome);
        Assert.Equal(404, outsider.StatusCode);

        var archivedId = fixture.ProjectArchivedCalendar.CalendarId;
        AssertAllowed(policy.AuthorizeCalendar(
            fixture.Principal(fixture.Owner),
            archivedId,
            CalendarAccessLevel.Read));
        var archivedWrite = policy.AuthorizeCalendar(
            fixture.Principal(fixture.Owner),
            archivedId,
            CalendarAccessLevel.Write);
        Assert.Equal(CalendarAccessOutcome.Forbidden, archivedWrite.Outcome);
        Assert.Equal("calendar.project_archived", archivedWrite.Code);

        var archivedCalendarWrite = policy.AuthorizeCalendar(
            fixture.Principal(fixture.Owner),
            fixture.OrgArchived.CalendarId,
            CalendarAccessLevel.Write);
        Assert.Equal(CalendarAccessOutcome.Forbidden, archivedCalendarWrite.Outcome);
        Assert.Equal("calendar.archived", archivedCalendarWrite.Code);
        AssertAllowed(policy.AuthorizeCalendar(
            fixture.Principal(fixture.Owner),
            fixture.OrgArchived.CalendarId,
            CalendarAccessLevel.Read));
    }

    [Fact]
    public void Cross_organization_calendar_and_event_ids_return_not_found()
    {
        using var fixture = new Fixture();
        var policy = fixture.Policy;
        var ownerA = fixture.Principal(fixture.Owner);

        foreach (var calendarId in new[]
                 {
                     fixture.OtherCalendar.CalendarId,
                     "cal_missing",
                 })
        {
            var decision = policy.AuthorizeCalendar(
                ownerA,
                calendarId,
                CalendarAccessLevel.Read);
            Assert.Equal(CalendarAccessOutcome.NotFound, decision.Outcome);
            Assert.Equal(404, decision.StatusCode);
        }

        var crossOrgEvent = policy.AuthorizeEvent(
            ownerA,
            fixture.OtherEvent.EventId,
            CalendarAccessLevel.Read);
        Assert.Equal(CalendarAccessOutcome.NotFound, crossOrgEvent.Decision.Outcome);
        Assert.Null(crossOrgEvent.Event);

        var ownerB = policy.AuthorizeEvent(
            fixture.Principal(fixture.OtherOwner),
            fixture.OtherEvent.EventId,
            CalendarAccessLevel.Read);
        Assert.True(ownerB.IsAllowed);
        Assert.True(ownerB.DetailsVisible);
    }

    [Fact]
    public void Service_identities_are_forbidden_even_with_broad_scope_permissions()
    {
        using var fixture = new Fixture();
        var service = new RbacPrincipal(
            RbacPrincipal.ServiceType,
            "svc_calendar",
            RbacCatalog.PermissionsForScopes(["read", "run", "approve"]));
        var serviceWithAdminScope = new RbacPrincipal(
            RbacPrincipal.ServiceType,
            "svc_calendar_admin",
            RbacCatalog.PermissionsForScopes(["admin"]));

        foreach (var principal in new[] { service, serviceWithAdminScope })
        {
            var calendar = fixture.Policy.AuthorizeCalendar(
                principal,
                fixture.OrgCalendar.CalendarId,
                CalendarAccessLevel.Read);
            Assert.Equal(CalendarAccessOutcome.Forbidden, calendar.Outcome);
            Assert.Equal("calendar.human_only", calendar.Code);

            var calendarEvent = fixture.Policy.AuthorizeEvent(
                principal,
                fixture.DefaultEvent.EventId,
                CalendarAccessLevel.Read);
            Assert.Equal(CalendarAccessOutcome.Forbidden, calendarEvent.Decision.Outcome);
            Assert.Equal("calendar.human_only", calendarEvent.Decision.Code);
        }
    }

    private static void AssertAllowed(CalendarAccessDecision decision)
    {
        Assert.True(decision.IsAllowed, decision.Code);
        Assert.Equal(CalendarAccessOutcome.Allowed, decision.Outcome);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly TempDirectory _temp = new();

        public Fixture()
        {
            Security = new SecurityStore(Path.Combine(_temp.Path, "app.db"));
            Projects = new ProjectStore(Path.Combine(_temp.Path, "runs.db"));
            var directory = new HostCalendarDirectory(Security, Projects);
            Calendars = new CalendarStore(
                Path.Combine(_temp.Path, "calendar.db"),
                directory);
            Rbac = new RbacService(Security, Projects);
            Policy = new CalendarAccessPolicy(Rbac, Calendars);

            Owner = Security.CreateUserAccount("Calendar owner", "calowner", "salt", "hash");
            Admin = Security.CreateUserAccount("Calendar admin", "caladmin", "salt", "hash");
            Manager = Security.CreateUserAccount("Calendar manager", "calmanager", "salt", "hash");
            Contributor = Security.CreateUserAccount(
                "Calendar contributor",
                "calcontributor",
                "salt",
                "hash");
            Viewer = Security.CreateUserAccount("Calendar viewer", "calviewer", "salt", "hash");
            Participant = Security.CreateUserAccount(
                "Calendar participant",
                "calparticipant",
                "salt",
                "hash");
            ProjectContributor = Security.CreateUserAccount(
                "Calendar project contributor",
                "calprojcontributor",
                "salt",
                "hash");
            ProjectManager = Security.CreateUserAccount(
                "Calendar project manager",
                "calprojmanager",
                "salt",
                "hash");
            OtherOwner = Security.CreateUserAccount(
                "Other calendar owner",
                "calother",
                "salt",
                "hash");

            Org = Security.CreateOrganization("Calendar org", null, Owner.UserId);
            Security.AddOrganizationMemberRoles(
                Org.OrganizationId,
                Admin.UserId,
                [RbacRoles.Administrator],
                Owner.UserId);
            Security.AddOrganizationMemberRoles(
                Org.OrganizationId,
                Manager.UserId,
                [RbacRoles.Manager],
                Owner.UserId);
            Security.AddOrganizationMemberRoles(
                Org.OrganizationId,
                Contributor.UserId,
                [RbacRoles.Contributor],
                Owner.UserId);
            foreach (var viewer in new[]
                     {
                         Viewer,
                         Participant,
                         ProjectContributor,
                         ProjectManager,
                     })
            {
                Security.AddOrganizationMemberRoles(
                    Org.OrganizationId,
                    viewer.UserId,
                    [RbacRoles.Viewer],
                    Owner.UserId);
            }

            OtherOrg = Security.CreateOrganization("Other org", null, OtherOwner.UserId);

            Project = Projects.CreateInOrganization(
                "Calendar project",
                null,
                null,
                Owner.UserId,
                Org.OrganizationId);
            Security.SetProjectRoleAssignments(
                Org.OrganizationId,
                Project.ProjectId,
                RbacPrincipal.UserType,
                ProjectContributor.UserId,
                [RbacRoles.Contributor],
                Owner.UserId);
            Security.SetProjectRoleAssignments(
                Org.OrganizationId,
                Project.ProjectId,
                RbacPrincipal.UserType,
                ProjectManager.UserId,
                [RbacRoles.Manager],
                Owner.UserId);
            ArchivedProject = Projects.CreateInOrganization(
                "Archived calendar project",
                null,
                null,
                Owner.UserId,
                Org.OrganizationId);

            var baseTime = CalendarTestSupport.BaseTime;
            Personal = Calendars.CreateCalendar(CalendarTestSupport.PersonalCalendar(
                calendarId: "cal_personal_contrib",
                organizationId: Org.OrganizationId,
                ownerUserId: Contributor.UserId));
            ViewerPersonal = Calendars.CreateCalendar(CalendarTestSupport.PersonalCalendar(
                calendarId: "cal_personal_viewer",
                organizationId: Org.OrganizationId,
                ownerUserId: Viewer.UserId));
            OrgCalendar = Calendars.CreateCalendar(CalendarTestSupport.SharedCalendar(
                calendarId: "cal_org",
                organizationId: Org.OrganizationId));
            OrgArchived = Calendars.CreateCalendar(CalendarTestSupport.SharedCalendar(
                calendarId: "cal_org_archived",
                organizationId: Org.OrganizationId));
            OrgArchived = Calendars.ArchiveCalendar(
                Org.OrganizationId,
                OrgArchived.CalendarId,
                1,
                baseTime.AddHours(1));
            ProjectCalendar = Calendars.CreateCalendar(CalendarTestSupport.SharedCalendar(
                scope: CalendarScope.Project,
                calendarId: "cal_project",
                organizationId: Org.OrganizationId,
                projectId: Project.ProjectId));
            ProjectArchivedCalendar = Calendars.CreateCalendar(CalendarTestSupport.SharedCalendar(
                scope: CalendarScope.Project,
                calendarId: "cal_project_archived",
                organizationId: Org.OrganizationId,
                projectId: ArchivedProject.ProjectId));
            Projects.SetStatus(ArchivedProject.ProjectId, ProjectStatuses.Archived);
            OtherCalendar = Calendars.CreateCalendar(CalendarTestSupport.SharedCalendar(
                calendarId: "cal_other",
                organizationId: OtherOrg.OrganizationId));

            DefaultEvent = Calendars.CreateEvent(CalendarTestSupport.EventRecord(
                OrgCalendar,
                eventId: "cevt_default",
                organizerUserId: Contributor.UserId,
                title: "Planning"), baseTime);
            PrivateEvent = Calendars.CreateEvent(CalendarTestSupport.EventRecord(
                OrgCalendar,
                eventId: "cevt_private",
                organizerUserId: Contributor.UserId,
                visibility: CalendarEventVisibility.Private,
                participants:
                [
                    new CalendarParticipant(
                        Participant.UserId,
                        CalendarParticipantRole.Attendee,
                        CalendarParticipantResponse.Pending),
                ],
                title: "Private review"), baseTime);
            PersonalEvent = Calendars.CreateEvent(CalendarTestSupport.EventRecord(
                Personal,
                eventId: "cevt_personal",
                organizerUserId: Contributor.UserId,
                visibility: CalendarEventVisibility.Private,
                title: "Personal event"), baseTime);
            OtherEvent = Calendars.CreateEvent(CalendarTestSupport.EventRecord(
                OtherCalendar,
                eventId: "cevt_other",
                organizerUserId: OtherOwner.UserId,
                title: "Other org event"), baseTime);
        }

        public SecurityStore Security { get; }

        public ProjectStore Projects { get; }

        public CalendarStore Calendars { get; }

        public RbacService Rbac { get; }

        public CalendarAccessPolicy Policy { get; }

        public UserRecord Owner { get; }

        public UserRecord Admin { get; }

        public UserRecord Manager { get; }

        public UserRecord Contributor { get; }

        public UserRecord Viewer { get; }

        public UserRecord Participant { get; }

        public UserRecord ProjectContributor { get; }

        public UserRecord ProjectManager { get; }

        public UserRecord OtherOwner { get; }

        public OrganizationRecord Org { get; }

        public OrganizationRecord OtherOrg { get; }

        public ProjectRecord Project { get; }

        public ProjectRecord ArchivedProject { get; }

        public CalendarRecord Personal { get; }

        public CalendarRecord ViewerPersonal { get; }

        public CalendarRecord OrgCalendar { get; }

        public CalendarRecord OrgArchived { get; }

        public CalendarRecord ProjectCalendar { get; }

        public CalendarRecord ProjectArchivedCalendar { get; }

        public CalendarRecord OtherCalendar { get; }

        public CalendarEventRecord DefaultEvent { get; }

        public CalendarEventRecord PrivateEvent { get; }

        public CalendarEventRecord PersonalEvent { get; }

        public CalendarEventRecord OtherEvent { get; }

        public RbacPrincipal Principal(UserRecord user) =>
            new(RbacPrincipal.UserType, user.UserId);

        public void Dispose() => _temp.Dispose();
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
