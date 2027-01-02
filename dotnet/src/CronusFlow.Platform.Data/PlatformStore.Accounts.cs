using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Platform.Data;

public sealed partial class PlatformStore
{
    public async Task CreateAccountAsync(
        CustomerAccountRecord account,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        context.CustomerAccounts.Add(new CustomerAccountEntity
        {
            AccountId = account.AccountId,
            DisplayName = account.DisplayName,
            LegalName = account.LegalName,
            Slug = account.Slug,
            Status = account.Status,
            IsolationTier = account.IsolationTier,
            DataRegion = account.DataRegion,
            BillingContactEmail = account.BillingContactEmail,
            CreatedAt = account.CreatedAt,
            ActivatedAt = account.ActivatedAt,
            UpdatedAt = account.UpdatedAt,
            TerminatedAt = account.TerminatedAt,
            RowVersion = account.RowVersion,
        });
        AddAudit(context, audit);
        await SaveAsync(
            context,
            cancellationToken,
            "A customer account with this id or slug already exists.").ConfigureAwait(false);
    }

    public async Task<CustomerAccountRecord?> GetAccountAsync(
        string accountId,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.CustomerAccounts.AsNoTracking()
            .SingleOrDefaultAsync(item => item.AccountId == accountId, cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<CustomerAccountRecord>> ListAccountsAsync(
        int limit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var rows = await context.CustomerAccounts.AsNoTracking()
            .OrderBy(item => item.CreatedAt).ThenBy(item => item.AccountId)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }

    public async Task<CustomerAccountRecord> UpdateAccountProfileAsync(
        string accountId,
        string displayName,
        string? legalName,
        string billingContactEmail,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.CustomerAccounts
            .SingleOrDefaultAsync(item => item.AccountId == accountId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Customer account was not found.");
        if (entity.RowVersion != expectedRowVersion)
        {
            throw new PlatformConflictException(
                "The customer account changed since it was read.",
                PlatformErrorCodes.RowVersionConflict);
        }

        entity.DisplayName = displayName;
        entity.LegalName = legalName;
        entity.BillingContactEmail = billingContactEmail;
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = expectedRowVersion + 1;
        AddAudit(context, audit);
        await SaveAsync(
            context,
            cancellationToken,
            concurrencyMessage: "The customer account changed since it was read.").ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<AccountMemberRecord?> GetMemberAsync(
        string accountMemberId,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.AccountMembers.AsNoTracking()
            .SingleOrDefaultAsync(item => item.AccountMemberId == accountMemberId, cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<AccountMemberRecord>> ListMembersAsync(
        string accountId,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var rows = await context.AccountMembers.AsNoTracking()
            .Where(item => item.AccountId == accountId)
            .OrderBy(item => item.CreatedAt).ThenBy(item => item.AccountMemberId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }

    public async Task<AccountMemberRecord> AddMemberAsync(
        AccountMemberRecord member,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        context.AccountMembers.Add(new AccountMemberEntity
        {
            AccountMemberId = member.AccountMemberId,
            AccountId = member.AccountId,
            UserId = member.UserId,
            Status = member.Status,
            CreatedAt = member.CreatedAt,
            AcceptedAt = member.AcceptedAt,
            UpdatedAt = member.UpdatedAt,
        });
        AddAudit(context, audit);
        await SaveAsync(
            context,
            cancellationToken,
            "An account member with this user already exists in the account.").ConfigureAwait(false);
        return member;
    }

    public async Task<AccountMemberRecord> AcceptMemberAsync(
        string accountMemberId,
        DateTimeOffset acceptedAt,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.AccountMembers
            .SingleOrDefaultAsync(item => item.AccountMemberId == accountMemberId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Account member was not found.");
        if (entity.Status == AccountMemberStatuses.Active)
        {
            return ToRecord(entity);
        }

        if (entity.Status != AccountMemberStatuses.Invited)
        {
            throw new PlatformInvalidTransitionException(
                "Only an invited member can accept membership.",
                entity.Status,
                AccountMemberStatuses.Active);
        }

        entity.Status = AccountMemberStatuses.Active;
        entity.AcceptedAt = acceptedAt;
        entity.UpdatedAt = acceptedAt;
        AddAudit(context, audit);
        await SaveAsync(context, cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<AccountRoleAssignmentRecord> GrantRoleAsync(
        AccountRoleAssignmentRecord assignment,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        context.AccountRoleAssignments.Add(new AccountRoleAssignmentEntity
        {
            AssignmentId = assignment.AssignmentId,
            AccountId = assignment.AccountId,
            AccountMemberId = assignment.AccountMemberId,
            Role = assignment.Role,
            GrantedByAccountMemberId = assignment.GrantedByAccountMemberId,
            CreatedAt = assignment.CreatedAt,
            RevokedAt = null,
            Reason = assignment.Reason,
        });
        AddAudit(context, audit);
        await SaveAsync(
            context,
            cancellationToken,
            "The account member already has this active role.").ConfigureAwait(false);
        return assignment;
    }

    public async Task<AccountRoleAssignmentRecord> RevokeAccountRoleAsync(
        string assignmentId,
        DateTimeOffset revokedAt,
        string actorId,
        string? reason,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken)
    {
        _ = actorId;
        using var context = CreateContext();
        var entity = await context.AccountRoleAssignments
            .SingleOrDefaultAsync(item => item.AssignmentId == assignmentId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Account role assignment was not found.");
        if (entity.RevokedAt is not null)
        {
            return ToRecord(entity);
        }

        var account = await context.CustomerAccounts
            .SingleOrDefaultAsync(item => item.AccountId == entity.AccountId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Customer account was not found.");
        if (entity.Role == AccountRoles.AccountOwner)
        {
            var hasOtherOwner = await context.AccountRoleAssignments.AsNoTracking()
                .AnyAsync(item =>
                    item.AccountId == entity.AccountId
                    && item.Role == AccountRoles.AccountOwner
                    && item.RevokedAt == null
                    && item.AssignmentId != assignmentId,
                    cancellationToken).ConfigureAwait(false);
            if (!hasOtherOwner)
            {
                throw new PlatformConflictException(
                    "The last account owner role cannot be revoked.",
                    PlatformErrorCodes.LastOwner);
            }
        }

        entity.RevokedAt = revokedAt;
        entity.Reason = reason ?? entity.Reason;
        account.RowVersion += 1;
        account.UpdatedAt = revokedAt;
        AddAudit(context, audit);
        await SaveAsync(
            context,
            cancellationToken,
            concurrencyMessage: "The account owner roles changed since they were read.").ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<AccountRoleAssignmentRecord?> GetRoleAssignmentAsync(
        string assignmentId,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.AccountRoleAssignments.AsNoTracking()
            .SingleOrDefaultAsync(item => item.AssignmentId == assignmentId, cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<AccountRoleAssignmentRecord>> ListRoleAssignmentsAsync(
        string accountId,
        string? accountMemberId,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var query = context.AccountRoleAssignments.AsNoTracking()
            .Where(item => item.AccountId == accountId);
        if (accountMemberId is not null)
        {
            query = query.Where(item => item.AccountMemberId == accountMemberId);
        }

        var rows = await query
            .OrderBy(item => item.CreatedAt).ThenBy(item => item.AssignmentId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }

    public async Task<AccountOrganizationRecord> LinkOrganizationAsync(
        AccountOrganizationRecord link,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        if (link.Relationship == AccountOrganizationRelationships.Primary)
        {
            var primaryExists = await context.AccountOrganizations.AsNoTracking()
                .AnyAsync(item =>
                    item.AccountId == link.AccountId
                    && item.Relationship == AccountOrganizationRelationships.Primary
                    && item.Status == AccountOrganizationStatuses.Active,
                    cancellationToken).ConfigureAwait(false);
            if (primaryExists)
            {
                throw new PlatformConflictException(
                    "The account already has an active primary organization.",
                    "primary_org_exists");
            }
        }

        var orgLinked = await context.AccountOrganizations.AsNoTracking()
            .AnyAsync(item =>
                item.OrganizationId == link.OrganizationId
                && item.Status == AccountOrganizationStatuses.Active,
                cancellationToken).ConfigureAwait(false);
        if (orgLinked)
        {
            throw new PlatformConflictException(
                "The organization is already linked to an active account.",
                "organization_already_linked");
        }

        context.AccountOrganizations.Add(new AccountOrganizationEntity
        {
            AccountOrganizationId = link.AccountOrganizationId,
            AccountId = link.AccountId,
            OrganizationId = link.OrganizationId,
            Relationship = link.Relationship,
            Status = link.Status,
            CreatedAt = link.CreatedAt,
            UpdatedAt = link.UpdatedAt,
            RowVersion = link.RowVersion,
        });
        AddAudit(context, audit);
        await SaveAsync(
            context,
            cancellationToken,
            "The organization link already exists.").ConfigureAwait(false);
        return link;
    }

    public async Task<AccountOrganizationRecord?> GetOrganizationLinkAsync(
        string accountOrganizationId,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.AccountOrganizations.AsNoTracking()
            .SingleOrDefaultAsync(item => item.AccountOrganizationId == accountOrganizationId, cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<AccountOrganizationRecord>> ListOrganizationLinksAsync(
        string accountId,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var rows = await context.AccountOrganizations.AsNoTracking()
            .Where(item => item.AccountId == accountId)
            .OrderBy(item => item.CreatedAt).ThenBy(item => item.AccountOrganizationId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }

    public async Task<AccountOrganizationRecord?> FindActiveOrganizationLinkAsync(
        string accountId,
        string organizationId,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.AccountOrganizations.AsNoTracking()
            .SingleOrDefaultAsync(item =>
                item.AccountId == accountId
                && item.OrganizationId == organizationId
                && item.Status == AccountOrganizationStatuses.Active,
                cancellationToken).ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    /// <summary>Active account-to-organization links for hosted workers and file scopes.</summary>
    public async Task<IReadOnlyList<AccountOrganizationRecord>> ListActiveOrganizationLinksAsync(
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var rows = await (
                from link in context.AccountOrganizations.AsNoTracking()
                join account in context.CustomerAccounts.AsNoTracking()
                    on link.AccountId equals account.AccountId
                where link.Status == AccountOrganizationStatuses.Active
                      && account.Status == AccountStatuses.Active
                orderby link.CreatedAt, link.AccountOrganizationId
                select link)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }

    /// <summary>
    /// Every account ever linked to one hosted organization, active links
    /// first. Used only for tenant object deletion so inactive and earlier
    /// links still purge objects written under their tenant prefixes.
    /// </summary>
    public IReadOnlyList<string> ListAccountIdsForOrganization(string organizationId)
    {
        if (string.IsNullOrWhiteSpace(organizationId))
        {
            return [];
        }

        using var context = CreateContext();
        var rows = (
                from link in context.AccountOrganizations.AsNoTracking()
                join account in context.CustomerAccounts.AsNoTracking()
                    on link.AccountId equals account.AccountId
                where link.OrganizationId == organizationId
                orderby link.Status == AccountOrganizationStatuses.Active
                    && account.Status == AccountStatuses.Active descending,
                    link.CreatedAt,
                    link.AccountOrganizationId
                select link.AccountId)
            .ToList();
        return rows.Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>The active account for one hosted organization, or null when unlinked.</summary>
    public string? FindActiveAccountIdForOrganization(string organizationId)
    {
        if (string.IsNullOrWhiteSpace(organizationId))
        {
            return null;
        }

        using var context = CreateContext();
        return (
                from link in context.AccountOrganizations.AsNoTracking()
                join account in context.CustomerAccounts.AsNoTracking()
                    on link.AccountId equals account.AccountId
                where link.OrganizationId == organizationId
                      && link.Status == AccountOrganizationStatuses.Active
                      && account.Status == AccountStatuses.Active
                orderby link.CreatedAt, link.AccountOrganizationId
                select link.AccountId)
            .FirstOrDefault();
    }
}
