using Platform.Identity;
using Platform.Identity.Assurance;

namespace Gateway.UnitTests.Identity;

/// <summary>
/// persona-assurance: a token proves only the assurance its provider maps, and a subject is compared with its persona's needs.
/// </summary>
public sealed class TokenAssuranceTests
{
    private const string Aal3Acr = "http://idmanagement.gov/ns/assurance/aal/3";

    /// <summary>Without mapped evidence a token proves AAL1 and IAL1; the default MFA methods prove AAL2.</summary>
    [Fact]
    public void Unmapped_IsMinimum_AndMfaIsAal2()
    {
        var options = new AssuranceOptions();

        Assert.Equal(TokenAssurance.Minimum, TokenAssurance.Read(new Dictionary<string, object> { ["amr"] = "pwd" }, options));
        Assert.Equal(new TokenAssurance(2, 1), TokenAssurance.Read(new Dictionary<string, object> { ["amr"] = new[] { "pwd", "MFA" } }, options));
        Assert.Equal(TokenAssurance.Minimum, TokenAssurance.Read(new Dictionary<string, object> { ["acr"] = Aal3Acr }, options));
    }

    /// <summary>Mapped <c>acr</c> URIs and a numeric IAL claim raise the levels; the highest wins.</summary>
    [Fact]
    public void MappedEvidence_RaisesLevels()
    {
        var options = new AssuranceOptions { AcrValues = [new AssuranceValue { Value = Aal3Acr, Aal = 3 }], IalClaim = "ial" };

        var read = TokenAssurance.Read(new Dictionary<string, object> { ["acr"] = Aal3Acr, ["amr"] = "mfa", ["ial"] = "2" }, options);

        Assert.Equal(new TokenAssurance(3, 2), read);
        Assert.Equal(1, TokenAssurance.Read(new Dictionary<string, object> { ["ial"] = "7" }, options).Ial);
    }

    /// <summary>A level outside 1-3 is a configuration error.</summary>
    [Fact]
    public void OutOfRangeMapping_IsRejected()
    {
        var options = new AssuranceOptions { AmrValues = [new AssuranceValue { Value = "hwk", Aal = 4 }] };

        Assert.Throws<InvalidOperationException>(() => options.Validate("humans"));
    }

    /// <summary>The persona's provider, AAL and IAL are each checked.</summary>
    [Fact]
    public void Check_ComparesProviderAndLevels()
    {
        var subject = new ValidatedIdentity("humans", TokenRole.Subject, "h-1", "https://humans.test", new Dictionary<string, object>(), DateTimeOffset.UtcNow.AddMinutes(5), "member", Assurance: new TokenAssurance(2, 1));

        Assert.Null(SubjectAssurance.Check(subject, "member", "humans", 2, null));
        Assert.Equal(IdentityReasons.PersonaProviderMismatch, SubjectAssurance.Check(subject, "member", "partners", 1, null)?.Reason);
        Assert.Equal(IdentityReasons.AssuranceInsufficient, SubjectAssurance.Check(subject, "member", null, 3, null)?.Reason);
        Assert.Equal(IdentityReasons.AssuranceInsufficient, SubjectAssurance.Check(subject, "member", null, 2, 2)?.Reason);
        Assert.Equal(IdentityReasons.AssuranceInsufficient, SubjectAssurance.Check(subject with { Assurance = null }, "member", null, 2, null)?.Reason);
    }
}
