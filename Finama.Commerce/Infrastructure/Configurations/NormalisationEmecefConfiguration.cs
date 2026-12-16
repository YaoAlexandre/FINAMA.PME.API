using Finama.Commerce.Core.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finama.Commerce.Infrastructure.Configurations;

public class NormalisationEmecefConfiguration : IEntityTypeConfiguration<NormalisationEmecef>
{
    public void Configure(EntityTypeBuilder<NormalisationEmecef> b)
    {
        b.ToTable("NormalisationsEmecef");
        b.Property(x => x.TypeFacture).HasMaxLength(2).IsRequired();
        b.Property(x => x.Uid).HasMaxLength(100);
        b.Property(x => x.CodeMecef).HasMaxLength(60);
        b.Property(x => x.QrCode).HasMaxLength(500);
        b.Property(x => x.Compteurs).HasMaxLength(100);
        b.Property(x => x.Nim).HasMaxLength(50);
        b.Property(x => x.DateMecef).HasMaxLength(40);
        b.Property(x => x.TotalDgi).HasPrecision(18, 2);
        b.Property(x => x.MessageErreur).HasMaxLength(500);
        // Un seul FV et un seul FA par ticket
        b.HasIndex(x => new { x.VenteId, x.TypeFacture }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.Statut });
    }
}
