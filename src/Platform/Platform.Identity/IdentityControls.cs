using Platform.Controls.Catalog;

namespace Platform.Identity;

/// <summary>
/// Control ids owned by the identity layer.
/// </summary>
public static class IdentityControls
{
    /// <summary>token-scopes: tokens must carry the scopes their identity provider is required to grant.</summary>
    public const string TokenScopes = ControlKeys.TokenScopes;

    /// <summary>persona-assurance: the subject meets its persona's identity provider and assurance levels.</summary>
    public const string PersonaAssurance = ControlKeys.PersonaAssurance;

    /// <summary>session-limit: sessions and the person's authentication last no longer than the agent's tier allows.</summary>
    public const string SessionLimit = ControlKeys.SessionLimit;
}
