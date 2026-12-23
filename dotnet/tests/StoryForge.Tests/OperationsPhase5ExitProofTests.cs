using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.Operations;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Organizations;
using StoryForge.Operations;
using StoryForge.Operations.Audit;

namespace StoryForge.Tests;

/// <summary>
/// Phase 5 exit proof. Covers resources, calendars and availability rules,
/// reservation sets and commands, conflict handling, hold expiry, alternatives,
/// the reservation.request rule action, audit/event contracts and organization
/// isolation.
/// </summary>
public sealed class OperationsPhase5ExitProofTests
{
    private static readonly OperationsActor Owner = new("human", "user_owner");
    private static readonly DateTimeOffset BaseTime =
        new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Resource_calendars_exceptions_buffers_capacity_and_expiry_drive_availability_and_alternatives()
    {
        using var data = new TempDirectory();
        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        var calendar = store.CreateCalendar(
            "org_a",
            CalendarInput(
                name: "Tuesday UTC hours",
                timeZone: "UTC",
                weeklyWindows: [new("tue", "09:00", "17:00")]),
            Owner,
            BaseTime).Current!;
        var type = store.CreateResourceType(
            "org_a",
            new ResourceTypeWriteInput(
                "room_qty",
                "Room quantity",
                null,
                OperationsResourceCapacityShapes.Quantity,
                3,
                2,
                false,
                300,
                300,
                300),
            Owner,
            BaseTime).Current!;
        var resource = store.CreateResource(
            "org_a",
            new ResourceWriteInput(
                type.ResourceTypeId,
                "Room A",
                null,
                false,
                OperationsResourceStatuses.Active,
                "UTC",
                calendar.CalendarId,
                true,
                null,
                null,
                false,
                2,
                null,
                false,
                [new("tue", "10:00", "12:00")],
                [new(BaseTime.AddMinutes(30), BaseTime.AddMinutes(60), "maintenance")],
                300,
                300,
                300),
            Owner,
            BaseTime).Current!;

        Assert.Equal(OperationsResourceCapacityShapes.Quantity, resource.CapacityShape);
        Assert.Equal(2, resource.Capacity);
        Assert.Equal(1, resource.Version);
        Assert.Single(store.ListResources("org_a", "active"));
        Assert.Empty(store.ListResources("org_b"));
        Assert.Null(store.GetResource("org_b", resource.ResourceId));
        Assert.Null(store.UpdateResource(
            "org_b", resource.ResourceId,
            new ResourceWriteInput(
                null, "Hijack", null, false, null, null,
                null, false, null, null, false, null, null, false,
                null, null, null, null, null),
            null, BaseTime));
        Assert.Null(store.DeleteResource("org_b", resource.ResourceId, null, BaseTime));
        Assert.Throws<OperationsConflictException>(() =>
            store.DeleteResourceType("org_a", type.ResourceTypeId, null, BaseTime));
        Assert.Throws<OperationsConflictException>(() =>
            store.DeleteCalendar(
                "org_a", calendar.CalendarId, null, Owner, BaseTime));

        var availability = store.GetResourceAvailability(
            "org_a",
            resource.ResourceId,
            BaseTime.AddHours(-2),
            BaseTime.AddHours(4),
            BaseTime);
        Assert.Equal(2, availability.Windows.Count);
        Assert.Equal(BaseTime, availability.Windows[0].StartAt);
        Assert.Equal(BaseTime.AddMinutes(30), availability.Windows[0].EndAt);
        Assert.Equal(2, availability.Windows[0].RemainingCapacity);
        Assert.Equal(BaseTime.AddMinutes(60), availability.Windows[1].StartAt);
        Assert.Equal(BaseTime.AddHours(2), availability.Windows[1].EndAt);
        Assert.Equal("maintenance", Assert.Single(availability.Exceptions).ReasonCode);

        var held = store.HoldReservationSet(
            "org_a",
            new ReservationSetCreateInput(
                [new ReservationItemInput(
                    resource.ResourceId,
                    BaseTime.AddMinutes(5),
                    BaseTime.AddMinutes(25),
                    1)],
                HoldMinutes: 15),
            Owner,
            BaseTime);
        Assert.StartsWith("rset_", held.ReservationSetId);
        Assert.Equal(OperationsReservationStatuses.Held, held.Status);
        var item = Assert.Single(held.Items);
        Assert.StartsWith("rsv_", item.ReservationId);
        Assert.Equal(BaseTime, item.BlockedStartAt);
        Assert.Equal(BaseTime.AddMinutes(30), item.BlockedEndAt);
        Assert.Equal(BaseTime.AddMinutes(15), held.HoldExpiresAt);

        var blocked = store.GetResourceAvailability(
            "org_a",
            resource.ResourceId,
            BaseTime.AddHours(-2),
            BaseTime.AddHours(4),
            BaseTime);
        Assert.Equal(1, blocked.Windows[0].RemainingCapacity);
        Assert.Equal(2, blocked.Windows[1].RemainingCapacity);
        Assert.Equal(item.ReservationId, Assert.Single(blocked.Conflicts).ReservationId);

        var afterExpiryAsOf = store.GetResourceAvailability(
            "org_a",
            resource.ResourceId,
            BaseTime.AddHours(-2),
            BaseTime.AddHours(4),
            BaseTime.AddMinutes(20));
        Assert.Equal(2, afterExpiryAsOf.Windows[0].RemainingCapacity);
        Assert.Empty(afterExpiryAsOf.Conflicts);
        Assert.Equal(
            OperationsReservationStatuses.Held,
            store.GetReservationSet("org_a", held.ReservationSetId)!.Status);

        Assert.Equal(1, store.ExpireReservationHolds(BaseTime.AddMinutes(20)));
        var expired = store.GetReservationSet("org_a", held.ReservationSetId)!;
        Assert.Equal(OperationsReservationStatuses.Expired, expired.Status);
        Assert.Equal(2, expired.Version);
        var changedEvent = Assert.Single(
            store.ListBusinessEvents(
                "org_a", eventType: "reservation.changed", subjectId: expired.ReservationSetId));
        using (var payload = JsonDocument.Parse(changedEvent.PayloadJson))
        {
            Assert.Equal(
                "expired",
                payload.RootElement.GetProperty("changeType").GetString());
        }

        var afterExpiry = store.GetResourceAvailability(
            "org_a",
            resource.ResourceId,
            BaseTime.AddHours(-2),
            BaseTime.AddHours(4),
            BaseTime);
        Assert.Equal(2, afterExpiry.Windows[0].RemainingCapacity);
        Assert.Empty(afterExpiry.Conflicts);

        var alternatives = store.GetResourceAlternatives(
            "org_a",
            resource.ResourceId,
            BaseTime.AddHours(1),
            BaseTime.AddMinutes(90),
            1,
            BaseTime,
            5);
        Assert.Equal(BaseTime.AddHours(1), alternatives.From);
        Assert.Equal(BaseTime.AddMinutes(90), alternatives.To);
        Assert.Equal(1, alternatives.Quantity);
        Assert.NotEmpty(alternatives.Alternatives);
        Assert.All(alternatives.Alternatives, alternative =>
        {
            Assert.Equal(resource.ResourceId, alternative.ResourceId);
            Assert.Equal(1, alternative.Quantity);
            Assert.True(alternative.RemainingCapacity >= 1);
            Assert.False(
                alternative.StartAt == alternatives.From && alternative.EndAt == alternatives.To);
        });
        Assert.Throws<OperationsValidationException>(() =>
            store.GetResourceAlternatives(
                "org_a", resource.ResourceId,
                BaseTime, BaseTime.AddHours(1), 3, BaseTime, 5));
        Assert.Throws<OperationsNotFoundException>(() =>
            store.GetResourceAvailability(
                "org_b", resource.ResourceId,
                BaseTime, BaseTime.AddHours(1), BaseTime));
    }

