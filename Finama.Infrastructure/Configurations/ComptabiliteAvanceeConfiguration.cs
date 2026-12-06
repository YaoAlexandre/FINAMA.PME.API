using Finama.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finama.Infrastructure.Configurations;

public class IdentificationEntrepriseConfiguration : IEntityTypeConfiguration<IdentificationEntreprise>
{
    public void Configure(EntityTypeBuilder<IdentificationEntreprise> b)
    {
        b.ToTable("IdentificationsEntreprise");
        b.Property(x => x.FormeJuridique).HasMaxLength(60);
        b.Property(x => x.Rccm).HasMaxLength(60);
        b.Property(x => x.NumeroCnss).HasMaxLength(60);
        b.Property(x => x.ActivitePrincipale).HasMaxLength(200);
        b.Property(x => x.CapitalSocial).HasPrecision(18, 2);
        b.Property(x => x.RegimeFiscal).HasMaxLength(60);
        b.Property(x => x.CentreImpots).HasMaxLength(120);
        b.Property(x => x.Dirigeants).HasMaxLength(1000);
        b.Property(x => x.ExpertComptable).HasMaxLength(200);
        b.Property(x => x.CommissaireAuxComptes).HasMaxLength(200);
        b.HasIndex(x => x.TenantId).IsUnique().HasFilter("[TenantId] IS NOT NULL AND [IsDeleted] = 0");
    }
}

public class ImmobilisationConfiguration : IEntityTypeConfiguration<Immobilisation>
{
    public void Configure(EntityTypeBuilder<Immobilisation> b)
    {
        b.ToTable("Immobilisations");
        b.Property(x => x.Code).HasMaxLength(30).IsRequired();
        b.Property(x => x.Libelle).HasMaxLength(200).IsRequired();
        b.Property(x => x.ValeurAcquisition).HasPrecision(18, 2);
        b.Property(x => x.PrixCession).HasPrecision(18, 2);
        b.Property(x => x.Notes).HasMaxLength(500);
        b.HasIndex(x => new { x.TenantId, x.Code });
    }
}

public class DotationImmobilisationConfiguration : IEntityTypeConfiguration<DotationImmobilisation>
{
    public void Configure(EntityTypeBuilder<DotationImmobilisation> b)
    {
        b.ToTable("DotationsImmobilisation");
        b.Property(x => x.Montant).HasPrecision(18, 2);
        b.HasOne(x => x.Immobilisation).WithMany(i => i.Dotations).HasForeignKey(x => x.ImmobilisationId);
        b.HasIndex(x => new { x.ImmobilisationId, x.ExerciceId });
    }
}

public class RapprochementBancaireConfiguration : IEntityTypeConfiguration<RapprochementBancaire>
{
    public void Configure(EntityTypeBuilder<RapprochementBancaire> b)
    {
        b.ToTable("RapprochementsBancaires");
        b.Property(x => x.SoldeReleve).HasPrecision(18, 2);
        b.Property(x => x.SoldeComptable).HasPrecision(18, 2);
        b.Property(x => x.Commentaire).HasMaxLength(500);
        b.HasIndex(x => new { x.TenantId, x.CompteId, x.DateReleve });
    }
}
