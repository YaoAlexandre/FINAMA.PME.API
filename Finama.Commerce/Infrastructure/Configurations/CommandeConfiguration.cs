using Finama.Commerce.Core.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finama.Commerce.Infrastructure.Configurations;

public class CommandeConfiguration : IEntityTypeConfiguration<Commande>
{
    public void Configure(EntityTypeBuilder<Commande> builder)
    {
        builder.ToTable("Commandes");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Numero).IsRequired().HasMaxLength(30);
        builder.Property(c => c.FraisLivraison).HasPrecision(18, 2);
        builder.Property(c => c.TotalEstime).HasPrecision(18, 2);
        builder.Property(c => c.DatePrevue).HasColumnType("date");

        builder.HasMany(c => c.Lignes)
               .WithOne()
               .HasForeignKey(l => l.CommandeId)
               .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(c => new { c.TenantId, c.Numero }).IsUnique();
        // Réservations : commandes en attente d'un magasin
        builder.HasIndex(c => new { c.TenantId, c.MagasinId, c.Statut });
    }
}

public class CommandeLigneConfiguration : IEntityTypeConfiguration<CommandeLigne>
{
    public void Configure(EntityTypeBuilder<CommandeLigne> builder)
    {
        builder.ToTable("CommandeLignes");
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Libelle).IsRequired().HasMaxLength(200);
        builder.Property(l => l.Quantite).HasPrecision(18, 3);
        builder.Property(l => l.PrixUnitaireTTC).HasPrecision(18, 2);
        builder.HasIndex(l => new { l.TenantId, l.ProduitId });
    }
}
