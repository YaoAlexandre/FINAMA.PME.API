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
    /// <returns>true si l'e-mail au prospect est parti.</returns>
    Task<bool> RefuserDemandeAccesAsync(Guid demandeId, string? motif = null, bool envoyerEmail = false);

    // Entreprises
    Task<List<TenantAdminDto>> ObtenirTenantsAsync();
    Task ChangerStatutTenantAsync(Guid tenantId, bool actif);
    Task SupprimerTenantAsync(Guid tenantId, string confirmationNom);
    Task ActiverAbonnementAsync(Guid tenantId, ActiverAbonnementRequest request, Guid? parId = null, string? parNom = null);
    Task ModifierEcheanceAsync(Guid tenantId, ModifierEcheanceRequest request);
    Task ModifierAccesAbonnementAsync(Guid tenantId, ModifierAccesAbonnementRequest request);

    // Paiements d'abonnement
    Task<List<PaiementAbonnementDto>> ObtenirPaiementsAsync(DateTime? du, DateTime? au, Guid? tenantId);
    Task<ResumePaiementsDto> ObtenirResumePaiementsAsync();
    Task AnnulerPaiementAsync(Guid paiementId);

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

    // Message à tous les clients
    Task<DestinatairesMessageDto> CompterDestinatairesAsync(string cible);
    Task<ResultatMessageDto> EnvoyerMessageClientsAsync(MessageClientsRequest request);
}

public class SuperAdminService : ISuperAdminService
{
    private readonly AppDbContext _db;
    private readonly IEmailService _emailService;
    private readonly Microsoft.Extensions.Configuration.IConfiguration _config;
    private readonly IJournalAdminService _journal;

    /// <summary>Délai minimal entre deux relances d'une même entreprise.</summary>
    private static readonly TimeSpan DelaiEntreRelances = TimeSpan.FromHours(24);
    private const string PrefixeRelance = "relance:";

    public SuperAdminService(AppDbContext db, IEmailService emailService, Microsoft.Extensions.Configuration.IConfiguration config, IJournalAdminService journal)
    {
        _journal = journal;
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
        await _journal.NoterAsync("Prospect relancé", tenant.Nom, tenant.Id, $"Nouveaux identifiants envoyés à {admin.Email}");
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
                d.DateDemande,
                d.DateTraitement,
                d.MotifRefus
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
            demande.DateTraitement = DateTime.UtcNow;

            await _db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }

        await _journal.NoterAsync("Demande approuvée", demande.NomEntreprise, tenantId,
            $"Compte créé pour {demande.PrenomContact} {demande.NomContact} ({emailNormalise}), essai de {AbonnementConstants.DureeEssaiJours} jours");

