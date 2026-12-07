using Finama.Commerce.Core.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finama.Commerce.Infrastructure.Configurations;

public class SortieCaisseConfiguration : IEntityTypeConfiguration<SortieCaisse>
{
    public void Configure(EntityTypeBuilder<SortieCaisse> b)
    {
        b.ToTable("SortiesCaisse");
        b.Property(x => x.Montant).HasPrecision(18, 2);
        b.Property(x => x.Motif).HasMaxLength(200).IsRequired();
        b.Property(x => x.Source).HasMaxLength(20).IsRequired();
        b.Property(x => x.SaisiParNom).HasMaxLength(150);
        b.HasIndex(x => x.SessionCaisseId);
        b.HasIndex(x => new { x.TenantId, x.Source, x.SourceId });
    }
}
