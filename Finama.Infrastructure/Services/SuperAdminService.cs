using Finama.Core.DTOs;
using Finama.Core.Entities;
using Finama.Infrastructure.Data;
using Finama.Infrastructure.Seeds;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Finama.Infrastructure.Services;

public interface ISuperAdminService
{
    // Demandes d'accès
    Task<List<DemandeAccesResponseDto>> ObtenirDemandesAccesAsync();
    Task ApprouverDemandeAccesAsync(Guid demandeId);
    Task RefuserDemandeAccesAsync(Guid demandeId);

    // Entreprises
    Task<List<TenantAdminDto>> ObtenirTenantsAsync();
    Task ChangerStatutTenantAsync(Guid tenantId, bool actif);
    Task ActiverAbonnementAsync(Guid tenantId, ActiverAbonnementRequest request);

    // Relance des inscrits qui ne se sont jamais connectés
    Task<List<ProspectARelancerDto>> ObtenirProspectsARelancerAsync();
    Task RelancerProspectAsync(Guid tenantId);

    // Utilisateurs
    Task<List<UtilisateurAdminDto>> ObtenirUtilisateursTenantAsync(Guid tenantId);
    Task ChangerStatutUtilisateurAsync(Guid utilisateurId, bool actif);
    Task ReinitialiserMotDePasseAsync(Guid utilisateurId);
    Task SupprimerUtilisateurAsync(Guid utilisateurId);
    // Rattrapage
    Task<int> InitialiserPlanComptableTenantAsync(Guid tenantId);
    Task<int> InitialiserPlanComptableTousTenantsAsync();
}

public class SuperAdminService : ISuperAdminService
{
    private readonly AppDbContext _db;
    private readonly IEmailService _emailService;
    private readonly Microsoft.Extensions.Configuration.IConfiguration _config;

    /// <summary>Délai minimal entre deux relances d'une même entreprise.</summary>
    private static readonly TimeSpan DelaiEntreRelances = TimeSpan.FromHours(24);
    private const string PrefixeRelance = "relance:";

    public SuperAdminService(AppDbContext db, IEmailService emailService, Microsoft.Extensions.Configuration.IConfiguration config)
    {
        _db = db;
        _emailService = emailService;
        _config = config;
    }

    // ===== Relance des inscrits qui ne se sont jamais connectés =====

    public async Task<List<ProspectARelancerDto>> ObtenirProspectsARelancerAsync()
    {
        // Entreprises actives ayant au moins un utilisateur, dont aucun ne s'est jamais connecté
        var tenants = await _db.Tenants.IgnoreQueryFilters()
            .Where(t => !t.IsDeleted && t.EstActif)
            .Where(t => _db.Utilisateurs.IgnoreQueryFilters().Any(u => u.TenantId == t.Id && !u.IsDeleted))
            .Where(t => !_db.Utilisateurs.IgnoreQueryFilters().Any(u => u.TenantId == t.Id && !u.IsDeleted && u.DerniereConnexionAt != null))
            .Select(t => new
            {
                t.Id, t.Nom, t.Email, t.Telephone, t.DateCreation, t.AbonnementExpireAt,
                Admin = _db.Utilisateurs.IgnoreQueryFilters()
                    .Where(u => u.TenantId == t.Id && !u.IsDeleted && u.Role == RoleUtilisateur.AdminTenant)
                    .OrderBy(u => u.CreatedAt)
                    .Select(u => new { u.Prenom, u.Nom, u.Email })
                    .FirstOrDefault()
            })
            .ToListAsync();

        if (tenants.Count == 0) return new();

        var emails = tenants.Select(t => (t.Admin != null ? t.Admin.Email : t.Email).ToLower()).ToList();
        var telephones = await _db.DemandesAcces.IgnoreQueryFilters()
            .Where(d => emails.Contains(d.Email.ToLower()))
            .OrderByDescending(d => d.DateDemande)
            .Select(d => new { Email = d.Email.ToLower(), d.Telephone })
            .ToListAsync();

        var relances = await _db.Set<NotificationEnvoyee>().IgnoreQueryFilters()
            .Where(n => n.TenantId == null && n.Cle.StartsWith(PrefixeRelance))
            .Select(n => new { n.Cle, n.DateEnvoi })
            .ToListAsync();

        return tenants.Select(t =>
        {
            var email = t.Admin != null ? t.Admin.Email : t.Email;
            var prefixe = $"{PrefixeRelance}{t.Id}:";
            var siennes = relances.Where(r => r.Cle.StartsWith(prefixe)).ToList();
            return new ProspectARelancerDto(
                t.Id, t.Nom,
                t.Admin is null ? "" : $"{t.Admin.Prenom} {t.Admin.Nom}".Trim(),
                email,
                t.Telephone ?? telephones.FirstOrDefault(x => x.Email == email.ToLower())?.Telephone,
                t.DateCreation, t.AbonnementExpireAt,
                siennes.Count,
                siennes.Count == 0 ? null : siennes.Max(r => r.DateEnvoi));
        })
        .OrderBy(p => p.NbRelances).ThenByDescending(p => p.DateInscription)
        .ToList();
    }

