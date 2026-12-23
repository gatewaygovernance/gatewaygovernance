namespace Registry.Domain.Agents;

/// <summary>
/// Rules that follow from the environment an agent identity belongs to (nonprod-data): environment is part of the identity, and
/// only production identities may reach regulated data, so test and staging traffic can never touch live sensitive data.
/// </summary>
public static class EnvironmentRules
{
    /// <summary>
    /// Returns whether an identity in the environment may be granted regulated data classes.
    /// </summary>
    /// <param name="environment">Environment of the identity.</param>
    /// <returns><c>true</c> only for production.</returns>
    public static bool MayHoldRegulatedData(EnvironmentType environment) => environment == EnvironmentType.Prod;
}
