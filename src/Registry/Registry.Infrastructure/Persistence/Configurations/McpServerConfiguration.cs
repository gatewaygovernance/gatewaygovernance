using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Registry.Domain.Catalog;
using Registry.Domain.People;

namespace Registry.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="McpServer"/> to the <c>mcp_servers</c> table; tools, prompts, resources, the forwarding exception
/// and the injected-credential reference are JSONB.
/// </summary>
internal sealed class McpServerConfiguration : IEntityTypeConfiguration<McpServer>
{
    /// <summary>
    /// Configures the catalog table.
    /// </summary>
    /// <param name="builder">Entity builder.</param>
    public void Configure(EntityTypeBuilder<McpServer> builder)
    {
        builder.ToTable("mcp_servers");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.Key).HasMaxLength(63);
        builder.HasIndex(s => s.Key).IsUnique();
        builder.Property(s => s.Name).HasMaxLength(200);
        builder.Property(s => s.Endpoint).HasMaxLength(2000);
        builder.Property(s => s.Version).HasMaxLength(64);
        builder.Property(s => s.TokenAudience).HasMaxLength(500);
        builder.Property(s => s.RegistrationCommit).HasMaxLength(64);
        builder.Property(s => s.Forwarding).HasConversion<string>().HasMaxLength(32);
        builder.Property(s => s.Status).HasConversion<string>().HasMaxLength(32);
        builder.HasIndex(s => s.Status);
        builder.HasOne<Person>().WithMany().HasForeignKey(s => s.OwnerId).OnDelete(DeleteBehavior.Restrict);

        builder.OwnsOne(s => s.ForwardingException, exception => exception.ToJson());
        builder.OwnsOne(s => s.InjectedCredential, credential => credential.ToJson());
        builder.OwnsOne(s => s.Stack, stack => stack.ToJson());
        builder.OwnsOne(s => s.Operations, operations => operations.ToJson());
        builder.OwnsOne(s => s.Bounds, bounds => bounds.ToJson());
        builder.OwnsMany(s => s.Egress, egress => egress.ToJson());
        builder.Property(s => s.ManifestSignature).HasMaxLength(8000);
        builder.Property(s => s.SignatureKeyId).HasMaxLength(200);
        builder.OwnsMany(s => s.Tools, tools =>
        {
            tools.ToJson();
            tools.Property(t => t.AttestationStatus).HasConversion<string>();
            tools.Property(t => t.InspectionMode).HasConversion<string>();
        });
        builder.OwnsMany(s => s.Prompts, prompts =>
        {
            prompts.ToJson();
            prompts.Property(p => p.AttestationStatus).HasConversion<string>();
            prompts.Property(p => p.InspectionMode).HasConversion<string>();
            prompts.OwnsMany(p => p.Arguments);
        });
        builder.OwnsMany(s => s.Resources, resources =>
        {
            resources.ToJson();
            resources.Property(r => r.AttestationStatus).HasConversion<string>();
            resources.Property(r => r.InspectionMode).HasConversion<string>();
            resources.Ignore(r => r.Address);
        });

        builder.Ignore(s => s.DomainEvents);
        builder.HasXminConcurrencyToken();
    }
}
