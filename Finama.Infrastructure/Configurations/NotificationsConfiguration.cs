using Finama.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finama.Infrastructure.Configurations;

public class AbonnementPushConfiguration : IEntityTypeConfiguration<AbonnementPush>
{
    public void Configure(EntityTypeBuilder<AbonnementPush> b)
    {
        b.ToTable("AbonnementsPush");
        b.Property(x => x.Endpoint).HasMaxLength(1000).IsRequired();
        b.Property(x => x.P256dh).HasMaxLength(200).IsRequired();
        b.Property(x => x.Auth).HasMaxLength(100).IsRequired();
        b.Property(x => x.Appareil).HasMaxLength(100);
        b.HasIndex(x => x.Endpoint).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.UtilisateurId });
    }
}

public class PaiementAbonnementConfiguration : IEntityTypeConfiguration<PaiementAbonnement>
{
    public void Configure(EntityTypeBuilder<PaiementAbonnement> b)
    {
        b.ToTable("PaiementsAbonnement");
        b.Property(x => x.Montant).HasPrecision(18, 2);
        b.Property(x => x.Devise).HasMaxLength(10).IsRequired();
        b.Property(x => x.Reference).HasMaxLength(100);
        b.Property(x => x.Note).HasMaxLength(500);
        b.Property(x => x.EnregistrePar).HasMaxLength(150);
        b.HasOne(x => x.Tenant).WithMany().HasForeignKey(x => x.TenantId);
        b.HasIndex(x => x.DatePaiement);
        b.HasIndex(x => x.TenantId);
    }
}

public class NotificationEnvoyeeConfiguration : IEntityTypeConfiguration<NotificationEnvoyee>
{
    public void Configure(EntityTypeBuilder<NotificationEnvoyee> b)
    {
        b.ToTable("NotificationsEnvoyees");
        b.Property(x => x.Cle).HasMaxLength(150).IsRequired();
        b.HasIndex(x => new { x.TenantId, x.Cle }).IsUnique();
    }
}

public class JournalAdminConfiguration : IEntityTypeConfiguration<JournalAdmin>
{
    public void Configure(EntityTypeBuilder<JournalAdmin> b)
    {
        b.ToTable("JournalAdmin");
        b.Property(x => x.ParNom).HasMaxLength(150);
        b.Property(x => x.Action).HasMaxLength(80).IsRequired();
        b.Property(x => x.Cible).HasMaxLength(200);
        b.Property(x => x.Details).HasMaxLength(1000);
        b.HasIndex(x => x.DateAction);
        b.HasIndex(x => x.TenantId);
    }
}
