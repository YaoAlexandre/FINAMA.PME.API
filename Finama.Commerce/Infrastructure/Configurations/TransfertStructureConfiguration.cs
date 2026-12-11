using Finama.Commerce.Core.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finama.Commerce.Infrastructure.Configurations;

public class TransfertStructureConfiguration : IEntityTypeConfiguration<TransfertStructure>
{
    public void Configure(EntityTypeBuilder<TransfertStructure> b)
    {
        b.ToTable("TransfertsStructures");
        b.Property(x => x.Numero).HasMaxLength(30).IsRequired();
        b.Property(x => x.SourceNom).HasMaxLength(150);
        b.Property(x => x.CibleNom).HasMaxLength(150);
        b.Property(x => x.MagasinSourceNom).HasMaxLength(150);
        b.Property(x => x.MagasinCibleNom).HasMaxLength(150);
        b.Property(x => x.Note).HasMaxLength(500);
        b.Property(x => x.EnvoyeParNom).HasMaxLength(150);
        b.Property(x => x.RecuParNom).HasMaxLength(150);
        b.HasMany(x => x.Lignes).WithOne().HasForeignKey(l => l.TransfertId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.SourceTenantId);
        b.HasIndex(x => x.CibleTenantId);
    }
}

public class TransfertStructureLigneConfiguration : IEntityTypeConfiguration<TransfertStructureLigne>
{
    public void Configure(EntityTypeBuilder<TransfertStructureLigne> b)
    {
        b.ToTable("TransfertsStructuresLignes");
        b.Property(x => x.Libelle).HasMaxLength(250);
        b.Property(x => x.Reference).HasMaxLength(100);
        b.Property(x => x.CodeBarres).HasMaxLength(100);
        b.Property(x => x.NumeroLot).HasMaxLength(100);
        b.Property(x => x.Quantite).HasPrecision(18, 3);
        b.Property(x => x.CoutUnitaire).HasPrecision(18, 4);
    }
}
