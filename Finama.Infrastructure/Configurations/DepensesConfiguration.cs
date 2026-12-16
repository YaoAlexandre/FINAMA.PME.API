using Finama.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finama.Infrastructure.Configurations;

public class DepenseConfiguration : IEntityTypeConfiguration<Depense>
{
    public void Configure(EntityTypeBuilder<Depense> b)
    {
        b.ToTable("Depenses");
        b.Property(x => x.Numero).HasMaxLength(30).IsRequired();
        b.Property(x => x.Objet).HasMaxLength(200).IsRequired();
        b.Property(x => x.Categorie).HasMaxLength(60);
        b.Property(x => x.Beneficiaire).HasMaxLength(150);
        b.Property(x => x.Description).HasMaxLength(1000);
        b.Property(x => x.MontantEstime).HasPrecision(18, 2);
        b.Property(x => x.MontantAutorise).HasPrecision(18, 2);
        b.Property(x => x.MontantPaye).HasPrecision(18, 2);
        b.Property(x => x.DemandeurNom).HasMaxLength(150);
        b.Property(x => x.DecideurNom).HasMaxLength(150);
        b.Property(x => x.CommentaireDecision).HasMaxLength(500);
        b.HasIndex(x => new { x.TenantId, x.Numero }).IsUnique().HasFilter("[TenantId] IS NOT NULL");
        b.HasIndex(x => new { x.TenantId, x.Statut, x.DateDemande });
        b.HasIndex(x => x.RecurrenteId);
        b.HasMany(x => x.Paiements).WithOne(p => p.Depense).HasForeignKey(p => p.DepenseId);
        b.HasMany(x => x.Pieces).WithOne(p => p.Depense).HasForeignKey(p => p.DepenseId);
        b.HasMany(x => x.Evenements).WithOne(p => p.Depense).HasForeignKey(p => p.DepenseId);
    }
}

public class PaiementDepenseConfiguration : IEntityTypeConfiguration<PaiementDepense>
{
    public void Configure(EntityTypeBuilder<PaiementDepense> b)
    {
        b.ToTable("PaiementsDepense");
        b.Property(x => x.Montant).HasPrecision(18, 2);
        b.Property(x => x.Reference).HasMaxLength(100);
        b.Property(x => x.Note).HasMaxLength(300);
        b.Property(x => x.SaisiParNom).HasMaxLength(150);
        b.Property(x => x.CaisseLibelle).HasMaxLength(100);
        b.Property(x => x.EcritureReference).HasMaxLength(30);
        b.HasIndex(x => x.DepenseId);
    }
}

public class PieceDepenseConfiguration : IEntityTypeConfiguration<PieceDepense>
{
    public void Configure(EntityTypeBuilder<PieceDepense> b)
    {
        b.ToTable("PiecesDepense");
        b.Property(x => x.NomFichier).HasMaxLength(200).IsRequired();
        b.Property(x => x.TypeMime).HasMaxLength(100).IsRequired();
        b.Property(x => x.AjouteParNom).HasMaxLength(150);
        b.HasIndex(x => x.DepenseId);
    }
}

public class ParametresDepensesConfiguration : IEntityTypeConfiguration<ParametresDepenses>
{
    public void Configure(EntityTypeBuilder<ParametresDepenses> b)
    {
        b.ToTable("ParametresDepenses");
        b.Property(x => x.SeuilValidation).HasPrecision(18, 2);
        b.HasIndex(x => x.TenantId).IsUnique().HasFilter("[TenantId] IS NOT NULL");
    }
}

public class EvenementDepenseConfiguration : IEntityTypeConfiguration<EvenementDepense>
{
    public void Configure(EntityTypeBuilder<EvenementDepense> b)
    {
        b.ToTable("EvenementsDepense");
        b.Property(x => x.Action).HasMaxLength(100).IsRequired();
        b.Property(x => x.Par).HasMaxLength(150);
        b.Property(x => x.Commentaire).HasMaxLength(500);
        b.HasIndex(x => x.DepenseId);
    }
}

public class CategorieDepenseConfiguration : IEntityTypeConfiguration<CategorieDepense>
{
    public void Configure(EntityTypeBuilder<CategorieDepense> b)
    {
        b.ToTable("CategoriesDepense");
        b.Property(x => x.Nom).HasMaxLength(60).IsRequired();
        b.Property(x => x.BudgetMensuel).HasPrecision(18, 2);
        b.Property(x => x.CompteCharge).HasMaxLength(20);
        b.HasIndex(x => new { x.TenantId, x.Nom }).IsUnique().HasFilter("[TenantId] IS NOT NULL AND [IsDeleted] = 0");
    }
}

public class DepenseRecurrenteConfiguration : IEntityTypeConfiguration<DepenseRecurrente>
{
    public void Configure(EntityTypeBuilder<DepenseRecurrente> b)
    {
        b.ToTable("DepensesRecurrentes");
        b.Property(x => x.Objet).HasMaxLength(200).IsRequired();
        b.Property(x => x.Categorie).HasMaxLength(60);
        b.Property(x => x.Beneficiaire).HasMaxLength(150);
        b.Property(x => x.Description).HasMaxLength(1000);
        b.Property(x => x.Montant).HasPrecision(18, 2);
        b.Property(x => x.DemandeurNom).HasMaxLength(150);
        b.HasIndex(x => new { x.TenantId, x.Active, x.ProchaineEcheance });
    }
}
