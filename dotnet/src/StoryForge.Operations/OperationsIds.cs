namespace StoryForge.Operations;

/// <summary>Opaque operations identifiers with stable prefixes.</summary>
public static class OperationsIds
{
    public static string NewOperation() => New("op");

    public static string NewRecord() => New("rec");

    public static string NewParty() => New("pty");

    public static string NewCommitment() => New("cmt");

    public static string NewCalendar() => New("cal");

    public static string NewResourceType() => New("rty");

    public static string NewResource() => New("res");

    public static string NewReservationSet() => New("rset");

    public static string NewReservation() => New("rsv");

    public static string NewLink() => New("lnk");

    public static string NewTimelineEntry() => New("tl");

    public static string NewTeam() => New("team");

    public static string NewQueue() => New("queue");

    public static string NewWorkItem() => New("wi");

    public static string NewWorkItemEvent() => New("wiev");

    public static string NewDecision() => New("dec");

    public static string NewOutboxRequest() => New("outbox");

    public static string NewRunInbox() => New("rinbox");

    public static string NewBusinessEvent() => New("evt");

    public static string NewRule() => New("rule");

    public static string NewTrigger() => New("trg");

    public static string NewTriggerFire() => New("tfire");

    public static string NewRuleRun() => New("rrun");

    public static string NewRuleRunAction() => New("ract");

    public static string NewIntegrationConnection() => New("conn");

    public static string NewIntegrationGrant() => New("grant");

    public static string NewIntegrationEndpoint() => New("inend");

    public static string NewIntegrationReceipt() => New("inrcpt");

    public static string NewIntegrationAction() => New("iact");

    public static string NewIntegrationException() => New("iexc");

    public static string NewSavedView() => New("view");

    private static string New(string prefix) =>
        $"{prefix}_{Guid.NewGuid():N}";
}
