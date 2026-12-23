namespace Platform.Identity;

/// <summary>
/// Control ids owned by the identity layer.
/// </summary>
public static class IdentityControls
{
    /// <summary>EB-02: tokens must carry the scopes their identity provider is required to grant.</summary>
    public const string TokenScopes = "EB-02";

    /// <summary>AS-01: the subject meets its persona's identity provider and assurance levels.</summary>
    public const string PersonaAssurance = "AS-01";

    /// <summary>PL-10: sessions and the person's authentication last no longer than the agent's tier allows.</summary>
    public const string SessionLimit = "PL-10";
}
