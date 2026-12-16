using Finama.Commerce.Core.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finama.Commerce.Infrastructure.Configurations;

public class RetourVenteConfiguration : IEntityTypeConfiguration<RetourVente>
{
    public void Configure(EntityTypeBuilder<RetourVente> b)
    {
        b.ToTable("RetoursVente");
        b.Property(x => x.Numero).HasMaxLength(30).IsRequired();
        b.Property(x => x.Motif).HasMaxLength(200).IsRequired();
        b.Property(x => x.SaisiParNom).HasMaxLength(150);
        b.Property(x => x.TotalHT).HasPrecision(18, 2);
        b.Property(x => x.TotalTVA).HasPrecision(18, 2);
        b.Property(x => x.TotalTTC).HasPrecision(18, 2);
        b.HasMany(x => x.Lignes).WithOne().HasForeignKey(l => l.RetourVenteId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.VenteId);
        b.HasIndex(x => new { x.TenantId, x.DateRetour });
    }
}

public class RetourVenteLigneConfiguration : IEntityTypeConfiguration<RetourVenteLigne>
{
    public void Configure(EntityTypeBuilder<RetourVenteLigne> b)
    {
        b.ToTable("RetoursVenteLignes");
        b.Property(x => x.Libelle).HasMaxLength(250);
        b.Property(x => x.Quantite).HasPrecision(18, 3);
        b.Property(x => x.PrixUnitaireTTC).HasPrecision(18, 2);
        b.Property(x => x.MontantHT).HasPrecision(18, 2);
        b.Property(x => x.MontantTVA).HasPrecision(18, 2);
        b.Property(x => x.MontantTTC).HasPrecision(18, 2);
        b.HasIndex(x => x.VenteLigneId);
    }
}