        try
        {
            await _emailService.SendEmailAsync(
                demande.Email,
                "Votre compte Finama SaaS est activé",
                $"<p>Bonjour {System.Net.WebUtility.HtmlEncode(demande.PrenomContact)},</p><p>Votre demande d'accès pour <b>{System.Net.WebUtility.HtmlEncode(demande.NomEntreprise)}</b> a été approuvée.</p><p>Voici vos identifiants temporaires :</p><ul><li>Email : {System.Net.WebUtility.HtmlEncode(demande.Email)}</li><li>Mot de passe : <b>{motDePasseTemp}</b></li></ul><p>Vous devrez le modifier à votre première connexion.</p>");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[EMAIL WARNING] : {ex.Message}");
        }
    }

    public async Task<bool> RefuserDemandeAccesAsync(Guid demandeId, string? motif = null, bool envoyerEmail = false)
    {
        var demande = await _db.Set<DemandeAcces>().FindAsync(demandeId)
            ?? throw new KeyNotFoundException("Demande d'accès introuvable.");

        if (demande.Statut == StatutDemandeAcces.Approuvee)
            throw new InvalidOperationException("Une demande approuvée ne peut pas être refusée.");
        if (demande.Statut == StatutDemandeAcces.Rejetee)
            throw new InvalidOperationException("Cette demande a déjà été refusée.");

        motif = string.IsNullOrWhiteSpace(motif) ? null : motif.Trim();
        if (motif is { Length: > 500 })
            throw new InvalidOperationException("Le motif ne doit pas dépasser 500 caractères.");

        demande.Statut = StatutDemandeAcces.Rejetee;
        demande.MotifRefus = motif;
        demande.DateTraitement = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        // Le refus est enregistré même si l'e-mail ne part pas
        var mailEnvoye = false;
        if (envoyerEmail)
        {
            try
            {
                await _emailService.SendEmailAsync(demande.Email, "Votre demande d'accès à Finama",
                    MailRefus(demande.PrenomContact, demande.NomEntreprise, motif));
                mailEnvoye = true;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[EMAIL WARNING] Refus : {ex.Message}"); }
        }

        await _journal.NoterAsync("Demande refusée", demande.NomEntreprise, null,
            $"{(motif is null ? "Sans motif" : "Motif : " + motif)} · e-mail {(mailEnvoye ? "envoyé" : envoyerEmail ? "en échec" : "non envoyé")} ({demande.Email})");

        return mailEnvoye;
    }

    private string MailRefus(string prenom, string entreprise, string? motif)
    {
        static string H(string? v) => System.Net.WebUtility.HtmlEncode(v ?? "");
        var blocMotif = motif is null ? "" : $"""
            <p style="background:#f3f4f6;border-radius:8px;padding:12px 14px;margin:16px 0"><b>Motif :</b> {H(motif).Replace("\n", "<br>")}</p>
            """;
        var whatsapp = new string((_config["Support:WhatsApp"] ?? "").Where(char.IsDigit).ToArray());
        var contact = whatsapp.Length >= 8
            ? $"""<p>Une question ? Écrivez-nous sur <a href="https://wa.me/{whatsapp}" style="color:#0f766e">WhatsApp</a>.</p>"""
            : "";
        return $"""
            <div style="font-family:Segoe UI,Arial,sans-serif;max-width:560px;margin:auto;color:#1f2937">
              <h2 style="color:#0f766e">Votre demande d'accès à Finama</h2>
              <p>Bonjour {H(prenom)},</p>
              <p>Merci de l'intérêt que vous portez à Finama. Après examen, nous ne pouvons pas donner suite
                 pour le moment à la demande d'accès de <b>{H(entreprise)}</b>.</p>
              {blocMotif}
              {contact}
              <p>Cordialement,<br>L'équipe Finama</p>
            </div>
            """;
    }

    public async Task<List<TenantAdminDto>> ObtenirTenantsAsync()
    {
        var liste = await _db.Tenants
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
                    .Count(u => u.TenantId == t.Id && !u.IsDeleted),
                null, 1, null, t.EssaiProJusquau, t.JoursGrace))
            .ToListAsync();

        // Groupes : structures d'un même gérant principal (comptes reliés), facturées ensemble
        var groupes = await GroupesAsync();
        var noms = liste.ToDictionary(t => t.Id, t => t.Nom);
        return liste.Select(t =>
        {
            if (!groupes.TryGetValue(t.Id, out var g) || g.Structures.Count < 2) return t;
            var autres = g.Structures.Where(id => id != t.Id && noms.ContainsKey(id)).Select(id => noms[id]).OrderBy(n => n).ToList();
            return t with { GroupeCle = g.Cle, NbStructures = autres.Count + 1, AutresStructures = autres };
        }).ToList();
    }

    private sealed record GroupeStructures(Guid Cle, HashSet<Guid> Structures);

    /// <summary>
    /// Groupe de chaque structure : gérant principal = son plus ancien administrateur actif ; le groupe réunit toutes
    /// les structures où ce compte (comptes reliés par CompteId) est administrateur actif.
    /// </summary>
    private async Task<Dictionary<Guid, GroupeStructures>> GroupesAsync()
    {
        var admins = await _db.Utilisateurs.IgnoreQueryFilters()
            .Where(u => u.TenantId != null && u.Role == RoleUtilisateur.AdminTenant && u.EstActif && !u.IsDeleted)
            .Select(u => new { TenantId = u.TenantId!.Value, Cle = u.CompteId ?? u.Id, u.CreatedAt })
            .ToListAsync();
        var structuresParCle = admins.GroupBy(a => a.Cle).ToDictionary(g => g.Key, g => g.Select(a => a.TenantId).ToHashSet());
        return admins.GroupBy(a => a.TenantId).ToDictionary(
            g => g.Key,
            g =>
            {
                var cle = g.OrderBy(a => a.CreatedAt).First().Cle;
                return new GroupeStructures(cle, structuresParCle[cle]);
            });
    }

    /// <summary>Structures facturées avec celle-ci (elle-même comprise), non supprimées.</summary>
    private async Task<List<Tenant>> StructuresDuGroupeAsync(Tenant tenant)
    {
        var groupes = await GroupesAsync();
        var ids = groupes.TryGetValue(tenant.Id, out var g) ? g.Structures : [tenant.Id];
        ids.Add(tenant.Id);
        var liste = await _db.Tenants.IgnoreQueryFilters().Where(t => ids.Contains(t.Id) && !t.IsDeleted).ToListAsync();
        if (!liste.Contains(tenant)) liste.Add(tenant);
        return liste.OrderBy(t => t.Id == tenant.Id ? 0 : 1).ThenBy(t => t.Nom).ToList();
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
        await _journal.NoterAsync(actif ? "Entreprise réactivée" : "Entreprise suspendue", tenant.Nom, tenant.Id);
    }

    /// <summary>
    /// Supprime une entreprise (essai, doublon, compte de test). Suppression logique : les données restent en base
    /// mais plus personne ne peut se connecter, et les adresses e-mail sont libérées pour une nouvelle inscription.
    /// </summary>
    public async Task SupprimerTenantAsync(Guid tenantId, string confirmationNom)
    {
        var tenant = await _db.Tenants.IgnoreQueryFilters().FirstOrDefaultAsync(t => t.Id == tenantId && !t.IsDeleted)
            ?? throw new KeyNotFoundException("Entreprise introuvable.");

        if (!string.Equals((confirmationNom ?? "").Trim(), tenant.Nom.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Le nom saisi ne correspond pas au nom de l'entreprise.");

        var utilisateurs = await _db.Utilisateurs.IgnoreQueryFilters()
            .Where(u => u.TenantId == tenantId && !u.IsDeleted)
            .ToListAsync();
        if (utilisateurs.Any(u => RolesPlateforme.Est(u.Role)))
            throw new InvalidOperationException("Cette entreprise contient un compte SuperAdmin : elle ne peut pas être supprimée.");

        var paiements = await _db.PaiementsAbonnement.CountAsync(p => p.TenantId == tenantId);
        if (paiements > 0)
            throw new InvalidOperationException(
                $"{tenant.Nom} a {paiements} paiement(s) enregistré(s) : c'est un vrai client. " +
                "Suspendez-le plutôt, ou annulez d'abord les paiements saisis par erreur.");

        var horodatage = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
        foreach (var u in utilisateurs)
        {
            // L'adresse est renommée pour que la personne puisse se réinscrire plus tard avec le même e-mail
            var ancien = u.Email;
            u.Email = $"supprime-{horodatage}:{ancien}";
            if (u.Email.Length > 200) u.Email = u.Email[..200];
            u.IsDeleted = true;
            u.EstActif = false;
            u.RefreshToken = null;
            u.RefreshTokenExpireAt = null;
            u.OtpCode = null;
            u.OtpExpireAt = null;
            u.UpdatedAt = DateTime.UtcNow;
        }

        tenant.IsDeleted = true;
        tenant.EstActif = false;
        tenant.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        await _journal.NoterAsync("Entreprise supprimée", tenant.Nom, tenant.Id,
            $"{utilisateurs.Count} utilisateur(s) supprimé(s) : {string.Join(", ", utilisateurs.Select(u => u.Email[(u.Email.IndexOf(':') + 1)..]))}");
    }

    public async Task ActiverAbonnementAsync(Guid tenantId, ActiverAbonnementRequest request, Guid? parId = null, string? parNom = null)
    {
        if (request.DureeJours <= 0)
            throw new InvalidOperationException("La durée doit être supérieure à 0.");
        // Prolonger un essai ne débloque rien et ne s'accompagne d'aucun paiement
        if (request.Plan == PlanAbonnement.Trial && request.Montant is > 0)
            throw new InvalidOperationException("Une prolongation d'essai ne s'accompagne pas d'un paiement. Choisissez une formule payante.");

        var tenant = await _db.Tenants.IgnoreQueryFilters().FirstOrDefaultAsync(t => t.Id == tenantId)
            ?? throw new KeyNotFoundException("Entreprise introuvable.");

        // Groupe : toutes les structures du gérant reçoivent la même formule et la même échéance (un seul paiement)
        var structures = request.AppliquerAuGroupe ? await StructuresDuGroupeAsync(tenant) : new List<Tenant> { tenant };

        // Prolonge à partir de l'échéance actuelle si elle est encore dans le futur (la plus lointaine du groupe)
        var depart = structures.Where(t => t.AbonnementExpireAt > DateTime.UtcNow).Select(t => t.AbonnementExpireAt!.Value)
            .DefaultIfEmpty(DateTime.UtcNow).Max();

        foreach (var t in structures)
        {
            t.Plan = request.Plan;
            t.AbonnementExpireAt = depart.AddDays(request.DureeJours);
            t.EstActif = true;
        }
        var noteGroupe = structures.Count > 1 ? $"Groupe de {structures.Count} structures : {string.Join(", ", structures.Select(t => t.Nom))}" : null;

        PaiementAbonnement? paiement = null;
        if (request.Montant is > 0)
        {
            paiement = new PaiementAbonnement
            {
                TenantId = tenant.Id,
                Montant = request.Montant.Value,
                Devise = string.IsNullOrWhiteSpace(tenant.DeviseBase) ? "XOF" : tenant.DeviseBase,
                Mode = request.Mode ?? ModePaiementAbonnement.MobileMoney,
                Reference = string.IsNullOrWhiteSpace(request.Reference) ? null : request.Reference.Trim(),
                Note = string.Join(" · ", new[] { request.Note?.Trim(), noteGroupe }.Where(n => !string.IsNullOrWhiteSpace(n))) is { Length: > 0 } note ? note : null,
                Plan = request.Plan,
                DureeJours = request.DureeJours,
                DatePaiement = DateTime.UtcNow,
                PeriodeDebut = depart,
                PeriodeFin = tenant.AbonnementExpireAt.Value,
                EnregistreParId = parId,
                EnregistrePar = parNom
            };
            _db.PaiementsAbonnement.Add(paiement);
        }

        await _db.SaveChangesAsync();

        await _journal.NoterAsync("Abonnement activé", tenant.Nom, tenant.Id,
            $"{request.Plan}, {request.DureeJours} jours, jusqu'au {tenant.AbonnementExpireAt:dd/MM/yyyy}" +
            (noteGroupe is null ? "" : $" · {noteGroupe}") +
            (paiement is null ? " · sans paiement"
                : $" · paiement {paiement.Montant.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"))} {(paiement.Devise == "XOF" ? "FCFA" : paiement.Devise)} ({LibelleMode(paiement.Mode)})"));

        if (paiement is not null)
        {
            // Le reçu ne doit jamais faire échouer l'enregistrement du paiement
            try { await EnvoyerRecuPaiementAsync(tenant, paiement); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[EMAIL WARNING] Reçu de paiement : {ex.Message}"); }
        }
    }

    /// <summary>Corrige la formule et la date de fin, sans paiement (erreur de saisie, geste commercial, fin anticipée).</summary>
    public async Task ModifierEcheanceAsync(Guid tenantId, ModifierEcheanceRequest request)
    {
        var tenant = await _db.Tenants.IgnoreQueryFilters().FirstOrDefaultAsync(t => t.Id == tenantId)
            ?? throw new KeyNotFoundException("Entreprise introuvable.");
        if (request.DateFin.Year < 2020 || request.DateFin > DateTime.UtcNow.AddYears(10))
            throw new InvalidOperationException("Date de fin invalide.");

        var avant = $"{tenant.Plan}, jusqu'au {tenant.AbonnementExpireAt:dd/MM/yyyy}";
        var structures = request.AppliquerAuGroupe ? await StructuresDuGroupeAsync(tenant) : new List<Tenant> { tenant };
        foreach (var t in structures)
        {
            t.Plan = request.Plan;
            // Fin de journée : l'accès reste ouvert toute la journée choisie
            t.AbonnementExpireAt = DateTime.SpecifyKind(request.DateFin.Date.AddDays(1).AddSeconds(-1), DateTimeKind.Utc);
            t.UpdatedAt = DateTime.UtcNow;
        }
        await _db.SaveChangesAsync();

        await _journal.NoterAsync("Échéance modifiée", tenant.Nom, tenant.Id,
            $"{avant} → {tenant.Plan}, jusqu'au {tenant.AbonnementExpireAt:dd/MM/yyyy}" +
            (structures.Count > 1 ? $" · groupe de {structures.Count} structures : {string.Join(", ", structures.Select(s => s.Nom))}" : ""));
    }

    /// <summary>Ouvre les fonctions payantes à une entreprise en essai jusqu'à une date, et règle son délai de grâce après l'échéance.</summary>
    public async Task ModifierAccesAbonnementAsync(Guid tenantId, ModifierAccesAbonnementRequest request)
    {
        var tenant = await _db.Tenants.IgnoreQueryFilters().FirstOrDefaultAsync(t => t.Id == tenantId)
            ?? throw new KeyNotFoundException("Entreprise introuvable.");
        if (request.JoursGrace < 0 || request.JoursGrace > AbonnementConstants.JoursGraceMax)
            throw new InvalidOperationException($"Le délai de grâce doit être compris entre 0 et {AbonnementConstants.JoursGraceMax} jours.");
        DateTime? essaiPro = null;
        if (request.EssaiProJusquau is { } d)
        {
            if (d.Date < DateTime.UtcNow.Date || d > DateTime.UtcNow.AddYears(1))
                throw new InvalidOperationException("Date de fin de l'essai des fonctions payantes invalide (aujourd'hui à un an au plus).");
            // Fin de journée : les fonctions restent ouvertes toute la journée choisie
            essaiPro = DateTime.SpecifyKind(d.Date.AddDays(1).AddSeconds(-1), DateTimeKind.Utc);
        }

        var avant = $"essai pro {(tenant.EssaiProJusquau is { } a ? a.ToString("dd/MM/yyyy") : "non")}, grâce {tenant.JoursGrace} j";
        var structures = request.AppliquerAuGroupe ? await StructuresDuGroupeAsync(tenant) : new List<Tenant> { tenant };
        foreach (var t in structures)
        {
            t.EssaiProJusquau = essaiPro;
            t.JoursGrace = request.JoursGrace;
            t.UpdatedAt = DateTime.UtcNow;
        }
        await _db.SaveChangesAsync();

        await _journal.NoterAsync("Accès abonnement modifié", tenant.Nom, tenant.Id,
            $"{avant} → essai pro {(essaiPro is { } e ? e.ToString("dd/MM/yyyy") : "non")}, grâce {request.JoursGrace} j" +
            (structures.Count > 1 ? $" · groupe de {structures.Count} structures" : ""));
    }

    // ===== Paiements d'abonnement =====

    public async Task<List<PaiementAbonnementDto>> ObtenirPaiementsAsync(DateTime? du, DateTime? au, Guid? tenantId)
    {
        var q = _db.PaiementsAbonnement.AsNoTracking();
        if (du.HasValue) q = q.Where(p => p.DatePaiement >= du.Value);
        if (au.HasValue) q = q.Where(p => p.DatePaiement < au.Value);
        if (tenantId.HasValue) q = q.Where(p => p.TenantId == tenantId.Value);

        var lignes = await q.OrderByDescending(p => p.DatePaiement)
            .Select(p => new
            {
                p.Id, p.TenantId, Entreprise = p.Tenant.Nom, p.Montant, p.Devise, p.Mode, p.Reference, p.Note,
                p.Plan, p.DureeJours, p.DatePaiement, p.PeriodeDebut, p.PeriodeFin, p.EnregistrePar
            })
            .ToListAsync();

        return lignes.Select(p => new PaiementAbonnementDto(
            p.Id, p.TenantId, p.Entreprise, p.Montant, p.Devise, LibelleMode(p.Mode), p.Reference, p.Note,
            p.Plan.ToString(), p.DureeJours, p.DatePaiement, p.PeriodeDebut, p.PeriodeFin, p.EnregistrePar)).ToList();
    }

    public async Task<ResumePaiementsDto> ObtenirResumePaiementsAsync()
    {
        var maintenant = DateTime.UtcNow;
        var debutMois = new DateTime(maintenant.Year, maintenant.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var debut12 = debutMois.AddMonths(-11);

        var paiements = await _db.PaiementsAbonnement.AsNoTracking()
            .Where(p => p.DatePaiement >= debut12)
            .Select(p => new { p.DatePaiement, p.Montant })
            .ToListAsync();

        var parMois = Enumerable.Range(0, 12)
            .Select(i => debut12.AddMonths(i))
            .Select(m =>
            {
                var duMois = paiements.Where(p => p.DatePaiement.Year == m.Year && p.DatePaiement.Month == m.Month).ToList();
                return new MontantMensuelDto(m.Year, m.Month, duMois.Sum(p => p.Montant), duMois.Count);
            })
            .ToList();

        var tenants = await _db.Tenants.IgnoreQueryFilters()
            .Where(t => !t.IsDeleted && t.EstActif)
            .Select(t => new { t.Plan, t.AbonnementExpireAt })
            .ToListAsync();

        return new ResumePaiementsDto(
            CeMois: parMois[^1].Montant,
            NbPaiementsCeMois: parMois[^1].NbPaiements,
            MoisPrecedent: parMois[^2].Montant,
            DouzeDerniersMois: parMois.Sum(m => m.Montant),
            ClientsPayants: tenants.Count(t => t.Plan != PlanAbonnement.Trial && t.AbonnementExpireAt > maintenant),
            EssaisEnCours: tenants.Count(t => t.Plan == PlanAbonnement.Trial && t.AbonnementExpireAt > maintenant),
            ExpirentSous30Jours: tenants.Count(t => t.AbonnementExpireAt > maintenant && t.AbonnementExpireAt <= maintenant.AddDays(30)),
            Expires: tenants.Count(t => t.AbonnementExpireAt != null && t.AbonnementExpireAt <= maintenant),
            ParMois: parMois);
    }

    /// <summary>Annule une saisie erronée. L'échéance de l'abonnement n'est pas modifiée.</summary>
    public async Task AnnulerPaiementAsync(Guid paiementId)
    {
        var paiement = await _db.PaiementsAbonnement.FirstOrDefaultAsync(p => p.Id == paiementId)
            ?? throw new KeyNotFoundException("Paiement introuvable.");
        paiement.IsDeleted = true;
        paiement.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        await _journal.NoterAsync("Paiement annulé", await NomTenantAsync(paiement.TenantId), paiement.TenantId,
            $"{paiement.Montant.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"))} {(paiement.Devise == "XOF" ? "FCFA" : paiement.Devise)} du {paiement.DatePaiement:dd/MM/yyyy} ({LibelleMode(paiement.Mode)})");
    }

    public static string LibelleMode(ModePaiementAbonnement mode) => mode switch
    {
        ModePaiementAbonnement.MobileMoney => "Mobile Money",
        ModePaiementAbonnement.Especes => "Espèces",
        ModePaiementAbonnement.Virement => "Virement",
        ModePaiementAbonnement.Carte => "Carte",
        _ => "Autre"
    };

    private async Task EnvoyerRecuPaiementAsync(Tenant tenant, PaiementAbonnement p)
    {
        var destinataires = await _db.Utilisateurs.IgnoreQueryFilters()
            .Where(u => u.TenantId == tenant.Id && !u.IsDeleted && u.EstActif && u.Role == RoleUtilisateur.AdminTenant)
            .Select(u => new { u.Email, u.Prenom })
            .ToListAsync();
        if (destinataires.Count == 0 && !string.IsNullOrWhiteSpace(tenant.Email))
            destinataires.Add(new { tenant.Email, Prenom = "" });

        static string H(string? v) => System.Net.WebUtility.HtmlEncode(v ?? "");
        var montant = p.Montant.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"));
        var devise = p.Devise == "XOF" ? "FCFA" : p.Devise;

        foreach (var d in destinataires.DistinctBy(x => x.Email.ToLowerInvariant()))
        {
            var html = $"""
                <div style="font-family:Segoe UI,Arial,sans-serif;max-width:560px;margin:auto;color:#1f2937">
                  <h2 style="color:#0f766e">Paiement reçu, merci !</h2>
                  <p>Bonjour {H(d.Prenom)},</p>
                  <p>Nous avons bien reçu le paiement de l'abonnement Finama de <b>{H(tenant.Nom)}</b>.</p>
                  <table style="width:100%;border-collapse:collapse;font-size:14px">
                    <tr><td style="padding:6px 0;color:#6b7280;width:170px">Montant</td><td><b>{montant} {H(devise)}</b></td></tr>
                    <tr><td style="padding:6px 0;color:#6b7280">Mode de paiement</td><td>{H(LibelleMode(p.Mode))}</td></tr>
                    {(p.Reference is null ? "" : $"<tr><td style=\"padding:6px 0;color:#6b7280\">Référence</td><td>{H(p.Reference)}</td></tr>")}
                    <tr><td style="padding:6px 0;color:#6b7280">Formule</td><td>{H(p.Plan.ToString())}</td></tr>
                    <tr><td style="padding:6px 0;color:#6b7280">Abonnement valable jusqu'au</td><td><b>{p.PeriodeFin:dd/MM/yyyy}</b></td></tr>
                  </table>
                  <p style="margin-top:20px">Merci pour votre confiance,<br>L'équipe Finama</p>
                </div>
                """;
            await _emailService.SendEmailAsync(d.Email, $"Reçu de paiement Finama – {tenant.Nom}", html);
        }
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
        await _journal.NoterAsync(actif ? "Utilisateur activé" : "Utilisateur désactivé", user.Email, user.TenantId, await NomTenantAsync(user.TenantId));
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
        await _journal.NoterAsync("Mot de passe réinitialisé", user.Email, user.TenantId, await NomTenantAsync(user.TenantId));

        try
        {
            await _emailService.SendEmailAsync(
                user.Email,
                "Réinitialisation de votre mot de passe Finama",
                $"<p>Bonjour {System.Net.WebUtility.HtmlEncode(user.Prenom)},</p><p>Votre mot de passe a été réinitialisé.</p><p>Mot de passe temporaire : <b>{motDePasseTemp}</b></p><p>Vous devrez le modifier à votre prochaine connexion.</p>");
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
        await _journal.NoterAsync("Utilisateur supprimé", user.Email, user.TenantId, await NomTenantAsync(user.TenantId));
    }

    private async Task<Utilisateur> ObtenirUtilisateurModifiableAsync(Guid utilisateurId)
    {
        var user = await _db.Utilisateurs.IgnoreQueryFilters()
            .FirstOrDefaultAsync(u => u.Id == utilisateurId && !u.IsDeleted)
            ?? throw new KeyNotFoundException("Utilisateur introuvable.");

        if (RolesPlateforme.Est(user.Role))
            throw new InvalidOperationException("Un compte de l'équipe Finama se gère dans « Équipe Finama ».");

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
        {
            await _db.SaveChangesAsync();
            await _journal.NoterAsync("Comptabilité initialisée", await NomTenantAsync(tenantId), tenantId);
        }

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

    // ===== Message à tous les clients =====

    private const int MaxDestinatairesMessage = 1000;

    /// <summary>Administrateurs actifs des entreprises actives de la cible (un e-mail par personne).</summary>
    private async Task<List<(string Email, string Prenom, string Entreprise)>> DestinatairesAsync(string cible)
    {
        var maintenant = DateTime.UtcNow;
        var tenants = _db.Tenants.IgnoreQueryFilters().Where(t => !t.IsDeleted && t.EstActif);
        tenants = (cible ?? "tous").ToLowerInvariant() switch
        {
            "tous" => tenants,
            "essai" => tenants.Where(t => t.Plan == PlanAbonnement.Trial && (t.AbonnementExpireAt == null || t.AbonnementExpireAt > maintenant)),
            "payants" => tenants.Where(t => t.Plan != PlanAbonnement.Trial && (t.AbonnementExpireAt == null || t.AbonnementExpireAt > maintenant)),
            "expires" => tenants.Where(t => t.AbonnementExpireAt != null && t.AbonnementExpireAt <= maintenant),
            _ => throw new InvalidOperationException("Cible inconnue : choisissez tous, essai, payants ou expires.")
        };

        var lignes = await (from u in _db.Utilisateurs.IgnoreQueryFilters()
                            join t in tenants on u.TenantId equals t.Id
                            where !u.IsDeleted && u.EstActif && u.Role == RoleUtilisateur.AdminTenant
                            orderby t.Nom
                            select new { u.Email, u.Prenom, Entreprise = t.Nom })
                           .ToListAsync();

        return lignes
            .DistinctBy(l => l.Email.Trim().ToLowerInvariant())
            .Select(l => (l.Email.Trim(), l.Prenom, l.Entreprise))
            .ToList();
    }

    public async Task<DestinatairesMessageDto> CompterDestinatairesAsync(string cible)
    {
        var d = await DestinatairesAsync(cible);
        return new DestinatairesMessageDto(d.Select(x => x.Entreprise).Distinct().Count(), d.Count);
    }

    public async Task<ResultatMessageDto> EnvoyerMessageClientsAsync(MessageClientsRequest request)
    {
        var sujet = (request.Sujet ?? "").Trim();
        var message = (request.Message ?? "").Trim();
        if (sujet.Length is < 3 or > 150)
            throw new InvalidOperationException("Le sujet doit faire entre 3 et 150 caractères.");
        if (message.Length is < 10 or > 5000)
            throw new InvalidOperationException("Le message doit faire entre 10 et 5 000 caractères.");

        List<(string Email, string Prenom, string Entreprise)> destinataires;
        if (request.TestSeulement)
        {
            var (_, nom, email) = _journal.Auteur();
            if (string.IsNullOrWhiteSpace(email))
                throw new InvalidOperationException("Votre adresse e-mail est introuvable : impossible d'envoyer le test.");
            destinataires = [(email, (nom ?? "").Split(' ')[0], "Finama (test)")];
        }
        else
        {
            destinataires = await DestinatairesAsync(request.Cible);
            if (destinataires.Count == 0)
                throw new InvalidOperationException("Aucun client ne correspond à cette cible.");
            if (destinataires.Count > MaxDestinatairesMessage)
                throw new InvalidOperationException($"Trop de destinataires ({destinataires.Count}) : {MaxDestinatairesMessage} au maximum par envoi.");
        }

        var echecs = new List<string>();
        var envoyes = 0;
        foreach (var d in destinataires)
        {
            try
            {
                await _emailService.SendEmailAsync(d.Email, (request.TestSeulement ? "[TEST] " : "") + sujet,
                    MailMessageClients(d.Prenom, message));
                envoyes++;
            }
            catch (Exception ex)
            {
                echecs.Add(d.Email);
                System.Diagnostics.Debug.WriteLine($"[EMAIL WARNING] Message clients → {d.Email} : {ex.Message}");
            }
            // Le fournisseur d'e-mails limite le débit (2 envois par seconde)
            if (destinataires.Count > 1) await Task.Delay(600);
        }

        if (!request.TestSeulement)
            await _journal.NoterAsync("Message envoyé aux clients", sujet, null,
                $"Cible : {request.Cible} · {envoyes} envoyé(s)" + (echecs.Count > 0 ? $", {echecs.Count} échec(s) : {string.Join(", ", echecs)}" : ""));

        return new ResultatMessageDto(envoyes, echecs.Count, echecs);
    }

    private static string MailMessageClients(string prenom, string message)
    {
        static string H(string? v) => System.Net.WebUtility.HtmlEncode(v ?? "");
        var corps = string.Join("", message.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(p => $"<p>{H(p.Trim()).Replace("\n", "<br>")}</p>"));
        var salutation = string.IsNullOrWhiteSpace(prenom) ? "Bonjour," : $"Bonjour {H(prenom)},";
        return $"""
            <div style="font-family:Segoe UI,Arial,sans-serif;max-width:560px;margin:auto;color:#1f2937;line-height:1.5">
              <p>{salutation}</p>
              {corps}
              <p>L'équipe Finama</p>
            </div>
            """;
    }

    private async Task<string?> NomTenantAsync(Guid? tenantId)
        => tenantId is null ? null
            : await _db.Tenants.IgnoreQueryFilters().Where(t => t.Id == tenantId).Select(t => t.Nom).FirstOrDefaultAsync();

    private static string GenererSlug(string nom)
    {
        var slug = nom.ToLower()
            .Replace("é", "e").Replace("è", "e").Replace("ê", "e")
            .Replace("à", "a").Replace("â", "a").Replace("ç", "c")
            .Replace("ô", "o").Replace("ù", "u").Replace("î", "i");
        return Regex.Replace(slug, @"[^a-z0-9]+", "-").Trim('-');
    }
}