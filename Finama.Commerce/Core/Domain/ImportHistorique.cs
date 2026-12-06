using Finama.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finama.Commerce.Core.Domain
{
    /// <summary>Trace d'un import Excel confirmé (clients ou stock) : qui, quand, quel fichier, combien de lignes.</summary>
    public class ImportHistorique : TenantEntity
    {
        public DateTime DateImport { get; set; }
        /// <summary>« Clients » ou « Stock ».</summary>
        public string Type { get; set; } = "";
        public Guid? UtilisateurId { get; set; }
        public string? UtilisateurNom { get; set; }
        public string? NomFichier { get; set; }
        public int NbLignes { get; set; }
        public int NbEnregistrees { get; set; }
        public int NbIgnorees { get; set; }
        public int NbErreurs { get; set; }
        /// <summary>Précisions : magasin, règle pour les articles déjà présents, lignes exclues…</summary>
        public string? Details { get; set; }
    }
}

namespace Finama.Commerce.Infrastructure.Configurations
{
    using Finama.Commerce.Core.Domain;

    public class ImportHistoriqueConfiguration : IEntityTypeConfiguration<ImportHistorique>
    {
        public void Configure(EntityTypeBuilder<ImportHistorique> builder)
        {
            builder.ToTable("ImportsHistorique");
            builder.HasKey(i => i.Id);
            builder.Property(i => i.Type).IsRequired().HasMaxLength(20);
            builder.Property(i => i.UtilisateurNom).HasMaxLength(150);
            builder.Property(i => i.NomFichier).HasMaxLength(200);
            builder.Property(i => i.Details).HasMaxLength(500);
            builder.HasIndex(i => new { i.TenantId, i.Type, i.DateImport });
        }
    }
}