    [Fact]
    public async Task Concurrent_holds_and_confirmations_allow_one_winner_and_multiresource_sets_are_atomic()
    {
        using var data = new TempDirectory();
        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        var type = CreateCapacityOneType(store);
        var resource1 = CreateAlwaysOpenResource(store, type.ResourceTypeId, "Room 1");
        var resource2 = CreateAlwaysOpenResource(store, type.ResourceTypeId, "Room 2");

        var start = BaseTime.AddHours(1);
        var end = BaseTime.AddHours(2);
        var attempts = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            try
            {
                return (
                    Set: store.HoldReservationSet(
                        "org_a",
                        new ReservationSetCreateInput(
                            [new ReservationItemInput(resource1.ResourceId, start, end, 1)],
                            HoldMinutes: 60),
                        Owner,
                        BaseTime),
                    Error: (Exception?)null);
            }
            catch (Exception exception)
            {
                return (Set: (ReservationSetRecord?)null, Error: (Exception?)exception);
            }
        })));
        var winner = Assert.Single(attempts, attempt => attempt.Error is null).Set!;
        Assert.Equal(3, attempts.Count(attempt => attempt.Error is OperationsReservationConflictException));
        Assert.All(
            attempts.Where(attempt => attempt.Error is not null),
            attempt =>
            {
                var conflict = Assert.IsType<OperationsReservationConflictException>(attempt.Error);
                Assert.Equal(resource1.ResourceId, conflict.FailingResourceId);
                Assert.Contains(winner.Items[0].ReservationId, conflict.CompetingReservationIds);
            });

        var confirmations = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            try
            {
                return (
                    Set: store.ConfirmReservationSet(
                        "org_a", winner.ReservationSetId, 1, Owner, BaseTime.AddMinutes(1)),
                    Error: (Exception?)null);
            }
            catch (Exception exception)
            {
                return (Set: (ReservationSetChangeResult?)null, Error: (Exception?)exception);
            }
        })));
        var confirmed = Assert.Single(confirmations, attempt => attempt.Error is null).Set!.Current!;
        Assert.Equal(3, confirmations.Count(
            attempt => attempt.Error is OperationsPreconditionFailedException));
        Assert.Equal(OperationsReservationStatuses.Confirmed, confirmed.Status);
        Assert.Null(confirmed.HoldExpiresAt);
        Assert.Equal(2, confirmed.Version);

        var blockedResource2 = store.HoldReservationSet(
            "org_a",
            new ReservationSetCreateInput(
                [new ReservationItemInput(
                    resource2.ResourceId,
                    BaseTime.AddHours(3),
                    BaseTime.AddHours(4),
                    1)],
                HoldMinutes: 60),
            Owner,
            BaseTime.AddMinutes(2));
        var before = store.ListReservationSets("org_a", limit: 200).Count;
        var conflict = Assert.Throws<OperationsReservationConflictException>(() =>
            store.HoldReservationSet(
                "org_a",
                new ReservationSetCreateInput(
                    [
                        new ReservationItemInput(
                            resource1.ResourceId,
                            BaseTime.AddHours(3),
                            BaseTime.AddHours(4),
                            1),
                        new ReservationItemInput(
                            resource2.ResourceId,
                            BaseTime.AddHours(3),
                            BaseTime.AddHours(4),
                            1),
                    ],
                    HoldMinutes: 60),
                Owner,
                BaseTime.AddMinutes(3)));
        Assert.Equal(resource2.ResourceId, conflict.FailingResourceId);
        Assert.Contains(
            blockedResource2.Items[0].ReservationId,
            conflict.CompetingReservationIds);
        Assert.Equal(before, store.ListReservationSets("org_a", limit: 200).Count);
        var freeOnResource1 = store.GetResourceAvailability(
            "org_a",
            resource1.ResourceId,
            BaseTime.AddHours(3),
            BaseTime.AddHours(4),
            BaseTime.AddMinutes(3));
        Assert.Empty(freeOnResource1.Conflicts);

        var multi = store.HoldReservationSet(
            "org_a",
            new ReservationSetCreateInput(
                [
                    new ReservationItemInput(
                        resource1.ResourceId,
                        BaseTime.AddHours(5),
                        BaseTime.AddHours(6),
                        1),
                    new ReservationItemInput(
                        resource2.ResourceId,
                        BaseTime.AddHours(5),
                        BaseTime.AddHours(6),
                        1),
                ],
                HoldMinutes: 60),
            Owner,
            BaseTime.AddMinutes(4));
        Assert.Equal(2, multi.Items.Count);
        Assert.Equal(
            [resource1.ResourceId, resource2.ResourceId],
            multi.Items.Select(value => value.ResourceId).ToArray());
        Assert.All(multi.Items, value => Assert.Equal(multi.ReservationSetId, value.ReservationSetId));
    }

    [Fact]
    public void Moves_states_and_operations_links_are_atomic_and_terminal_states_release_capacity()
    {
        using var data = new TempDirectory();
        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        var type = CreateCapacityOneType(store);
        var resource1 = CreateAlwaysOpenResource(store, type.ResourceTypeId, "Room 1");
        var resource2 = CreateAlwaysOpenResource(store, type.ResourceTypeId, "Room 2");
        var operation = CreateOperation(store, "org_a", BaseTime);

        var start = BaseTime.AddHours(1);
        var end = BaseTime.AddHours(2);
        var held = store.HoldReservationSet(
            "org_a",
            new ReservationSetCreateInput(
                [new ReservationItemInput(resource1.ResourceId, start, end, 1)],
                OperationId: operation.OperationId,
                HoldMinutes: 60),
            Owner,
            BaseTime);
        Assert.Equal(operation.OperationId, held.OperationId);
        Assert.Equal(operation.OperationId, held.Items[0].OperationId);
        Assert.Throws<OperationsNotFoundException>(() =>
            store.HoldReservationSet(
                "org_a",
                new ReservationSetCreateInput(
                    [new ReservationItemInput(resource1.ResourceId, start, end, 1)],
                    OperationId: "op_missing",
                    HoldMinutes: 60),
                Owner,
                BaseTime));

        var confirmed = store.ConfirmReservationSet(
            "org_a", held.ReservationSetId, held.Version, Owner, BaseTime.AddMinutes(1))!.Current!;
        Assert.Throws<OperationsValidationException>(() =>
            store.MoveReservationSet(
                "org_a", held.ReservationSetId,
                BaseTime.AddHours(3), BaseTime.AddHours(4), 30,
                confirmed.Version, Owner, BaseTime.AddMinutes(2)));
        var moved = store.MoveReservationSet(
            "org_a", held.ReservationSetId,
            BaseTime.AddHours(3), BaseTime.AddHours(4), null,
            confirmed.Version, Owner, BaseTime.AddMinutes(3))!.Current!;
        Assert.Equal(BaseTime.AddHours(3), moved.Items[0].StartAt);
        Assert.Equal(BaseTime.AddHours(4), moved.Items[0].EndAt);
        Assert.Equal(3, moved.Version);

        var oldSlot = store.HoldReservationSet(
            "org_a",
            new ReservationSetCreateInput(
                [new ReservationItemInput(resource1.ResourceId, start, end, 1)],
                HoldMinutes: 60),
            Owner,
            BaseTime.AddMinutes(4));
        Assert.Equal(OperationsReservationStatuses.Held, oldSlot.Status);
        Assert.Throws<OperationsReservationConflictException>(() =>
            store.HoldReservationSet(
                "org_a",
                new ReservationSetCreateInput(
                    [new ReservationItemInput(
                        resource1.ResourceId,
                        BaseTime.AddHours(3),
                        BaseTime.AddHours(4),
                        1)],
                    HoldMinutes: 60),
                Owner,
                BaseTime.AddMinutes(5)));
        var moveConflict = Assert.Throws<OperationsReservationConflictException>(() =>
            store.MoveReservationSet(
                "org_a", held.ReservationSetId,
                start, end, null,
                moved.Version, Owner, BaseTime.AddMinutes(6)));
        Assert.Equal(resource1.ResourceId, moveConflict.FailingResourceId);
        Assert.Contains(oldSlot.Items[0].ReservationId, moveConflict.CompetingReservationIds);
        var afterFailedMove = store.GetReservationSet("org_a", held.ReservationSetId)!;
        Assert.Equal(moved.Items[0].StartAt, afterFailedMove.Items[0].StartAt);
        Assert.Equal(moved.Version, afterFailedMove.Version);

        Assert.Throws<OperationsConflictException>(() =>
            store.FulfillReservationSet(
                "org_a", oldSlot.ReservationSetId, oldSlot.Version, Owner, BaseTime.AddMinutes(7)));
        var oldConfirmed = store.ConfirmReservationSet(
            "org_a", oldSlot.ReservationSetId, oldSlot.Version, Owner,
            BaseTime.AddMinutes(8))!.Current!;
        var fulfilled = store.FulfillReservationSet(
            "org_a", oldSlot.ReservationSetId, oldConfirmed.Version, Owner,
            BaseTime.AddMinutes(9))!.Current!;
        Assert.Equal(OperationsReservationStatuses.Fulfilled, fulfilled.Status);
        Assert.NotNull(fulfilled.FulfilledAt);
        Assert.Throws<OperationsConflictException>(() =>
            store.FulfillReservationSet(
                "org_a", oldSlot.ReservationSetId, fulfilled.Version, Owner,
                BaseTime.AddMinutes(10)));
        var afterFulfilled = store.GetResourceAvailability(
            "org_a", resource1.ResourceId, start, end, BaseTime.AddMinutes(10));
        Assert.Empty(afterFulfilled.Conflicts);
        Assert.Equal(1, afterFulfilled.Windows[0].RemainingCapacity);

        var noShowHold = store.HoldReservationSet(
            "org_a",
            new ReservationSetCreateInput(
                [new ReservationItemInput(resource1.ResourceId, start, end, 1)],
                HoldMinutes: 60),
            Owner,
            BaseTime.AddMinutes(11));
        var noShowConfirmed = store.ConfirmReservationSet(
            "org_a", noShowHold.ReservationSetId, noShowHold.Version, Owner,
            BaseTime.AddMinutes(12))!.Current!;
        var noShow = store.MarkReservationSetNoShow(
            "org_a", noShowHold.ReservationSetId, noShowConfirmed.Version, Owner,
            BaseTime.AddMinutes(13))!.Current!;
        Assert.Equal(OperationsReservationStatuses.NoShow, noShow.Status);
        Assert.NotNull(noShow.NoShowAt);
        Assert.Throws<OperationsConflictException>(() =>
            store.CancelReservationSet(
                "org_a", noShowHold.ReservationSetId, null, noShow.Version, Owner,
                BaseTime.AddMinutes(14)));

        var cancelHold = store.HoldReservationSet(
            "org_a",
            new ReservationSetCreateInput(
                [new ReservationItemInput(resource1.ResourceId, start, end, 1)],
                HoldMinutes: 60),
            Owner,
            BaseTime.AddMinutes(15));
        var cancelled = store.CancelReservationSet(
            "org_a", cancelHold.ReservationSetId, "customer_request",
            cancelHold.Version, Owner, BaseTime.AddMinutes(16))!.Current!;
        Assert.Equal(OperationsReservationStatuses.Cancelled, cancelled.Status);
        Assert.NotNull(cancelled.CancelledAt);
        var cancelledEvent = Assert.Single(
            store.ListBusinessEvents(
                "org_a", eventType: "reservation.cancelled", subjectId: cancelled.ReservationSetId));
        using (var payload = JsonDocument.Parse(cancelledEvent.PayloadJson))
        {
            Assert.Equal(
                "customer_request",
                payload.RootElement.GetProperty("reasonCode").GetString());
        }

        Assert.Throws<OperationsConflictException>(() =>
            store.ConfirmReservationSet(
                "org_a", cancelHold.ReservationSetId, cancelled.Version, Owner,
                BaseTime.AddMinutes(17)));

        var otherResourceHold = store.HoldReservationSet(
            "org_a",
            new ReservationSetCreateInput(
                [new ReservationItemInput(resource2.ResourceId, start, end, 1)],
                HoldMinutes: 15),
            Owner,
            BaseTime.AddMinutes(18));
        Assert.Throws<OperationsNotFoundException>(() =>
            store.HoldReservationSet(
                "org_b",
                new ReservationSetCreateInput(
                    [new ReservationItemInput(resource2.ResourceId, start, end, 1)],
                    HoldMinutes: 15),
                Owner,
                BaseTime.AddMinutes(18)));
        Assert.Null(store.GetReservationSet("org_b", otherResourceHold.ReservationSetId));
        Assert.Equal(
            OperationsReservationStatuses.Held,
            store.GetReservationSet("org_a", otherResourceHold.ReservationSetId)!.Status);
    }

    [Fact]
    public async Task Rule_reservation_request_creates_one_hold_and_denies_without_permission()
    {
        using var data = new TempDirectory();
        var kit = Setup(data.Path, RbacRoles.Manager);
        var now = DateTimeOffset.UtcNow;
        var day = new DateTimeOffset(now.UtcDateTime.Date.AddDays(2), TimeSpan.Zero);
        var type = CreateCapacityOneType(kit.Ops, kit.Org);
        var createdResource = CreateAlwaysOpenResource(kit.Ops, type.ResourceTypeId, "Rule room", kit.Org);
        kit.Ops.SetAutomationIdentityDesignation(
            kit.Org, kit.Identity.ServiceIdentityId, "user_owner", now);

        var rule = CreateReservationRule(
            kit,
            createdResource.ResourceId,
            day.AddHours(12),
            day.AddHours(13),
            now);
        var hold1 = kit.Ops.HoldReservationSet(
            kit.Org,
            new ReservationSetCreateInput(
                [new ReservationItemInput(createdResource.ResourceId, day.AddHours(10), day.AddHours(11), 1)],
                HoldMinutes: 60),
            Owner,
            now);
        var runner = new OperationsRuleRunner(kit.Ops, kit.Rbac, kit.Trail, kit.Diagnostics);
        Assert.True(await runner.ProcessOnceAsync() >= 1);
        var run = Assert.Single(kit.Ops.ListRuleRuns(kit.Org, rule.RuleId));
        Assert.Equal(RuleRunStatuses.Succeeded, run.Status);
        Assert.Equal("actions_applied", run.Outcome);
        var action = Assert.Single(run.Actions);
        Assert.Equal("reservation.request", action.ActionKind);
        Assert.Equal("succeeded", action.Status);
        Assert.StartsWith("rset_", action.TargetId);
        var heldSets = kit.Ops.ListReservationSets(kit.Org, createdResource.ResourceId, limit: 200);
        Assert.Equal(2, heldSets.Count);
        var actionSet = Assert.Single(heldSets, set => set.ReservationSetId == action.TargetId);
        Assert.Equal(OperationsReservationStatuses.Held, actionSet.Status);
        var auditItems = kit.Audit.Query(new AuditQuery(Category: "operations", Limit: 200)).Items;
        Assert.Contains(auditItems, item =>
            item.EventType == OperationsAuditEvents.ReservationCreated
            && item.Target?.Id == action.TargetId);
        Assert.Equal(day.AddHours(12), actionSet.Items[0].StartAt);
        Assert.Equal(day.AddHours(13), actionSet.Items[0].EndAt);
        Assert.Equal(15, actionSet.HoldExpiresAt!.Value.Subtract(now).TotalMinutes, 1);
        Assert.DoesNotContain(
            kit.Ops.ListWorkItems(kit.Org, new WorkItemFilter()),
            item => item.Kind != "exception");

        kit.Rbac.Store.SetServiceIdentityRoles(
            kit.Org, kit.Identity.ServiceIdentityId, [RbacRoles.Viewer], "user_owner");
        var hold2 = kit.Ops.HoldReservationSet(
            kit.Org,
            new ReservationSetCreateInput(
                [new ReservationItemInput(createdResource.ResourceId, day.AddHours(15), day.AddHours(16), 1)],
                HoldMinutes: 60),
            Owner,
            now.AddSeconds(2));
        var setsBefore = kit.Ops.ListReservationSets(kit.Org, limit: 200).Count;
        Assert.Equal(0, kit.Ops.ListRuleRuns(kit.Org, rule.RuleId)
            .Count(item => item.Status == RuleRunStatuses.Failed));
        Assert.True(await runner.ProcessOnceAsync() >= 1);
        var deniedRuns = kit.Ops.ListRuleRuns(kit.Org, rule.RuleId)
            .Where(item => item.Status == RuleRunStatuses.Failed)
            .ToArray();
        Assert.NotEmpty(deniedRuns);
        Assert.All(deniedRuns, deniedRun =>
        {
            Assert.Equal("action.denied", deniedRun.FailureCode);
            Assert.Equal("action_denied", deniedRun.Outcome);
            var deniedAction = Assert.Single(deniedRun.Actions);
            Assert.Equal("denied", deniedAction.Status);
            Assert.Equal("permission.denied", deniedAction.ResultCode);
        });
        Assert.Equal(setsBefore, kit.Ops.ListReservationSets(kit.Org, limit: 200).Count);
        Assert.Equal(
            OperationsReservationStatuses.Held,
            kit.Ops.GetReservationSet(kit.Org, hold1.ReservationSetId)!.Status);
        Assert.Equal(
            OperationsReservationStatuses.Held,
            kit.Ops.GetReservationSet(kit.Org, hold2.ReservationSetId)!.Status);

        // Timer ticks expire overdue holds.
        var overdue = kit.Ops.HoldReservationSet(
            kit.Org,
            new ReservationSetCreateInput(
                [new ReservationItemInput(createdResource.ResourceId, day.AddHours(17), day.AddHours(18), 1)],
                HoldMinutes: 15),
            Owner,
            DateTimeOffset.UtcNow.AddMinutes(-30));
        Assert.Equal(
            OperationsReservationStatuses.Held,
            kit.Ops.GetReservationSet(kit.Org, overdue.ReservationSetId)!.Status);
        _ = await runner.ProcessOnceAsync();
        Assert.Equal(
            OperationsReservationStatuses.Expired,
            kit.Ops.GetReservationSet(kit.Org, overdue.ReservationSetId)!.Status);
    }

    [Fact]
    public async Task Rule_reservation_request_conflict_fails_atomically_with_no_partial_hold()
    {
        using var data = new TempDirectory();
        var kit = Setup(data.Path, RbacRoles.Manager);
        var now = DateTimeOffset.UtcNow;
        var day = new DateTimeOffset(now.UtcDateTime.Date.AddDays(2), TimeSpan.Zero);
        var type = CreateCapacityOneType(kit.Ops, kit.Org);
        var resource1 = CreateAlwaysOpenResource(kit.Ops, type.ResourceTypeId, "Conflict room 1", kit.Org);
        var resource2 = CreateAlwaysOpenResource(kit.Ops, type.ResourceTypeId, "Conflict room 2", kit.Org);
        kit.Ops.SetAutomationIdentityDesignation(
            kit.Org, kit.Identity.ServiceIdentityId, "user_owner", now);

        var existing = kit.Ops.HoldReservationSet(
            kit.Org,
            new ReservationSetCreateInput(
                [new ReservationItemInput(resource1.ResourceId, day.AddHours(10), day.AddHours(11), 1)],
                HoldMinutes: 120),
            Owner,
            now);
        Assert.Equal(0, kit.Ops.EnqueueEventRuleRuns(now.AddSeconds(1)));
        var rule = CreateReservationRule(
            kit,
            resource1.ResourceId,
            day.AddHours(10),
            day.AddHours(11),
            now);
        var setsBefore = kit.Ops.ListReservationSets(kit.Org, limit: 200).Count;
        var trigger = kit.Ops.HoldReservationSet(
            kit.Org,
            new ReservationSetCreateInput(
                [new ReservationItemInput(resource2.ResourceId, day.AddHours(10), day.AddHours(11), 1)],
                HoldMinutes: 120),
            Owner,
            now.AddSeconds(1));
        var runner = new OperationsRuleRunner(kit.Ops, kit.Rbac, kit.Trail, kit.Diagnostics);
        Assert.True(await runner.ProcessOnceAsync() >= 1);
        var run = Assert.Single(kit.Ops.ListRuleRuns(kit.Org, rule.RuleId));
        Assert.Equal(RuleRunStatuses.Failed, run.Status);
        Assert.Equal("action.conflict", run.FailureCode);
        var failedAction = Assert.Single(run.Actions);
        Assert.Equal("failed", failedAction.Status);
        Assert.Equal("operations.reservation-conflict", failedAction.ResultCode);
        Assert.NotNull(run.ExceptionWorkItemId);
        Assert.Equal(
            setsBefore + 1,
            kit.Ops.ListReservationSets(kit.Org, limit: 200).Count);
        Assert.Equal(
            OperationsReservationStatuses.Held,
            kit.Ops.GetReservationSet(kit.Org, existing.ReservationSetId)!.Status);
        Assert.Equal(
            OperationsReservationStatuses.Held,
            kit.Ops.GetReservationSet(kit.Org, trigger.ReservationSetId)!.Status);
        var room1Conflicts = kit.Ops.GetResourceAvailability(
            kit.Org,
            resource1.ResourceId,
            day.AddHours(10),
            day.AddHours(11),
            now);
        Assert.Equal(
            existing.Items[0].ReservationId,
            Assert.Single(room1Conflicts.Conflicts).ReservationId);
    }

    [Fact]
    public void Same_operation_capacity_min_gap_asOf_and_scoped_expiry_follow_conflict_rules()
    {
        using var data = new TempDirectory();
        var kit = Setup(data.Path, RbacRoles.Manager);
        var day = BaseTime.AddDays(3);
        var operation = CreateOperation(kit.Ops, kit.Org, BaseTime);
        var type = kit.Ops.CreateResourceType(
            kit.Org,
            new ResourceTypeWriteInput(
                "shared_room",
                "Shared room",
                null,
                OperationsResourceCapacityShapes.CalendarTime,
                2,
                2,
                true,
                0,
                0,
                0),
            Owner,
            BaseTime).Current!;
        var room = kit.Ops.CreateResource(
            kit.Org,
            new ResourceWriteInput(
                type.ResourceTypeId,
                "Shared room",
                null,
                false,
                OperationsResourceStatuses.Active,
                "UTC",
                null,
                false,
                null,
                null,
                false,
                2,
                null,
                false,
                null,
                null,
                null,
                null,
                null),
            Owner,
            BaseTime).Current!;

        var hold1 = kit.Ops.HoldReservationSet(
            kit.Org,
            new ReservationSetCreateInput(
                [new ReservationItemInput(room.ResourceId, day.AddHours(12), day.AddHours(13), 1)],
                OperationId: operation.OperationId,
                HoldMinutes: 60),
            Owner,
            BaseTime);
        var hold2 = kit.Ops.HoldReservationSet(
            kit.Org,
            new ReservationSetCreateInput(
                [new ReservationItemInput(room.ResourceId, day.AddHours(12).AddMinutes(30), day.AddHours(13).AddMinutes(30), 1)],
                OperationId: operation.OperationId,
                HoldMinutes: 60),
            Owner,
            BaseTime.AddSeconds(1));
        Assert.Equal(OperationsReservationStatuses.Held, hold2.Status);
        var conflict = Assert.Throws<OperationsReservationConflictException>(() =>
            kit.Ops.HoldReservationSet(
                kit.Org,
                new ReservationSetCreateInput(
                    [new ReservationItemInput(room.ResourceId, day.AddHours(12).AddMinutes(15), day.AddHours(12).AddMinutes(45), 1)],
                    OperationId: operation.OperationId,
                    HoldMinutes: 60),
                Owner,
                BaseTime.AddSeconds(2)));
        Assert.Equal(2, conflict.CompetingReservationIds.Count);

        kit.Ops.UpdateResourceType(
            kit.Org,
            type.ResourceTypeId,
            new ResourceTypeWriteInput(
                null, null, null, null, null, null, false, null, null, null),
            type.UpdatedAt,
            BaseTime.AddSeconds(3));
        Assert.False(kit.Ops.GetResource(kit.Org, room.ResourceId)!.AllowSameOperationOverlap);

        var listAsOf = kit.Ops.ListReservationSets(
            kit.Org, room.ResourceId, asOf: BaseTime.AddMinutes(30));
        Assert.Equal(2, listAsOf.Count);
        Assert.Empty(kit.Ops.ListReservationSets(
            kit.Org, room.ResourceId, asOf: BaseTime.AddMinutes(120)));
        Assert.Equal(
            OperationsReservationStatuses.Held,
            kit.Ops.GetReservationSet(kit.Org, hold1.ReservationSetId)!.Status);

        var gapType = kit.Ops.CreateResourceType(
            kit.Org,
            new ResourceTypeWriteInput(
                "gap_room",
                "Gap room",
                null,
                OperationsResourceCapacityShapes.CalendarTime,
                1,
                1,
                false,
                0,
                0,
                300),
            Owner,
            BaseTime).Current!;
        var gapRoom = kit.Ops.CreateResource(
            kit.Org,
            new ResourceWriteInput(
                gapType.ResourceTypeId,
                "Gap room",
                null,
                false,
                OperationsResourceStatuses.Active,
                "UTC",
                null,
                false,
                null,
                null,
                false,
                1,
                null,
                false,
                null,
                null,
                null,
                null,
                300),
            Owner,
            BaseTime).Current!;
        _ = kit.Ops.HoldReservationSet(
            kit.Org,
            new ReservationSetCreateInput(
                [new ReservationItemInput(gapRoom.ResourceId, day.AddHours(10), day.AddHours(11), 1)],
                HoldMinutes: 60),
            Owner,
            BaseTime.AddSeconds(4));
        kit.Ops.UpdateResource(
            kit.Org,
            gapRoom.ResourceId,
            new ResourceWriteInput(
                gapType.ResourceTypeId,
                "Gap room",
                null,
                false,
                null,
                null,
                null,
                false,
                null,
                null,
                false,
                null,
                null,
                false,
                null,
                null,
                null,
                null,
                900),
            gapRoom.UpdatedAt,
            BaseTime.AddSeconds(5));
        Assert.Throws<OperationsReservationConflictException>(() =>
            kit.Ops.HoldReservationSet(
                kit.Org,
                new ReservationSetCreateInput(
                    [new ReservationItemInput(gapRoom.ResourceId, day.AddHours(11).AddMinutes(10), day.AddHours(11).AddMinutes(20), 1)],
                    HoldMinutes: 60),
                Owner,
                BaseTime.AddSeconds(6)));

        var otherOrg = kit.Rbac.Store.CreateOrganization("Other phase 5 org", null, "user_owner");
        var otherType = CreateCapacityOneType(kit.Ops, otherOrg.OrganizationId);
        var otherRoom = CreateAlwaysOpenResource(
            kit.Ops, otherType.ResourceTypeId, "Other room", otherOrg.OrganizationId);
        var otherHold = kit.Ops.HoldReservationSet(
            otherOrg.OrganizationId,
            new ReservationSetCreateInput(
                [new ReservationItemInput(otherRoom.ResourceId, day.AddHours(15), day.AddHours(16), 1)],
                HoldMinutes: 15),
            Owner,
            BaseTime);
        Assert.True(kit.Ops.ExpireReservationHolds(kit.Org, BaseTime.AddHours(2)) > 0);
        Assert.Equal(
            OperationsReservationStatuses.Held,
            kit.Ops.GetReservationSet(otherOrg.OrganizationId, otherHold.ReservationSetId)!.Status);
        Assert.True(kit.Ops.ExpireReservationHolds(BaseTime.AddHours(2)) > 0);
        Assert.Equal(
            OperationsReservationStatuses.Expired,
            kit.Ops.GetReservationSet(otherOrg.OrganizationId, otherHold.ReservationSetId)!.Status);
    }

    private static ResourceTypeRecord CreateCapacityOneType(
        OperationsStore store,
        string organizationId = "org_a") =>
        store.CreateResourceType(
            organizationId,
            new ResourceTypeWriteInput(
                "room",
                "Room",
                null,
                OperationsResourceCapacityShapes.CalendarTime,
                1,
                1,
                false,
                0,
                0,
                0),
            Owner,
            BaseTime).Current!;

    private static ResourceRecord CreateAlwaysOpenResource(
        OperationsStore store,
        string resourceTypeId,
        string name,
        string organizationId = "org_a") =>
        store.CreateResource(
            organizationId,
            new ResourceWriteInput(
                resourceTypeId,
                name,
                null,
                false,
                OperationsResourceStatuses.Active,
                "UTC",
                null,
                false,
                null,
                null,
                false,
                1,
                null,
                false,
                null,
                null,
                null,
                null,
                null),
            Owner,
            BaseTime).Current!;

    private static OperationsCalendarWriteInput CalendarInput(
        string name,
        string timeZone,
        IReadOnlyList<OperationsCalendarWeeklyWindow>? weeklyWindows = null) =>
        new(
            name,
            null,
            false,
            timeZone,
            weeklyWindows ?? [],
            [],
            [],
            []);

    private static OperationRecord CreateOperation(
        OperationsStore store,
        string organizationId,
        DateTimeOffset now)
    {
        var draft = new OperationTypeDefinitionDraft(
            "engagement",
            "Engagement",
            "Operation type",
            new OperationTypeDefinitionSchema(
                "open",
                ["open", "closed", "cancelled"],
                new Dictionary<string, IReadOnlyList<string>>
                {
                    ["open"] = ["closed", "cancelled"],
                    ["closed"] = [],
                    ["cancelled"] = [],
                },
                [],
                [],
                null,
                null,
                null));
        store.CreateOperationTypeDraft(organizationId, draft, now);
        store.PublishOperationType(organizationId, "engagement", 1, now.AddSeconds(1));
        return store.CreateOperation(
            organizationId,
            "engagement",
            1,
            "Phase 5 operation",
            null,
            null,
            null,
            null,
            null,
            Owner,
            now.AddSeconds(2));
    }

    private static RuleRecord CreateReservationRule(
        TestKit kit,
        string resourceId,
        DateTimeOffset startAt,
        DateTimeOffset endAt,
        DateTimeOffset now)
    {
        var draft = new RuleDraft(
            "Hold room after reservation",
            null,
            new RuleTriggerDefinition(
                "event", EventType: "reservation.created", Source: "internal"),
            [],
            [
                new RuleActionDefinition(
                    "reservation.request",
                    new Dictionary<string, JsonElement>
                    {
                        ["resourceId"] = JsonSerializer.SerializeToElement(
                            resourceId, OperationsJson.Options),
                    },
                    new Dictionary<string, JsonElement>
                    {
                        ["startAt"] = JsonSerializer.SerializeToElement(
                            startAt.ToString("O"), OperationsJson.Options),
                        ["endAt"] = JsonSerializer.SerializeToElement(
                            endAt.ToString("O"), OperationsJson.Options),
                        ["holdMinutes"] = JsonSerializer.SerializeToElement(
                            15, OperationsJson.Options),
                    }),
            ],
            kit.Identity.ServiceIdentityId);
        var rule = kit.Ops.CreateRule(kit.Org, draft, "user_owner", now);
        kit.Ops.SetRuleStatus(kit.Org, rule.RuleId, true, rule.UpdatedAt, now);
        return kit.Ops.GetRule(kit.Org, rule.RuleId)!;
    }

    private static TestKit Setup(string data, string role)
    {
        var security = new SecurityStore(Path.Combine(data, "app.db"));
        var projects = new ProjectStore(Path.Combine(data, "projects.db"));
        var rbac = new RbacService(security, projects);
        var organization = security.CreateOrganization(
            "Phase 5 exit org", null, "user_owner");
        var identity = security.CreateServiceIdentity(
            organization.OrganizationId,
            "automation",
            null,
            [role],
            "user_owner",
            "tok_" + Guid.NewGuid().ToString("N"),
            "sf_test",
            "hash_" + Guid.NewGuid().ToString("N"),
            ["read"],
            null);
        var ops = new OperationsStore(Path.Combine(data, "operations.db"));
        var auditStore = new AuditStore(Path.Combine(data, "audit.db"));
        var trail = new AuditTrail(new AuditService(auditStore), data);
        var diagnostics = new WorkflowRunStore(
            Path.Combine(data, "run-diagnostics.db"));
        return new TestKit(
            projects,
            rbac,
            organization.OrganizationId,
            identity,
            ops,
            auditStore,
            trail,
            diagnostics);
    }

    private sealed record TestKit(
        ProjectStore Projects,
        RbacService Rbac,
        string Org,
        ServiceIdentityRecord Identity,
        OperationsStore Ops,
        AuditStore Audit,
        AuditTrail Trail,
        WorkflowRunStore Diagnostics);

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-phase5-exit-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, recursive: true);
                }
            }
            catch (IOException)
            {
            }
        }
    }
}
