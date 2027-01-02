using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using CronusFlow.App.Web;
using CronusFlow.Calendar;
using CronusFlow.Calendar.Data;
using CronusFlow.Conductor.Workflows;
using CronusFlow.Core.Artifacts;
using CronusFlow.Core.Workflows;
using CronusFlow.Data;
using CronusFlow.Databases;
using CronusFlow.Email;
using CronusFlow.Email.Data;
using CronusFlow.Reporting;
using CronusFlow.Reporting.Data;
using CronusFlow.Webhooks;
using CronusFlow.Databases.Data;
using CronusFlow.Webhooks.Data;
using CronusFlow.Operations;
using CronusFlow.Operations.Data;
using CronusFlow.Organization;
using CronusFlow.Organization.Data;
using CronusFlow.Platform;
using CronusFlow.Platform.Data;
using CronusFlow.Workforce;
using CronusFlow.Workforce.Data;

namespace CronusFlow.Tests;

/// <summary>
/// The platform assemblies must stay independent of any domain package.
/// </summary>
public sealed class ArchitectureBoundaryTests
{
    [Fact]
    public void Core_does_not_reference_the_conductor()
    {
        var references = typeof(ArtifactGraph).Assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name);

        Assert.DoesNotContain("CronusFlow.Conductor", references);
    }

    [Fact]
    public void Core_does_not_grant_internals_to_another_cronusflow_assembly()
    {
        var friends = typeof(ArtifactGraph).Assembly
            .GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(attribute => attribute.AssemblyName);

        Assert.DoesNotContain("CronusFlow.Conductor", friends);
        Assert.DoesNotContain("CronusFlow.App", friends);
    }

    [Fact]
    public void Platform_graph_types_are_owned_by_the_core_assembly()
    {
        Assert.Equal(
            "CronusFlow.Core",
            typeof(ArtifactGraph).Assembly.GetName().Name);
        Assert.Equal(
            "CronusFlow.Core",
            typeof(ArtifactDiff).Assembly.GetName().Name);
    }

    [Fact]
    public void Workflow_contracts_are_owned_by_the_core_assembly()
    {
        Assert.Equal(
            "CronusFlow.Core",
            typeof(WorkflowStepTypeDefinition).Assembly.GetName().Name);
        Assert.Equal(
            "CronusFlow.Core",
            typeof(WorkflowCapabilityDefinition).Assembly.GetName().Name);
        Assert.Equal(
            "CronusFlow.Conductor",
            typeof(WorkflowPackage).Assembly.GetName().Name);
    }

    [Fact]
    public void App_references_operations_and_operations_does_not_reference_app_or_conductor()
    {
        var appReferences = typeof(WebCommand).Assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name);
        var operationsReferences = typeof(IOperationsStore).Assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name);

        Assert.Contains("CronusFlow.Operations", appReferences);
        Assert.Contains("CronusFlow.Operations.Data", appReferences);
        Assert.DoesNotContain("CronusFlow.App", operationsReferences);
        Assert.DoesNotContain("CronusFlow.Conductor", operationsReferences);
    }

    [Fact]
    public void Conductor_and_core_do_not_reference_operations()
    {
        foreach (var assembly in new[]
                 {
                     typeof(WorkflowPackage).Assembly,
                     typeof(ArtifactGraph).Assembly,
                 })
        {
            var references = assembly
                .GetReferencedAssemblies()
                .Select(reference => reference.Name);
            Assert.DoesNotContain("CronusFlow.Operations", references);
        }
    }

    [Fact]
    public void Calendar_references_core_and_app_references_calendar_but_other_modules_do_not()
    {
        var calendarReferences = typeof(CalendarRecord).Assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name)
            .ToArray();
        Assert.Contains("CronusFlow.Core", calendarReferences);
        Assert.DoesNotContain("Microsoft.Data.Sqlite", calendarReferences);
        Assert.DoesNotContain("Microsoft.EntityFrameworkCore", calendarReferences);
        foreach (var forbidden in new[]
                 {
                     "CronusFlow.Operations",
                     "CronusFlow.Conductor",
                     "CronusFlow.Reporting",
                     "CronusFlow.App",
                 })
        {
            Assert.DoesNotContain(forbidden, calendarReferences);
        }

        var appReferences = typeof(WebCommand).Assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name)
            .ToArray();
        Assert.Contains("CronusFlow.Calendar", appReferences);
        Assert.Contains("CronusFlow.Calendar.Data", appReferences);
        foreach (var assembly in new[]
                 {
                     typeof(IOperationsStore).Assembly,
                     typeof(WorkflowPackage).Assembly,
                     typeof(ArtifactGraph).Assembly,
                 })
        {
            var references = assembly
                .GetReferencedAssemblies()
                .Select(reference => reference.Name);
            Assert.DoesNotContain("CronusFlow.Calendar", references);
        }
    }

    [Fact]
    public void Calendar_domain_has_no_sqlite_writer_and_host_names_calendar_db_only_for_lifecycle()
    {
        var root = RepositoryRoot();
        var sourceDirectory = Path.Combine(root, "dotnet", "src", "CronusFlow.Calendar");
        var sqliteFiles = Directory
            .GetFiles(sourceDirectory, "*.cs", SearchOption.AllDirectories)
            .Where(path =>
            {
                var text = File.ReadAllText(path);
                return text.Contains("Microsoft.Data.Sqlite", StringComparison.Ordinal)
                    || text.Contains("SqliteConnection", StringComparison.Ordinal);
            })
            .Select(path => Path.GetRelativePath(sourceDirectory, path).Replace('\\', '/'))
            .ToArray();
        Assert.Empty(sqliteFiles);

        // The pure domain files stay free of host, route and provider code and
        // never open another module's database.
        foreach (var file in Directory.GetFiles(sourceDirectory, "*.cs", SearchOption.TopDirectoryOnly))
        {
            var text = File.ReadAllText(file);
            foreach (var forbidden in new[]
                     {
                         "Microsoft.Data.Sqlite",
                         "SqliteConnection",
                         "MapGet(",
                         "MapPost(",
                         "MapPut(",
                         "MapDelete(",
                         "WebApplication",
                         "RequireAuthorization",
                         "OAuth",
                         "GoogleCalendar",
                         "EventKit",
                         "CalDav",
                         "\"operations.db\"",
                         "\"reporting.db\"",
                         "\"calendar.db\"",
                         "\"runs.db\"",
                         "\"app.db\"",
                     })
            {
                Assert.DoesNotContain(forbidden, text, StringComparison.Ordinal);
            }
        }

        foreach (var file in Directory.GetFiles(sourceDirectory, "*.cs", SearchOption.TopDirectoryOnly))
        {
            var text = File.ReadAllText(file);
            foreach (var forbidden in new[]
                     {
                         "\"operations.db\"",
                         "\"reporting.db\"",
                         "\"inference.db\"",
                         "\"rate-limits.db\"",
                         "\"audit.db\"",
                         "ATTACH DATABASE",
                     })
            {
                Assert.DoesNotContain(forbidden, text, StringComparison.Ordinal);
            }
        }

        var project = File.ReadAllText(Path.Combine(
            sourceDirectory,
            "CronusFlow.Calendar.csproj"));
        Assert.Contains("CronusFlow.Core.csproj", project, StringComparison.Ordinal);
        Assert.DoesNotContain("Microsoft.Data.Sqlite", project, StringComparison.Ordinal);
        Assert.DoesNotContain("Microsoft.EntityFrameworkCore", project, StringComparison.Ordinal);

        var calendarDatabaseFiles = Directory
            .GetFiles(
                Path.Combine(root, "dotnet", "src", "CronusFlow.App"),
                "*.cs",
                SearchOption.AllDirectories)
            .Where(path => File.ReadAllText(path).Contains(
                "\"calendar.db\"",
                StringComparison.Ordinal))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            [
                "dotnet/src/CronusFlow.App/Web/Settings/FullInstanceBackupService.cs",
                "dotnet/src/CronusFlow.App/Web/WebCommand.cs",
            ],
            calendarDatabaseFiles);
    }

    [Fact]
    public void Operations_domain_has_no_sqlite_writer_and_host_names_operations_db_only_for_lifecycle()
    {
        var root = RepositoryRoot();
        var sourceDirectory = Path.Combine(root, "dotnet", "src", "CronusFlow.Operations");
        var sqliteFiles = Directory
            .GetFiles(sourceDirectory, "*.cs", SearchOption.AllDirectories)
            .Where(path =>
            {
                var text = File.ReadAllText(path);
                return text.Contains("Microsoft.Data.Sqlite", StringComparison.Ordinal)
                    || text.Contains("SqliteConnection", StringComparison.Ordinal);
            })
            .Select(path => Path.GetRelativePath(sourceDirectory, path).Replace('\\', '/'))
            .ToArray();
        Assert.Empty(sqliteFiles);

        var operationsDatabaseFiles = Directory
            .GetFiles(
                Path.Combine(root, "dotnet", "src", "CronusFlow.App"),
                "*.cs",
                SearchOption.AllDirectories)
            .Where(path => File.ReadAllText(path).Contains(
                "\"operations.db\"",
                StringComparison.Ordinal))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        // WebCommand owns the operations store; the full-instance backup service
        // may name the same database to snapshot and restore it consistently.
        Assert.Equal(
            [
                "dotnet/src/CronusFlow.App/Web/Settings/FullInstanceBackupService.cs",
                "dotnet/src/CronusFlow.App/Web/WebCommand.cs",
            ],
            operationsDatabaseFiles);
    }

    [Fact]
    public void Data_foundation_is_shared_infrastructure_and_domain_modules_stay_ef_free()
    {
        var dataAssembly = typeof(CronusFlowDataOptions).Assembly;
        Assert.All(
            dataAssembly.GetReferencedAssemblies(),
            reference => Assert.False(
                reference.Name?.StartsWith("CronusFlow.", StringComparison.Ordinal) == true,
                $"CronusFlow.Data must not reference module {reference.Name}."));
        Assert.All(
            dataAssembly.GetTypes().Where(type =>
                type.IsPublic
                && !type.IsNested
                && type.Namespace is not null
                && !type.Namespace.StartsWith("Coverlet.", StringComparison.Ordinal)),
            type => Assert.Equal("CronusFlow.Data", type.Namespace));
        Assert.DoesNotContain(
            dataAssembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && !type.IsAbstract);

        foreach (var assembly in new[]
                 {
                     typeof(ArtifactGraph).Assembly,
                     typeof(CalendarRecord).Assembly,
                     typeof(IOperationsStore).Assembly,
                     typeof(DatabaseIds).Assembly,
                     typeof(CronusFlow.Email.EmailLimits).Assembly,
                     typeof(CronusFlow.Webhooks.WebhookSubscriptionRecord).Assembly,
                     typeof(CronusFlow.Reporting.ReportingException).Assembly,
                     typeof(CronusFlow.Organization.OrganizationRecord).Assembly,
                     typeof(WorkforceMemberService).Assembly,
                     typeof(PlatformRules).Assembly,
                     typeof(WorkflowPackage).Assembly,
                 })
        {
            var references = assembly.GetReferencedAssemblies().Select(item => item.Name).ToArray();
            Assert.DoesNotContain("Microsoft.EntityFrameworkCore", references);
            Assert.DoesNotContain("Microsoft.EntityFrameworkCore.Sqlite", references);
            Assert.DoesNotContain("CronusFlow.Data", references);
            Assert.DoesNotContain("CronusFlow.Calendar.Data", references);
            Assert.DoesNotContain("CronusFlow.Databases.Data", references);
            Assert.DoesNotContain("CronusFlow.Email.Data", references);
            Assert.DoesNotContain("CronusFlow.Reporting.Data", references);
            Assert.DoesNotContain("CronusFlow.Webhooks.Data", references);
            Assert.DoesNotContain("CronusFlow.Operations.Data", references);
            Assert.DoesNotContain("CronusFlow.Organization.Data", references);
            Assert.DoesNotContain("CronusFlow.Workforce.Data", references);
            Assert.DoesNotContain(
                assembly.GetTypes(),
                type => typeof(DbContext).IsAssignableFrom(type));
        }

        var appReferences = typeof(WebCommand).Assembly.GetReferencedAssemblies().Select(item => item.Name).ToArray();
        Assert.Contains("CronusFlow.Data", appReferences);
        Assert.Contains("CronusFlow.Calendar.Data", appReferences);
        Assert.Contains("CronusFlow.Databases.Data", appReferences);
        Assert.Contains("CronusFlow.Email.Data", appReferences);
        Assert.Contains("CronusFlow.Reporting.Data", appReferences);
        Assert.Contains("CronusFlow.Webhooks.Data", appReferences);
        Assert.Contains("CronusFlow.Operations.Data", appReferences);
        Assert.Contains("CronusFlow.Organization.Data", appReferences);
        Assert.Contains("CronusFlow.Platform.Data", appReferences);
        Assert.Contains("CronusFlow.Platform", appReferences);
        Assert.Contains("CronusFlow.HostedData", appReferences);
        Assert.Contains("CronusFlow.Workforce.Data", appReferences);
        Assert.DoesNotContain("CronusFlow.Data.PostgreSql", appReferences);
        Assert.DoesNotContain("CronusFlow.Databases.Data.PostgreSql", appReferences);
        Assert.DoesNotContain("CronusFlow.Organization.Data.SqlServer", appReferences);
        Assert.DoesNotContain("CronusFlow.Data.SqlServer", appReferences);
        Assert.DoesNotContain("CronusFlow.Platform.Data.SqlServer", appReferences);
        Assert.DoesNotContain("CronusFlow.Workforce.Data.SqlServer", appReferences);
        Assert.DoesNotContain("CronusFlow.Operations.Data.SqlServer", appReferences);
        Assert.DoesNotContain("CronusFlow.Calendar.Data.SqlServer", appReferences);
        Assert.DoesNotContain("CronusFlow.Email.Data.SqlServer", appReferences);
        Assert.DoesNotContain("CronusFlow.Databases.Data.SqlServer", appReferences);
        Assert.DoesNotContain("CronusFlow.Reporting.Data.SqlServer", appReferences);
        Assert.DoesNotContain("CronusFlow.Webhooks.Data.SqlServer", appReferences);
        Assert.DoesNotContain("Microsoft.EntityFrameworkCore.SqlServer", appReferences);
        Assert.DoesNotContain("Microsoft.Data.SqlClient", appReferences);
        Assert.DoesNotContain(
            typeof(WebCommand).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type));
        Assert.DoesNotContain(
            typeof(CronusFlow.Databases.Data.DatabasesDataRegistration).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && type != typeof(DatabasesDbContext));
        Assert.DoesNotContain(
            typeof(WebhooksDataRegistration).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && type != typeof(WebhooksDbContext));
        Assert.DoesNotContain(
            typeof(OperationsModuleDatabase).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && type != typeof(OperationsDbContext));
        Assert.DoesNotContain(
            typeof(CalendarModuleDatabase).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && type != typeof(CalendarDbContext));
        Assert.DoesNotContain(
            typeof(EmailModuleDatabase).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && type != typeof(EmailDbContext));
        Assert.DoesNotContain(
            typeof(ReportingModuleDatabase).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && type != typeof(ReportingDbContext));
        Assert.DoesNotContain(
            typeof(OrganizationModuleDatabase).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && type != typeof(OrganizationDbContext));
        Assert.DoesNotContain(
            typeof(WorkforceModuleDatabase).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && type != typeof(WorkforceDbContext));
        Assert.DoesNotContain(
            typeof(PlatformModuleDatabase).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && type != typeof(PlatformDbContext));
        Assert.DoesNotContain(
            typeof(IDatabasesStore).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type));
        Assert.DoesNotContain(
            typeof(WebhookSubscriptionRecord).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type));
        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(
            typeof(IWebhooksStore),
            typeof(IWebhooksSubscriptionRepository),
            typeof(IWebhooksDeliveryRepository),
            typeof(IWebhooksInboundRepository),
            typeof(IWebhooksIdempotencyRepository),
            typeof(IWebhooksReadQueries),
            typeof(IWebhooksTransactionRunner));
        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(
            typeof(IOperationsStore),
            typeof(ICoreDefinitionsOperationsRepository),
            typeof(ICoreWorkOperationsRepository),
            typeof(IRulesOperationsRepository),
            typeof(IAutomationOutboxRepository),
            typeof(IResourcesOperationsRepository),
            typeof(IIntegrationsOperationsRepository));
        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(
            typeof(IDatabasesStore),
            typeof(IDatabasesConnectionRepository),
            typeof(IDatabasesSavedQueryRepository),
            typeof(IDatabasesIdempotencyRepository),
            typeof(IDatabasesAdministrationRepository),
            typeof(IDatabasesReadQueries),
            typeof(IDatabasesTransactionRunner));
        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(
            typeof(ICalendarStore),
            typeof(ICalendarAdministrationRepository),
            typeof(ICalendarCalendarsRepository),
            typeof(ICalendarEventsRepository),
            typeof(ICalendarFeedsRepository),
            typeof(ICalendarSyncRepository),
            typeof(ICalendarReadQueries),
            typeof(ICalendarTransactionRunner));
        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(
            typeof(IEmailStore),
            typeof(IEmailConnectionRepository),
            typeof(IEmailWorkflowRepository),
            typeof(IEmailInboundRepository),
            typeof(IEmailIdempotencyRepository),
            typeof(IEmailReadQueries),
            typeof(IEmailTransactionRunner));
        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(
            typeof(IReportingStore),
            typeof(IReportingDefinitionsRepository),
            typeof(IReportingGenerationRepository),
            typeof(IReportingReadQueries),
            typeof(IReportingTransactionRunner),
            typeof(IReportingTransaction));
        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(
            typeof(IOrganizationRepository),
            typeof(IOrganizationAdministrationRepository));
        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(
            typeof(IPlatformOperatorRepository),
            typeof(IAccountRepository),
            typeof(IOwnershipTransferRepository),
            typeof(ITenantLifecycleRepository),
            typeof(ITenantLifecycleService),
            typeof(IProvisioningJobRepository),
            typeof(IProvisioningOperations),
            typeof(ISupportAccessGrantRepository),
            typeof(IDataExportJobRepository),
            typeof(IDeletionJobRepository),
            typeof(IOrganizationProvisioningPort),
            typeof(IPlatformModuleHook),
            typeof(IObjectStorage),
            typeof(IPlatformHealthQuery),
            typeof(IPlatformAuditQuery));
        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(
            typeof(IWorkforceMemberRepository),
            typeof(IWorkforceMemberService),
            typeof(IWorkforceAgentRepository),
            typeof(IWorkforceAgentService),
            typeof(IWorkforceJobRepository),
            typeof(IWorkforceJobService));
        Assert.DoesNotContain(
            typeof(IWorkforceMemberRepository).Assembly.GetReferencedAssemblies(),
            reference => reference.Name is "Microsoft.EntityFrameworkCore"
                or "Microsoft.EntityFrameworkCore.Sqlite"
                or "Microsoft.Data.Sqlite"
                or "CronusFlow.Data"
                or "CronusFlow.Workforce.Data");
        Assert.DoesNotContain(
            typeof(IOrganizationRepository).Assembly.GetReferencedAssemblies(),
            reference => reference.Name is "Microsoft.EntityFrameworkCore"
                or "Microsoft.EntityFrameworkCore.Sqlite"
                or "Microsoft.Data.Sqlite"
                or "CronusFlow.Data"
                or "CronusFlow.Organization.Data");
        Assert.DoesNotContain(
            typeof(IPlatformOperatorRepository).Assembly.GetReferencedAssemblies(),
            reference => reference.Name is "Microsoft.EntityFrameworkCore"
                or "Microsoft.EntityFrameworkCore.Sqlite"
                or "Microsoft.Data.Sqlite"
                or "CronusFlow.Data"
                or "CronusFlow.Platform.Data");
    }

    [Fact]
    public void Only_module_data_projects_and_the_composition_root_reference_CronusFlow_Data_projects()
    {
        var root = RepositoryRoot();
        var referencing = Directory
            .GetFiles(Path.Combine(root, "dotnet"), "*.csproj", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(path =>
            {
                var text = File.ReadAllText(path);
                return text.Contains("CronusFlow.Data.csproj", StringComparison.Ordinal)
                    || text.Contains("CronusFlow.Calendar.Data.csproj", StringComparison.Ordinal)
                    || text.Contains("CronusFlow.Databases.Data.csproj", StringComparison.Ordinal)
                    || text.Contains("CronusFlow.Email.Data.csproj", StringComparison.Ordinal)
                    || text.Contains("CronusFlow.Webhooks.Data.csproj", StringComparison.Ordinal)
                    || text.Contains("CronusFlow.Operations.Data.csproj", StringComparison.Ordinal)
                    || text.Contains("CronusFlow.Organization.Data.csproj", StringComparison.Ordinal)
                    || text.Contains("CronusFlow.Platform.Data.csproj", StringComparison.Ordinal)
                    || text.Contains("CronusFlow.Reporting.Data.csproj", StringComparison.Ordinal)
                    || text.Contains("CronusFlow.Workforce.Data.csproj", StringComparison.Ordinal);
            })
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            [
                "dotnet/src/CronusFlow.App/CronusFlow.App.csproj",
                "dotnet/src/CronusFlow.Calendar.Data.SqlServer/CronusFlow.Calendar.Data.SqlServer.csproj",
                "dotnet/src/CronusFlow.Calendar.Data/CronusFlow.Calendar.Data.csproj",
                "dotnet/src/CronusFlow.Data.PostgreSql/CronusFlow.Data.PostgreSql.csproj",
                "dotnet/src/CronusFlow.Data.SqlServer/CronusFlow.Data.SqlServer.csproj",
                "dotnet/src/CronusFlow.Databases.Data.PostgreSql/CronusFlow.Databases.Data.PostgreSql.csproj",
                "dotnet/src/CronusFlow.Databases.Data.SqlServer/CronusFlow.Databases.Data.SqlServer.csproj",
                "dotnet/src/CronusFlow.Databases.Data/CronusFlow.Databases.Data.csproj",
                "dotnet/src/CronusFlow.Email.Data.SqlServer/CronusFlow.Email.Data.SqlServer.csproj",
                "dotnet/src/CronusFlow.Email.Data/CronusFlow.Email.Data.csproj",
                "dotnet/src/CronusFlow.HostedData/CronusFlow.HostedData.csproj",
                "dotnet/src/CronusFlow.Operations.Data.SqlServer/CronusFlow.Operations.Data.SqlServer.csproj",
                "dotnet/src/CronusFlow.Operations.Data/CronusFlow.Operations.Data.csproj",
                "dotnet/src/CronusFlow.Organization.Data.SqlServer/CronusFlow.Organization.Data.SqlServer.csproj",
                "dotnet/src/CronusFlow.Organization.Data/CronusFlow.Organization.Data.csproj",
                "dotnet/src/CronusFlow.Platform.Data.SqlServer/CronusFlow.Platform.Data.SqlServer.csproj",
                "dotnet/src/CronusFlow.Platform.Data/CronusFlow.Platform.Data.csproj",
                "dotnet/src/CronusFlow.Reporting.Data.SqlServer/CronusFlow.Reporting.Data.SqlServer.csproj",
                "dotnet/src/CronusFlow.Reporting.Data/CronusFlow.Reporting.Data.csproj",
                "dotnet/src/CronusFlow.Webhooks.Data.SqlServer/CronusFlow.Webhooks.Data.SqlServer.csproj",
                "dotnet/src/CronusFlow.Webhooks.Data/CronusFlow.Webhooks.Data.csproj",
                "dotnet/src/CronusFlow.Workforce.Data.SqlServer/CronusFlow.Workforce.Data.SqlServer.csproj",
                "dotnet/src/CronusFlow.Workforce.Data/CronusFlow.Workforce.Data.csproj",
                "dotnet/tests/CronusFlow.Tests/CronusFlow.Tests.csproj",
            ],
            referencing);
    }

    [Fact]
    public void Raw_sql_query_filter_bypasses_and_domain_ef_attributes_are_banned_outside_the_allowlist()
    {
        var root = RepositoryRoot();
        var sourceRoot = Path.Combine(root, "dotnet", "src");
        var forbiddenTokens = new[]
        {
            "IgnoreQueryFilters",
            ".FromSql",
            "ExecuteSqlRaw",
            "ExecuteSql",
            ".SqlQuery",
            "GetDbConnection",
        };
        var allowlisted = new HashSet<string>(StringComparer.Ordinal)
        {
            "dotnet/src/CronusFlow.Databases.Data/DatabasesRollbackOperations.cs",
            // Shared schema initializer: executes only module-provided extension DDL
            // (triggers and provider objects) on a newly created empty database.
            "dotnet/src/CronusFlow.Data/CronusFlowSchema.cs",
            // Module-owned PostgreSQL schema extension DDL, applied only while
            // initializing an empty PostgreSQL module database.
            "dotnet/src/CronusFlow.Databases.Data.PostgreSql/DatabasesPostgreSqlModuleDatabase.cs",
            // Opt-in SQL Server Organization provider: extension DDL, role/permission provisioning and catalog validation.
            "dotnet/src/CronusFlow.Organization.Data.SqlServer/OrganizationSqlServerModuleDatabase.cs",
            "dotnet/src/CronusFlow.Organization.Data.SqlServer/OrganizationSqlServerRoleProvisioning.cs",
            "dotnet/src/CronusFlow.Organization.Data.SqlServer/OrganizationSqlServerSchemaValidator.cs",
            // Shared and module SQL Server schema DDL, role/permission provisioning, manifest upgrades and catalog validation.
            "dotnet/src/CronusFlow.Data.SqlServer/CronusFlowSqlServerRoleProvisioning.cs",
            "dotnet/src/CronusFlow.Data.SqlServer/CronusFlowSqlServerSchemaApplicator.cs",
            "dotnet/src/CronusFlow.Data.SqlServer/CronusFlowSqlServerSchemaRunner.cs",
            "dotnet/src/CronusFlow.Data.SqlServer/CronusFlowSqlServerSchemaUpgradeRunner.cs",
            "dotnet/src/CronusFlow.Data.SqlServer/CronusFlowSqlServerSchemaValidator.cs",
        };
        foreach (var path in Directory.GetFiles(sourceRoot, "*.cs", SearchOption.AllDirectories))
        {
            if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            var text = File.ReadAllText(path);
            foreach (var token in forbiddenTokens)
            {
                if (text.Contains(token, StringComparison.Ordinal) && !allowlisted.Contains(relative))
                {
                    Assert.Fail($"{relative} contains banned persistence bypass '{token}'.");
                }
            }
        }

        foreach (var assemblyName in new[] { "CronusFlow.Core", "CronusFlow.Databases" })
        {
            var directory = Path.Combine(sourceRoot, assemblyName);
            foreach (var path in Directory.GetFiles(directory, "*.cs", SearchOption.AllDirectories))
            {
                if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                {
                    continue;
                }

                var text = File.ReadAllText(path);
                foreach (var token in new[]
                         {
                             "System.ComponentModel.DataAnnotations",
                             "[Key]",
                             "[Table]",
                             "[Column]",
                             "[MaxLength]",
                             "[ConcurrencyCheck]",
                         })
                {
                    Assert.False(
                        text.Contains(token, StringComparison.Ordinal),
                        $"{Path.GetRelativePath(root, path)} uses EF mapping attribute {token}.");
                }
            }
        }

        var legacyWriterFiles = Directory
            .GetFiles(Path.Combine(sourceRoot, "CronusFlow.Databases"), "DatabasesStore*.cs")
            .ToArray();
        Assert.Empty(legacyWriterFiles);

        var rawSqliteAllowlist = new HashSet<string>(StringComparer.Ordinal)
        {
            "dotnet/src/CronusFlow.Data/CronusFlowDataOptions.cs",
            "dotnet/src/CronusFlow.Data/CronusFlowDiagnostics.cs",
            "dotnet/src/CronusFlow.Data/CronusFlowDatabaseMaintenance.cs",
            "dotnet/src/CronusFlow.Data/CronusFlowSchema.cs",
            "dotnet/src/CronusFlow.Data/CronusFlowSqliteSchemaValidator.cs",
            "dotnet/src/CronusFlow.Calendar.Data/CalendarModuleDatabase.cs",
            "dotnet/src/CronusFlow.Calendar.Data/CalendarSchemaObjects.cs",
            "dotnet/src/CronusFlow.Databases.Data/DatabasesModuleDatabase.cs",
            "dotnet/src/CronusFlow.Databases.Data/DatabasesSchemaObjects.cs",
            "dotnet/src/CronusFlow.Databases.Data/DatabasesRollbackOperations.cs",
            "dotnet/src/CronusFlow.Email.Data/EmailModuleDatabase.cs",
            "dotnet/src/CronusFlow.Email.Data/EmailSchemaObjects.cs",
            "dotnet/src/CronusFlow.Operations.Data/OperationsModuleDatabase.cs",
            "dotnet/src/CronusFlow.Operations.Data/OperationsSchemaObjects.cs",
            "dotnet/src/CronusFlow.Organization.Data/OrganizationModuleDatabase.cs",
            "dotnet/src/CronusFlow.Organization.Data/OrganizationSchemaObjects.cs",
            "dotnet/src/CronusFlow.Platform.Data/PlatformModuleDatabase.cs",
            "dotnet/src/CronusFlow.Platform.Data/PlatformSchemaObjects.cs",
            "dotnet/src/CronusFlow.Reporting.Data/ReportingModuleDatabase.cs",
            "dotnet/src/CronusFlow.Reporting.Data/ReportingSchemaObjects.cs",
            "dotnet/src/CronusFlow.Webhooks.Data/WebhooksModuleDatabase.cs",
            "dotnet/src/CronusFlow.Webhooks.Data/WebhooksSchemaObjects.cs",
            "dotnet/src/CronusFlow.Workforce.Data/WorkforceModuleDatabase.cs",
            "dotnet/src/CronusFlow.Workforce.Data/WorkforceSchemaObjects.cs",
        };
        foreach (var project in new[]
                 {
                     "CronusFlow.Data",
                     "CronusFlow.Calendar.Data",
                     "CronusFlow.Databases.Data",
                     "CronusFlow.Email.Data",
                     "CronusFlow.Operations.Data",
                     "CronusFlow.Organization.Data",
                     "CronusFlow.Platform.Data",
                     "CronusFlow.Reporting.Data",
                     "CronusFlow.Webhooks.Data",
                     "CronusFlow.Workforce.Data",
                 })
        {
            foreach (var path in Directory.GetFiles(Path.Combine(sourceRoot, project), "*.cs", SearchOption.AllDirectories))
            {
                if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                {
                    continue;
                }

                var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
                if (rawSqliteAllowlist.Contains(relative))
                {
                    continue;
                }

                var text = File.ReadAllText(path);
                foreach (var token in new[] { "SqliteConnection", "CreateCommand(", "ExecuteReader", "ExecuteNonQuery" })
                {
                    Assert.False(
                        text.Contains(token, StringComparison.Ordinal),
                        $"{relative} uses raw SQLite/ADO '{token}' outside the reviewed allowlist.");
                }
            }
        }
    }

    [Fact]
    public void Host_webhook_callers_depend_on_the_module_store_contract()
    {
        var root = RepositoryRoot();
        var appRoot = Path.Combine(root, "dotnet", "src", "CronusFlow.App");
        var concretePattern = new System.Text.RegularExpressions.Regex(@"\bWebhookStore\b");
        foreach (var folder in new[] { Path.Combine(appRoot, "Web", "Webhooks"), Path.Combine(appRoot, "Security") })
        {
            foreach (var path in Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories))
            {
                var text = File.ReadAllText(path);
                Assert.False(
                    concretePattern.IsMatch(text),
                    $"{Path.GetRelativePath(root, path)} depends on concrete WebhookStore instead of IWebhooksStore.");
            }
        }

        var webCommand = File.ReadAllText(Path.Combine(appRoot, "Web", "WebCommand.cs"));
        Assert.Contains("GetRequiredService<IWebhooksStore>()", webCommand, StringComparison.Ordinal);
        Assert.Contains("new WebhookStore(webhooksPath)", webCommand, StringComparison.Ordinal);
    }

    [Fact]
    public void Host_operations_callers_depend_on_the_module_store_contract()
    {
        var root = RepositoryRoot();
        var appRoot = Path.Combine(root, "dotnet", "src", "CronusFlow.App");
        var concretePattern = new System.Text.RegularExpressions.Regex(@"\bOperationsStore\b");
        foreach (var folder in new[]
                 {
                     Path.Combine(appRoot, "Web", "Operations"),
                     Path.Combine(appRoot, "Web", "Calendar"),
                     Path.Combine(appRoot, "Security"),
                     Path.Combine(appRoot, "Web", "Email"),
                     Path.Combine(appRoot, "Web", "Reporting"),
                 })
        {
            foreach (var path in Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories))
            {
                var text = File.ReadAllText(path);
                Assert.False(
                    concretePattern.IsMatch(text),
                    $"{Path.GetRelativePath(root, path)} depends on concrete OperationsStore instead of IOperationsStore.");
            }
        }

        var webCommand = File.ReadAllText(Path.Combine(appRoot, "Web", "WebCommand.cs"));
        Assert.Contains("IOperationsStore operationsStore = new OperationsStore(", webCommand, StringComparison.Ordinal);
        Assert.Contains("EnsureOperationsInitializedAsync", webCommand, StringComparison.Ordinal);
    }

    [Fact]
    public void Host_calendar_email_reporting_callers_depend_on_module_contracts()
    {
        var root = RepositoryRoot();
        var appRoot = Path.Combine(root, "dotnet", "src", "CronusFlow.App");
        var cases = new (string Name, string Concrete, string Contract, string[] Folders, string EnsureMethod)[]
        {
            ("Calendar", "CalendarStore", "ICalendarStore", ["Web/Calendar", "Security"], "EnsureCalendarInitializedAsync"),
            ("Email", "EmailStore", "IEmailStore", ["Web/Email", "Security"], "EnsureEmailInitializedAsync"),
            ("Reporting", "ReportingStore", "IReportingStore", ["Web/Reporting"], "EnsureReportingInitializedAsync"),
        };
        foreach (var item in cases)
        {
            var concretePattern = new System.Text.RegularExpressions.Regex($@"\b{item.Concrete}\b");
            foreach (var folder in item.Folders)
            {
                foreach (var path in Directory.GetFiles(
                             Path.Combine(appRoot, folder),
                             "*.cs",
                             SearchOption.AllDirectories))
                {
                    var text = File.ReadAllText(path);
                    Assert.False(
                        concretePattern.IsMatch(text),
                        $"{Path.GetRelativePath(root, path)} depends on concrete {item.Concrete} instead of {item.Contract}.");
                }
            }

            var webCommand = File.ReadAllText(Path.Combine(appRoot, "Web", "WebCommand.cs"));
            Assert.Contains(item.Contract, webCommand, StringComparison.Ordinal);
            Assert.Contains(item.EnsureMethod, webCommand, StringComparison.Ordinal);
            Assert.Contains("ensureInitialized: false", webCommand, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void No_ef_migration_attributes_or_migration_directories_remain()
    {
        var root = RepositoryRoot();
        var sourceRoot = Path.Combine(root, "dotnet", "src");
        var migrations = Directory.GetDirectories(
            sourceRoot,
            "Migrations",
            SearchOption.AllDirectories);
        Assert.Empty(migrations);
        foreach (var path in Directory.GetFiles(sourceRoot, "*.cs", SearchOption.AllDirectories))
        {
            if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            var text = File.ReadAllText(path);
            Assert.DoesNotContain("[Migration(", text, StringComparison.Ordinal);
            Assert.DoesNotContain("__EFMigrationsHistory", text, StringComparison.Ordinal);
            Assert.DoesNotContain("schema_migrations", text, StringComparison.Ordinal);
        }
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
            ?? throw new InvalidOperationException("Repository root was not found.");
    }
}