    /// <summary>
    /// Envoie un e-mail de relance à l'administrateur d'une entreprise qui ne s'est jamais connecté.
    /// Comme il n'a jamais ouvert de session, un nouveau mot de passe temporaire est joint :
    /// il n'a pas besoin de retrouver le premier e-mail.
    /// </summary>
    public async Task RelancerProspectAsync(Guid tenantId)
    {
        var tenant = await _db.Tenants.IgnoreQueryFilters().FirstOrDefaultAsync(t => t.Id == tenantId && !t.IsDeleted)
            ?? throw new KeyNotFoundException("Entreprise introuvable.");

        if (await _db.Utilisateurs.IgnoreQueryFilters().AnyAsync(u => u.TenantId == tenantId && !u.IsDeleted && u.DerniereConnexionAt != null))
            throw new InvalidOperationException($"{tenant.Nom} s'est déjà connecté à Finama : la relance n'est plus nécessaire.");

        var admin = await _db.Utilisateurs.IgnoreQueryFilters()
            .Where(u => u.TenantId == tenantId && !u.IsDeleted && u.EstActif && u.Role == RoleUtilisateur.AdminTenant)
            .OrderBy(u => u.CreatedAt)
            .FirstOrDefaultAsync()
            ?? throw new InvalidOperationException("Cette entreprise n'a aucun administrateur actif à relancer.");

        var prefixe = $"{PrefixeRelance}{tenantId}:";
        var derniere = await _db.Set<NotificationEnvoyee>().IgnoreQueryFilters()
            .Where(n => n.TenantId == null && n.Cle.StartsWith(prefixe))
            .OrderByDescending(n => n.DateEnvoi)
            .Select(n => (DateTime?)n.DateEnvoi)
            .FirstOrDefaultAsync();
        if (derniere is not null && DateTime.UtcNow - derniere.Value < DelaiEntreRelances)
            throw new InvalidOperationException(
                $"{tenant.Nom} a déjà été relancé il y a moins de 24 h. Attendez avant d'envoyer une nouvelle relance.");

        string motDePasseTemp = "Finama@" + RandomNumberGenerator.GetInt32(100000, 999999);
        var urlConnexion = $"{(_config["App:UrlWeb"] ?? "https://app.finamaweb.com").TrimEnd('/')}/connexion";

        // L'e-mail part d'abord : s'il échoue, rien n'est modifié et l'ancien mot de passe reste valable.
        await _emailService.SendEmailAsync(admin.Email, $"{admin.Prenom}, votre compte Finama vous attend",
            MailRelance(admin.Prenom, tenant.Nom, admin.Email, motDePasseTemp, urlConnexion, tenant.AbonnementExpireAt));

        admin.MotDePasseHash = BCrypt.Net.BCrypt.HashPassword(motDePasseTemp);
        admin.DoitChangerMotDePasse = true;
        admin.OtpCode = null;
        admin.OtpExpireAt = null;
        _db.Set<NotificationEnvoyee>().Add(new NotificationEnvoyee
        {
            TenantId = null,
            Cle = $"{prefixe}{DateTime.UtcNow:yyyyMMddHHmmss}",
            DateEnvoi = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();
    }

    private static string MailRelance(string prenom, string entreprise, string email, string motDePasse, string urlConnexion, DateTime? finEssai)
    {
        static string H(string? v) => System.Net.WebUtility.HtmlEncode(v ?? "");
        var essai = finEssai is { } fin && fin > DateTime.UtcNow
            ? $"<p>Votre essai gratuit court jusqu'au <b>{fin:dd/MM/yyyy}</b> : profitez-en pour tout tester.</p>"
            : "";
        return $"""
            <div style="font-family:Segoe UI,Arial,sans-serif;max-width:560px;margin:auto;color:#1f2937">
              <h2 style="color:#0f766e">Votre compte Finama est prêt</h2>
              <p>Bonjour {H(prenom)},</p>
              <p>Le compte de <b>{H(entreprise)}</b> est actif, mais vous ne vous êtes pas encore connecté.
                 En quelques minutes, ajoutez vos articles, suivez votre stock et encaissez vos premières ventes.</p>
              {essai}
              <p>Voici vos identifiants :</p>
              <table style="font-size:14px;border-collapse:collapse">
                <tr><td style="padding:4px 12px 4px 0;color:#6b7280">E-mail</td><td><b>{H(email)}</b></td></tr>
                <tr><td style="padding:4px 12px 4px 0;color:#6b7280">Mot de passe temporaire</td><td><b>{H(motDePasse)}</b></td></tr>
              </table>
              <p style="margin:24px 0">
                <a href="{H(urlConnexion)}" style="background:#0f766e;color:#ffffff;padding:12px 20px;border-radius:8px;text-decoration:none;font-weight:600">Me connecter à Finama</a>
              </p>
              <p style="font-size:13px;color:#6b7280">Vous choisirez votre propre mot de passe à la première connexion.</p>
              <p>À très vite,<br>L'équipe Finama</p>
            </div>
            """;
    }

    public async Task<List<DemandeAccesResponseDto>> ObtenirDemandesAccesAsync()
    {
        return await _db.Set<DemandeAcces>()
            .OrderByDescending(d => d.DateDemande)
            .Select(d => new DemandeAccesResponseDto(
                d.Id,
                d.NomEntreprise,
                d.NomContact,
                d.PrenomContact,
                d.Email,
                d.Telephone,
                d.PaysId,
                d.Message,
                (int)d.Statut,
                d.DateDemande
            ))
            .ToListAsync();
    }


    public async Task ApprouverDemandeAccesAsync(Guid demandeId)
    {
        var demande = await _db.Set<DemandeAcces>().FindAsync(demandeId)
            ?? throw new KeyNotFoundException("Demande d'accès introuvable.");

        if (demande.Statut == StatutDemandeAcces.Approuvee)
            throw new InvalidOperationException("Cette demande d'accès a déjà été approuvée.");

        var emailNormalise = demande.Email.Trim().ToLower();

        bool emailExiste = await _db.Utilisateurs
            .IgnoreQueryFilters()
            .AnyAsync(u => u.Email.ToLower() == emailNormalise);
        if (emailExiste)
            throw new InvalidOperationException($"Un compte utilisateur existe déjà avec l'adresse {demande.Email}.");

        var pays = await _db.Pays.FirstOrDefaultAsync(p => p.Id == demande.PaysId && p.EstActif)
            ?? throw new KeyNotFoundException("Pays associé introuvable.");

        var slug = GenererSlug(demande.NomEntreprise);
        if (await _db.Tenants.IgnoreQueryFilters().AnyAsync(t => t.SlugUnique == slug))
            slug = $"{slug}-{Guid.NewGuid().ToString()[..4]}";

        var tenantId = Guid.NewGuid();
        string motDePasseTemp = "Finama@" + RandomNumberGenerator.GetInt32(100000, 999999);

        using var transaction = await _db.Database.BeginTransactionAsync();
        try
        {
            var tenant = new Tenant
            {
                Id = tenantId,
                Nom = demande.NomEntreprise,
                SlugUnique = slug,
                Email = emailNormalise,
                PaysId = pays.Id,
                Pays = pays,
                DeviseBase = pays.DeviseCode,
                TauxTVA = pays.TauxTVAStandard,
                PlanComptableCode = "OHADA",
                Plan = PlanAbonnement.Trial,
                AbonnementExpireAt = DateTime.UtcNow.AddDays(AbonnementConstants.DureeEssaiJours),
                EstActif = true
            };
            _db.Tenants.Add(tenant);

            _db.Utilisateurs.Add(new Utilisateur
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                Nom = demande.NomContact,
                Prenom = demande.PrenomContact,
                Email = emailNormalise,
                MotDePasseHash = BCrypt.Net.BCrypt.HashPassword(motDePasseTemp),
                Role = RoleUtilisateur.AdminTenant,
                EstActif = true,
                DoitChangerMotDePasse = true
            });

            _db.ClassesComptables.AddRange(new List<ClasseComptable>
        {
            new() { Numero = 1, Libelle = "Capitaux",        TenantId = tenantId },
            new() { Numero = 2, Libelle = "Immobilisations", TenantId = tenantId },
            new() { Numero = 3, Libelle = "Stocks",          TenantId = tenantId },
            new() { Numero = 4, Libelle = "Tiers",           TenantId = tenantId },
            new() { Numero = 5, Libelle = "Trésorerie",      TenantId = tenantId },
            new() { Numero = 6, Libelle = "Charges",         TenantId = tenantId },
            new() { Numero = 7, Libelle = "Produits",        TenantId = tenantId }
        });

            _db.CompteComptables.AddRange(PlanComptableOhadaSeed.GenererPourTenant(tenantId));

            var annee = DateTime.Today.Year;
            _db.Exercices.Add(new ExerciceComptable
            {
                TenantId = tenantId,
                Annee = annee,
                Libelle = $"Exercice {annee}",
                DateDebut = new DateTime(annee, 1, 1),
                DateFin = new DateTime(annee, 12, 31),
                EstCloture = false
            });

            demande.Statut = StatutDemandeAcces.Approuvee;

            await _db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }

        try
        {
            await _emailService.SendEmailAsync(
                demande.Email,
                "Votre compte Finama SaaS est activé",
                $"<p>Bonjour {demande.PrenomContact},</p><p>Votre demande d'accès pour <b>{demande.NomEntreprise}</b> a été approuvée.</p><p>Voici vos identifiants temporaires :</p><ul><li>Email : {demande.Email}</li><li>Mot de passe : <b>{motDePasseTemp}</b></li></ul><p>Vous devrez le modifier à votre première connexion.</p>");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[EMAIL WARNING] : {ex.Message}");
        }
    }

    public async Task RefuserDemandeAccesAsync(Guid demandeId)
    {
        var demande = await _db.Set<DemandeAcces>().FindAsync(demandeId)
            ?? throw new KeyNotFoundException("Demande d'accès introuvable.");

        if (demande.Statut == StatutDemandeAcces.Approuvee)
            throw new InvalidOperationException("Une demande approuvée ne peut pas être refusée.");

        demande.Statut = StatutDemandeAcces.Rejetee; // adapte au nom réel de ton enum
        await _db.SaveChangesAsync();
    }

    public async Task<List<TenantAdminDto>> ObtenirTenantsAsync()
    {
        return await _db.Tenants
            .IgnoreQueryFilters()
            .Where(t => !t.IsDeleted)
            .OrderByDescending(t => t.AbonnementExpireAt)
            .Select(t => new TenantAdminDto(
                t.Id,
                t.Nom,
                t.Email,
                t.Pays != null ? t.Pays.Nom : "",
                t.Plan.ToString(),
                t.AbonnementExpireAt,
                t.EstActif,
                _db.Utilisateurs.IgnoreQueryFilters()
                    .Count(u => u.TenantId == t.Id && !u.IsDeleted)))
            .ToListAsync();
    }

    public async Task ChangerStatutTenantAsync(Guid tenantId, bool actif)
    {
        var tenant = await _db.Tenants.IgnoreQueryFilters().FirstOrDefaultAsync(t => t.Id == tenantId)
            ?? throw new KeyNotFoundException("Entreprise introuvable.");

        tenant.EstActif = actif;

        // Suspension : on coupe les sessions ouvertes
        if (!actif)
        {
            var users = await _db.Utilisateurs.IgnoreQueryFilters()
                .Where(u => u.TenantId == tenantId).ToListAsync();
            foreach (var u in users)
            {
                u.RefreshToken = null;
                u.RefreshTokenExpireAt = null;
            }
        }

        await _db.SaveChangesAsync();
    }

    public async Task ActiverAbonnementAsync(Guid tenantId, ActiverAbonnementRequest request)
    {
        if (request.DureeJours <= 0)
            throw new InvalidOperationException("La durée doit être supérieure à 0.");

        var tenant = await _db.Tenants.IgnoreQueryFilters().FirstOrDefaultAsync(t => t.Id == tenantId)
            ?? throw new KeyNotFoundException("Entreprise introuvable.");

        // Prolonge à partir de l'échéance actuelle si elle est encore dans le futur
        var depart = tenant.AbonnementExpireAt.HasValue && tenant.AbonnementExpireAt.Value > DateTime.UtcNow
            ? tenant.AbonnementExpireAt.Value
            : DateTime.UtcNow;

        tenant.Plan = request.Plan;
        tenant.AbonnementExpireAt = depart.AddDays(request.DureeJours);
        tenant.EstActif = true;

        await _db.SaveChangesAsync();
    }

    public async Task<List<UtilisateurAdminDto>> ObtenirUtilisateursTenantAsync(Guid tenantId)
    {
        return await _db.Utilisateurs
            .IgnoreQueryFilters()
            .Where(u => u.TenantId == tenantId && !u.IsDeleted)
            .OrderBy(u => u.Nom)
            .Select(u => new UtilisateurAdminDto(
                u.Id, u.TenantId, u.Nom, u.Prenom, u.Email,
                u.Role.ToString(), u.EstActif, u.DerniereConnexionAt))
            .ToListAsync();
    }

    public async Task ChangerStatutUtilisateurAsync(Guid utilisateurId, bool actif)
    {
        var user = await ObtenirUtilisateurModifiableAsync(utilisateurId);

        user.EstActif = actif;
        if (!actif)
        {
            user.RefreshToken = null;
            user.RefreshTokenExpireAt = null;
        }

        await _db.SaveChangesAsync();
    }

    public async Task ReinitialiserMotDePasseAsync(Guid utilisateurId)
    {
        var user = await ObtenirUtilisateurModifiableAsync(utilisateurId);

        string motDePasseTemp = "Finama@" + RandomNumberGenerator.GetInt32(100000, 999999);
        user.MotDePasseHash = BCrypt.Net.BCrypt.HashPassword(motDePasseTemp);
        user.DoitChangerMotDePasse = true;
        user.RefreshToken = null;
        user.RefreshTokenExpireAt = null;
        user.OtpCode = null;
        user.OtpExpireAt = null;

        await _db.SaveChangesAsync();

        try
        {
            await _emailService.SendEmailAsync(
                user.Email,
                "Réinitialisation de votre mot de passe Finama",
                $"<p>Bonjour {user.Prenom},</p><p>Votre mot de passe a été réinitialisé.</p><p>Mot de passe temporaire : <b>{motDePasseTemp}</b></p><p>Vous devrez le modifier à votre prochaine connexion.</p>");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[EMAIL WARNING] : {ex.Message}");
        }
    }

    public async Task SupprimerUtilisateurAsync(Guid utilisateurId)
    {
        var user = await ObtenirUtilisateurModifiableAsync(utilisateurId);

        // Si c'est le dernier admin actif du tenant, on refuse
        if (user.Role == RoleUtilisateur.AdminTenant)
        {
            bool autreAdmin = await _db.Utilisateurs.IgnoreQueryFilters()
                .AnyAsync(u => u.TenantId == user.TenantId
                            && u.Id != user.Id
                            && u.Role == RoleUtilisateur.AdminTenant
                            && u.EstActif && !u.IsDeleted);
            if (!autreAdmin)
                throw new InvalidOperationException("Impossible de supprimer le dernier administrateur de l'entreprise.");
        }

        user.IsDeleted = true;
        user.EstActif = false;
        user.RefreshToken = null;
        user.RefreshTokenExpireAt = null;

        await _db.SaveChangesAsync();
    }

    private async Task<Utilisateur> ObtenirUtilisateurModifiableAsync(Guid utilisateurId)
    {
        var user = await _db.Utilisateurs.IgnoreQueryFilters()
            .FirstOrDefaultAsync(u => u.Id == utilisateurId && !u.IsDeleted)
            ?? throw new KeyNotFoundException("Utilisateur introuvable.");

        if (user.Role == RoleUtilisateur.SuperAdmin)
            throw new InvalidOperationException("Un compte SuperAdmin ne peut pas être modifié ici.");

        return user;
    }

    public async Task<int> InitialiserPlanComptableTenantAsync(Guid tenantId)
    {
        var existe = await _db.Tenants.IgnoreQueryFilters()
            .AnyAsync(t => t.Id == tenantId && !t.IsDeleted);
        if (!existe)
            throw new KeyNotFoundException("Entreprise introuvable.");

        bool modifie = false;

        // 1. Classes comptables
        bool aDesClasses = await _db.ClassesComptables.IgnoreQueryFilters()
            .AnyAsync(c => c.TenantId == tenantId);
        if (!aDesClasses)
        {
            _db.ClassesComptables.AddRange(new List<ClasseComptable>
        {
            new() { Numero = 1, Libelle = "Capitaux",        TenantId = tenantId },
            new() { Numero = 2, Libelle = "Immobilisations", TenantId = tenantId },
            new() { Numero = 3, Libelle = "Stocks",          TenantId = tenantId },
            new() { Numero = 4, Libelle = "Tiers",           TenantId = tenantId },
            new() { Numero = 5, Libelle = "Trésorerie",      TenantId = tenantId },
            new() { Numero = 6, Libelle = "Charges",         TenantId = tenantId },
            new() { Numero = 7, Libelle = "Produits",        TenantId = tenantId }
        });
            modifie = true;
        }

        // 2. Plan de comptes
        bool aDesComptes = await _db.CompteComptables.IgnoreQueryFilters()
            .AnyAsync(c => c.TenantId == tenantId);
        if (!aDesComptes)
        {
            _db.CompteComptables.AddRange(PlanComptableOhadaSeed.GenererPourTenant(tenantId));
            modifie = true;
        }

        // 3. Exercice de l'année en cours
        var annee = DateTime.Today.Year;
        bool aUnExercice = await _db.Exercices.IgnoreQueryFilters()
            .AnyAsync(e => e.TenantId == tenantId && e.Annee == annee);
        if (!aUnExercice)
        {
            _db.Exercices.Add(new ExerciceComptable
            {
                TenantId = tenantId,
                Annee = annee,
                Libelle = $"Exercice {annee}",
                DateDebut = new DateTime(annee, 1, 1),
                DateFin = new DateTime(annee, 12, 31),
                EstCloture = false
            });
            modifie = true;
        }

        if (modifie)
            await _db.SaveChangesAsync();

        return modifie ? 1 : 0;
    }

    public async Task<int> InitialiserPlanComptableTousTenantsAsync()
    {
        var tenantIds = await _db.Tenants.IgnoreQueryFilters()
            .Where(t => !t.IsDeleted)
            .Select(t => t.Id)
            .ToListAsync();

        int repares = 0;
        foreach (var id in tenantIds)
            repares += await InitialiserPlanComptableTenantAsync(id);

        return repares; // nombre d'entreprises effectivement complétées
    }

    private static string GenererSlug(string nom)
    {
        var slug = nom.ToLower()
            .Replace("é", "e").Replace("è", "e").Replace("ê", "e")
            .Replace("à", "a").Replace("â", "a").Replace("ç", "c")
            .Replace("ô", "o").Replace("ù", "u").Replace("î", "i");
        return Regex.Replace(slug, @"[^a-z0-9]+", "-").Trim('-');
    }
}