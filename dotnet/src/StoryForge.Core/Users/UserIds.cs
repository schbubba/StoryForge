namespace StoryForge.Core.Users;

/// <summary>Stable ids for users the host creates itself.</summary>
public static class UserIds
{
    /// <summary>The single local owner. Connection rows already use this id.</summary>
    public const string LocalOwner = "user_local_owner";
}
