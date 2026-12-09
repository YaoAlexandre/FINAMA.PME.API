using Finama.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finama.Commerce.Core.Domain
{
    public enum TypeClient { Particulier = 1, Entreprise = 2 }
    public enum TypeMouvementFidelite { Gain = 1, Utilisation = 2, Ajustement = 3, Expiration = 4 }

    public class Client : TenantEntity
    {
        public string Code { get; set; } = "";               // CLI-00001, unique par tenant
        public string Nom { get; set; } = "";
        public TypeClient Type { get; set; } = TypeClient.Particulier;
        public string? Telephone { get; set; }
        /// <summary>Deuxième numéro (facultatif) : affiché sur la fiche et pris en compte par la recherche.</summary>
        public string? Telephone2 { get; set; }
        public string? Email { get; set; }
        public string? Adresse { get; set; }
        /// <summary>Canal de contact préféré (WhatsApp, appel, SMS, Facebook…).</summary>
        public string? Canal { get; set; }
        /// <summary>Note libre sur le client (préférences, remarques).</summary>
        public string? Commentaire { get; set; }
        public string? Nif { get; set; }                     // entreprises : identifiant fiscal
        public Guid? TiersId { get; set; }                   // rattachement futur au Tiers comptable Finama (compte 411)
        public decimal PlafondCredit { get; set; }           // 0 = vente à crédit interdite
        public decimal SoldeCredit { get; set; }             // créance en cours
        public int PointsFidelite { get; set; }
        public DateTime DateCreation { get; set; }
        public DateTime? DateDerniereVente { get; set; }
        public bool EstActif { get; set; } = true;

        /// <summary>
        /// Livreur : il emporte les commandes des clients ; ce qui lui est « payé au livreur » s'ajoute à SoldeLivreur,
        /// qu'il régularise ensuite (« Encaisser »). Il peut aussi acheter pour lui (SoldeCredit, comme tout client).
        /// </summary>
        public bool EstLivreur { get; set; }

        /// <summary>Livreur : argent des livraisons « payées au livreur » qu'il doit rapporter, distinct de son crédit client personnel.</summary>
        public decimal SoldeLivreur { get; set; }
        /// <summary>Livreur : montant maximum qu'il peut avoir à rapporter (0 = livraisons payées au livreur interdites).</summary>
        public decimal PlafondLivreur { get; set; }

        /// <summary>
        /// Concurrence optimiste : deux caisses qui vendent au même client ne peuvent plus écraser
        /// le solde de crédit ni les points (la vente est rejouée par Transactions.ExecuterAsync).
        /// </summary>
        [System.ComponentModel.DataAnnotations.Timestamp]
        public byte[] RowVersion { get; set; } = [];
    }

    /// <summary>Journal de fidélité : insertion seule. Points signés (+ gain, − utilisation).</summary>
    public class MouvementFidelite : TenantEntity
    {
        public Guid ClientId { get; set; }
        public Guid? VenteId { get; set; }
        public TypeMouvementFidelite Type { get; set; }
        public int Points { get; set; }
        public int SoldeApres { get; set; }
        public string? Motif { get; set; }
        public DateTime DateMouvement { get; set; }
    }

    /// <summary>
    /// Règlement d'une vente à crédit (ex. le livreur qui verse le lendemain) : diminue la créance du client.
    /// Insertion seule ; passé en comptabilité (trésorerie / clients) si la liaison est active.
    /// Hors session de caisse : l'argent n'entre pas dans le tiroir compté à la clôture.
    /// </summary>
    public class ReglementCredit : TenantEntity
    {
        public Guid ClientId { get; set; }
        public decimal Montant { get; set; }
        public ModePaiement Mode { get; set; }               // Espèces, Carte (banque) ou Mobile Money
        public string? Reference { get; set; }
        public DateTime DateReglement { get; set; }
        public decimal SoldeApres { get; set; }
        public Guid UtilisateurId { get; set; }
        /// <summary>Vrai : versement d'un livreur (diminue SoldeLivreur) ; faux : règlement de son crédit client.</summary>
        public bool Livraison { get; set; }
    }
}

namespace Finama.Commerce.Infrastructure.Configurations
{
    using Finama.Commerce.Core.Domain;

    public class ClientConfiguration : IEntityTypeConfiguration<Client>
    {
        public void Configure(EntityTypeBuilder<Client> builder)
        {
            builder.HasKey(c => c.Id);
            builder.Property(c => c.Code).IsRequired().HasMaxLength(30);
            builder.Property(c => c.Nom).IsRequired().HasMaxLength(200);
            builder.Property(c => c.Telephone).HasMaxLength(30);
            builder.Property(c => c.Telephone2).HasMaxLength(30);
            builder.Property(c => c.Email).HasMaxLength(150);
            builder.Property(c => c.Adresse).HasMaxLength(300);
            builder.Property(c => c.Canal).HasMaxLength(30);
            builder.Property(c => c.Commentaire).HasMaxLength(500);
            builder.Property(c => c.Nif).HasMaxLength(50);
            builder.Property(c => c.PlafondCredit).HasPrecision(18, 2);
            builder.Property(c => c.SoldeCredit).HasPrecision(18, 2);
            builder.Property(c => c.SoldeLivreur).HasPrecision(18, 2);
            builder.Property(c => c.PlafondLivreur).HasPrecision(18, 2);

            builder.HasIndex(c => new { c.TenantId, c.Code }).IsUnique();
            builder.HasIndex(c => new { c.TenantId, c.Telephone });
        }
    }

    public class ReglementCreditConfiguration : IEntityTypeConfiguration<ReglementCredit>
    {
        public void Configure(EntityTypeBuilder<ReglementCredit> builder)
        {
            builder.ToTable("ReglementsCredit");
            builder.HasKey(r => r.Id);
            builder.Property(r => r.Montant).HasPrecision(18, 2);
            builder.Property(r => r.SoldeApres).HasPrecision(18, 2);
            builder.Property(r => r.Reference).HasMaxLength(100);
            builder.HasIndex(r => new { r.TenantId, r.ClientId, r.DateReglement });
        }
    }

    public class MouvementFideliteConfiguration : IEntityTypeConfiguration<MouvementFidelite>
    {
        public void Configure(EntityTypeBuilder<MouvementFidelite> builder)
        {
            builder.HasKey(m => m.Id);
            builder.Property(m => m.Motif).HasMaxLength(200);
            builder.HasIndex(m => new { m.TenantId, m.ClientId, m.DateMouvement });
        }
    }
}
