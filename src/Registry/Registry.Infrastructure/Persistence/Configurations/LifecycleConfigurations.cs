using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Registry.Domain.Agents;
using Registry.Domain.Lifecycle;
using Registry.Domain.Models;
using Registry.Domain.Vendors;

namespace Registry.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="Recertification"/> to the <c>recertifications</c> table (ADR-0012 decision 7).
/// </summary>
internal sealed class RecertificationConfiguration : IEntityTypeConfiguration<Recertification>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<Recertification> builder)
    {
        builder.ToTable("recertifications");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.Decision).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.DecidedBy).HasMaxLength(200);
        builder.Property(r => r.Notes).HasMaxLength(4000);
        builder.HasOne<Agent>().WithMany().HasForeignKey(r => r.AgentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(r => new { r.AgentId, r.DecidedAt });
    }
}

/// <summary>
/// Maps <see cref="GatewayCredential"/> to the <c>gateway_credentials</c> table (ADR-0016 decision 7). The secret hash
/// is unique, so introspection is one indexed lookup.
/// </summary>
internal sealed class GatewayCredentialConfiguration : IEntityTypeConfiguration<GatewayCredential>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<GatewayCredential> builder)
    {
        builder.ToTable("gateway_credentials");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.EnvironmentType).HasConversion<string>().HasMaxLength(16);
        builder.Property(c => c.PrincipalId).HasMaxLength(200);
        builder.Property(c => c.SecretHash).HasMaxLength(64);
        builder.HasIndex(c => c.SecretHash).IsUnique();
        builder.Property(c => c.Last4).HasMaxLength(4);
        builder.Property(c => c.IssuedBy).HasMaxLength(200);
        builder.Property(c => c.RevokedBy).HasMaxLength(200);
        builder.Property(c => c.RevocationReason).HasMaxLength(2000);
        builder.HasOne<Agent>().WithMany().HasForeignKey(c => c.AgentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(c => new { c.AgentId, c.EnvironmentType });
        builder.HasXminConcurrencyToken();
    }
}

/// <summary>
/// Maps <see cref="AiModel"/> to the <c>models</c> table (ADR-0016 decision 5).
/// </summary>
internal sealed class AiModelConfiguration : IEntityTypeConfiguration<AiModel>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<AiModel> builder)
    {
        builder.ToTable("models");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.Property(m => m.Key).HasMaxLength(80);
        builder.HasIndex(m => m.Key).IsUnique();
        builder.Property(m => m.ModelId).HasMaxLength(200);
        builder.Property(m => m.OptOutEvidence).HasMaxLength(2000);
        builder.Property(m => m.Status).HasConversion<string>().HasMaxLength(16);
        builder.HasOne<Vendor>().WithMany().HasForeignKey(m => m.VendorId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(m => new { m.VendorId, m.ModelId });
        builder.HasXminConcurrencyToken();
    }
}

/// <summary>
/// Maps <see cref="AgentEvaluation"/> to the <c>agent_evaluations</c> table (ADR-0016 decision 2).
/// </summary>
internal sealed class AgentEvaluationConfiguration : IEntityTypeConfiguration<AgentEvaluation>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<AgentEvaluation> builder)
    {
        builder.ToTable("agent_evaluations");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Suite).HasMaxLength(200);
        builder.Property(e => e.Dataset).HasMaxLength(200);
        builder.Property(e => e.DatasetOwner).HasMaxLength(320);
        builder.Property(e => e.Evidence).HasMaxLength(2000);
        builder.Property(e => e.RecordedBy).HasMaxLength(200);
        builder.HasOne<Agent>().WithMany().HasForeignKey(e => e.AgentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(e => new { e.AgentId, e.EvaluatedAt });
    }
}

/// <summary>
/// Maps <see cref="CredentialRevocation"/> to the <c>credential_revocations</c> table (ADR-0012 decision 8).
/// </summary>
internal sealed class CredentialRevocationConfiguration : IEntityTypeConfiguration<CredentialRevocation>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<CredentialRevocation> builder)
    {
        builder.ToTable("credential_revocations");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.EnvironmentType).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.PrincipalId).HasMaxLength(200);
        builder.Property(r => r.CredentialKind).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.Reason).HasMaxLength(32);
        builder.Property(r => r.Adapter).HasMaxLength(64);
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.Detail).HasMaxLength(2000);
        builder.Property(r => r.ConfirmedBy).HasMaxLength(200);
        builder.Ignore(r => r.IsDone);
        builder.HasOne<Agent>().WithMany().HasForeignKey(r => r.AgentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(r => new { r.AgentId, r.Status });
        builder.HasXminConcurrencyToken();
    }
}
