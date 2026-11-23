using Finama.Commerce.Core.Domain;
using Finama.Commerce.Infrastructure.Persistence;
using Finama.Core.DTOs;
using Finama.Core.Entities;
using Finama.Infrastructure.Data;
using Finama.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Services;

/// <summary>
/// Suivi de l'activité des entreprises clientes (espace SuperAdmin) : dernière connexion, ventes
/// et écritures des 30 derniers jours, et relance par e-mail de celles qui n'utilisent plus Finama.
/// Placé dans l'API car il lit les deux contextes (comptabilité et commerce).
/// </summary>
public interface IActiviteClientsService
{
    Task<List<ActiviteClientDto>> ObtenirActiviteAsync(CancellationToken ct = default);
    Task RelancerInactifAsync(Guid tenantId, CancellationToken ct = default);
    Task<TableauDeBordSaasDto> ObtenirTableauDeBordAsync(CancellationToken ct = default);
}

public class ActiviteClientsService : IActiviteClientsService
{
    public const int SeuilSurveillanceJours = 7;
    public const int SeuilInactiviteJours = 14;
    private const string PrefixeRelance = "relance-inactif:";
    private static readonly TimeSpan DelaiEntreRelances = TimeSpan.FromHours(24);

    private readonly AppDbContext _db;
    private readonly CommerceDbContext _commerce;
    private readonly IEmailService _email;
    private readonly IConfiguration _config;
    private readonly IJournalAdminService _journal;

    public ActiviteClientsService(AppDbContext db, CommerceDbContext commerce, IEmailService email, IConfiguration config, IJournalAdminService journal)
    {
        _journal = journal;
        _db = db;
        _commerce = commerce;
        _email = email;
        _config = config;
    }

    public async Task<List<ActiviteClientDto>> ObtenirActiviteAsync(CancellationToken ct = default)
    {
        var maintenant = DateTime.UtcNow;
        var il30j = maintenant.AddDays(-30);

        var tenants = await _db.Tenants.IgnoreQueryFilters()
            .Where(t => !t.IsDeleted && t.EstActif)
            .Select(t => new
            {
                t.Id, t.Nom, t.Email, t.Telephone, t.Plan, t.AbonnementExpireAt, t.DateCreation,
                Admin = _db.Utilisateurs.IgnoreQueryFilters()
                    .Where(u => u.TenantId == t.Id && !u.IsDeleted && u.Role == RoleUtilisateur.AdminTenant)
                    .OrderBy(u => u.CreatedAt)
                    .Select(u => new { u.Prenom, u.Nom, u.Email })
                    .FirstOrDefault(),
                DerniereConnexion = _db.Utilisateurs.IgnoreQueryFilters()
                    .Where(u => u.TenantId == t.Id && !u.IsDeleted)
                    .Max(u => u.DerniereConnexionAt)
            })
            .ToListAsync(ct);
        if (tenants.Count == 0) return new();

        // Ventes (base commerce) : dernière vente et volume sur 30 jours
        var ventes = await _commerce.Ventes.IgnoreQueryFilters()
            .Where(v => !v.IsDeleted && v.Statut == StatutVente.Validee && v.TenantId != null)
            .GroupBy(v => v.TenantId!.Value)
            .Select(g => new
            {
                TenantId = g.Key,
                Derniere = g.Max(v => v.CreatedAt),
                Nb30 = g.Count(v => v.CreatedAt >= il30j),
                Ca30 = g.Where(v => v.CreatedAt >= il30j).Sum(v => (decimal?)v.TotalTTC) ?? 0
            })
            .ToDictionaryAsync(x => x.TenantId, ct);

        // Écritures comptables : date de saisie (CreatedAt), pas la date comptable qui peut être antérieure
        var ecritures = await _db.Set<EcritureComptable>().IgnoreQueryFilters()
            .Where(e => !e.IsDeleted && e.TenantId != null)
            .GroupBy(e => e.TenantId!.Value)
            .Select(g => new { TenantId = g.Key, Derniere = g.Max(e => e.CreatedAt), Nb30 = g.Count(e => e.CreatedAt >= il30j) })
            .ToDictionaryAsync(x => x.TenantId, ct);

        var relances = await _db.NotificationsEnvoyees.IgnoreQueryFilters()
            .Where(n => n.TenantId == null && n.Cle.StartsWith(PrefixeRelance))
            .Select(n => new { n.Cle, n.DateEnvoi })
            .ToListAsync(ct);

        return tenants.Select(t =>
        {
            ventes.TryGetValue(t.Id, out var v);
            ecritures.TryGetValue(t.Id, out var e);
            var derniereActivite = new[] { t.DerniereConnexion, v?.Derniere, e?.Derniere }.Max();
            int? jours = derniereActivite is null ? null : (int)(maintenant - derniereActivite.Value).TotalDays;

            var statut = t.DerniereConnexion is null ? "JamaisConnecte"
                : jours <= SeuilSurveillanceJours ? "Actif"
                : jours <= SeuilInactiviteJours ? "ASurveiller"
                : "Inactif";

            var prefixe = $"{PrefixeRelance}{t.Id}:";
            var siennes = relances.Where(r => r.Cle.StartsWith(prefixe)).ToList();

            return new ActiviteClientDto(
                t.Id, t.Nom,
                t.Admin is null ? "" : $"{t.Admin.Prenom} {t.Admin.Nom}".Trim(),
                t.Admin?.Email ?? t.Email, t.Telephone,
                t.Plan.ToString(), t.AbonnementExpireAt, t.DateCreation,
                t.DerniereConnexion, derniereActivite, jours,
                v?.Nb30 ?? 0, v?.Ca30 ?? 0, e?.Nb30 ?? 0,
                statut, siennes.Count, siennes.Count == 0 ? null : siennes.Max(r => r.DateEnvoi));
        })
        .OrderByDescending(a => a.JoursSansActivite ?? -1)
        .ToList();
    }

    public async Task RelancerInactifAsync(Guid tenantId, CancellationToken ct = default)
    {
        var tenant = await _db.Tenants.IgnoreQueryFilters().FirstOrDefaultAsync(t => t.Id == tenantId && !t.IsDeleted, ct)
            ?? throw new KeyNotFoundException("Entreprise introuvable.");

        var admins = await _db.Utilisateurs.IgnoreQueryFilters()
            .Where(u => u.TenantId == tenantId && !u.IsDeleted && u.EstActif && u.Role == RoleUtilisateur.AdminTenant)
            .Select(u => new { u.Email, u.Prenom, u.DerniereConnexionAt })
            .ToListAsync(ct);
        if (admins.Count == 0)
            throw new InvalidOperationException("Cette entreprise n'a aucun administrateur actif à relancer.");
        if (admins.All(a => a.DerniereConnexionAt is null))
            throw new InvalidOperationException(
                "Ce client ne s'est jamais connecté : utilisez la relance « À relancer » des demandes d'accès, qui renvoie ses identifiants.");

        var prefixe = $"{PrefixeRelance}{tenantId}:";
        var derniere = await _db.NotificationsEnvoyees.IgnoreQueryFilters()
            .Where(n => n.TenantId == null && n.Cle.StartsWith(prefixe))
            .OrderByDescending(n => n.DateEnvoi)
            .Select(n => (DateTime?)n.DateEnvoi)
            .FirstOrDefaultAsync(ct);
        if (derniere is not null && DateTime.UtcNow - derniere.Value < DelaiEntreRelances)
            throw new InvalidOperationException($"{tenant.Nom} a déjà été relancé il y a moins de 24 h.");

        var urlConnexion = $"{(_config["App:UrlWeb"] ?? "https://app.finamaweb.com").TrimEnd('/')}/connexion";
        var envoye = 0;
        foreach (var a in admins.DistinctBy(x => x.Email.ToLowerInvariant()))
        {
            await _email.SendEmailAsync(a.Email, $"{a.Prenom}, Finama vous attend",
                MailInactif(a.Prenom, tenant.Nom, urlConnexion));
            envoye++;
        }

        _db.NotificationsEnvoyees.Add(new NotificationEnvoyee
        {
            TenantId = null,
            Cle = $"{prefixe}{DateTime.UtcNow:yyyyMMddHHmmss}",
            DateEnvoi = DateTime.UtcNow
        });
        await _db.SaveChangesAsync(ct);
        await _journal.NoterAsync("Client inactif relancé", tenant.Nom, tenant.Id, $"{envoye} e-mail(s) envoyé(s)");
    }

    public async Task<TableauDeBordSaasDto> ObtenirTableauDeBordAsync(CancellationToken ct = default)
    {
        var maintenant = DateTime.UtcNow;

        // ── Inscriptions des 12 dernières semaines (semaines commençant le lundi) ──
        var lundi = maintenant.Date.AddDays(-(((int)maintenant.DayOfWeek + 6) % 7));
        var debut = lundi.AddDays(-7 * 11);
        var datesDemandes = await _db.DemandesAcces.IgnoreQueryFilters()
            .Where(d => d.DateDemande >= debut).Select(d => d.DateDemande).ToListAsync(ct);
        var datesEntreprises = await _db.Tenants.IgnoreQueryFilters()
            .Where(t => !t.IsDeleted && t.DateCreation >= debut).Select(t => t.DateCreation).ToListAsync(ct);
        var semaines = Enumerable.Range(0, 12).Select(i =>
        {
            var d = debut.AddDays(7 * i);
            var f = d.AddDays(7);
            return new InscriptionsSemaineDto(d,
                datesDemandes.Count(x => x >= d && x < f),
                datesEntreprises.Count(x => x >= d && x < f));
        }).ToList();

        // ── Parc d'entreprises ──
        var tenants = await _db.Tenants.IgnoreQueryFilters()
            .Where(t => !t.IsDeleted)
            .Select(t => new { t.Id, t.Nom, t.Email, t.Telephone, t.Plan, t.AbonnementExpireAt, t.EstActif, t.DateCreation })
            .ToListAsync(ct);
        var actives = tenants.Where(t => t.EstActif).ToList();
        bool Valide(DateTime? fin) => fin is null || fin > maintenant;

        // ── Conversion : essais terminés (inscrits depuis plus de 30 j) ayant payé au moins une fois ──
        var payeurs = (await _db.PaiementsAbonnement.AsNoTracking().Select(p => p.TenantId).Distinct().ToListAsync(ct)).ToHashSet();
        var essaisTermines = tenants.Where(t => t.DateCreation <= maintenant.AddDays(-AbonnementConstants.DureeEssaiJours)).ToList();

        // ── Argent ──
        var debutMois = new DateTime(maintenant.Year, maintenant.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var paiements = await _db.PaiementsAbonnement.AsNoTracking()
            .Where(p => p.DatePaiement >= debutMois.AddMonths(-1) || p.PeriodeFin > maintenant)
            .Select(p => new { p.DatePaiement, p.Montant, p.DureeJours, p.PeriodeDebut, p.PeriodeFin })
            .ToListAsync(ct);
        // Revenu mensuel estimé : chaque paiement en cours, ramené à 30 jours
        var revenuMensuel = paiements
            .Where(p => p.PeriodeDebut <= maintenant && p.PeriodeFin > maintenant && p.DureeJours > 0)
            .Sum(p => p.Montant / p.DureeJours * 30);

        // ── Activité ──
        var activite = await ObtenirActiviteAsync(ct);

        // ── Contacts pour les échéances ──
        var echeancesTenants = actives
            .Where(t => t.AbonnementExpireAt > maintenant && t.AbonnementExpireAt <= maintenant.AddDays(30))
            .OrderBy(t => t.AbonnementExpireAt).ToList();
        var contacts = activite.ToDictionary(a => a.TenantId);
        var echeances = echeancesTenants.Select(t =>
        {
            contacts.TryGetValue(t.Id, out var c);
            return new EcheanceDto(t.Id, t.Nom, t.Plan.ToString(), t.AbonnementExpireAt!.Value, c?.Email ?? t.Email, c?.Telephone ?? t.Telephone);
        }).ToList();

        return new TableauDeBordSaasDto(
            DemandesEnAttente: await _db.DemandesAcces.IgnoreQueryFilters().CountAsync(d => d.Statut == StatutDemandeAcces.EnAttente, ct),
            Entreprises: tenants.Count,
            EnEssai: actives.Count(t => t.Plan == PlanAbonnement.Trial && Valide(t.AbonnementExpireAt)),
            Payants: actives.Count(t => t.Plan != PlanAbonnement.Trial && Valide(t.AbonnementExpireAt)),
            Expires: actives.Count(t => !Valide(t.AbonnementExpireAt)),
            Suspendues: tenants.Count(t => !t.EstActif),
            EssaisTermines: essaisTermines.Count,
            EssaisConvertis: essaisTermines.Count(t => payeurs.Contains(t.Id)),
            EncaisseMois: paiements.Where(p => p.DatePaiement >= debutMois).Sum(p => p.Montant),
            EncaisseMoisPrecedent: paiements.Where(p => p.DatePaiement >= debutMois.AddMonths(-1) && p.DatePaiement < debutMois).Sum(p => p.Montant),
            RevenuMensuelEstime: Math.Round(revenuMensuel, 0),
            Actifs7Jours: activite.Count(a => a.Statut == "Actif"),
            ASurveiller: activite.Count(a => a.Statut == "ASurveiller"),
            Inactifs: activite.Count(a => a.Statut == "Inactif"),
            JamaisConnectes: activite.Count(a => a.Statut == "JamaisConnecte"),
            InscriptionsParSemaine: semaines,
            Echeances30Jours: echeances);
    }

    private string MailInactif(string prenom, string entreprise, string urlConnexion)
    {
        static string H(string? v) => System.Net.WebUtility.HtmlEncode(v ?? "");
        var whatsapp = _config["Support:WhatsApp"];
        var chiffres = new string((whatsapp ?? "").Where(char.IsDigit).ToArray());
        var aide = chiffres.Length >= 8
            ? $"""<p>Un souci, une question, besoin d'une démonstration ? <a href="https://wa.me/{chiffres}">Écrivez-nous sur WhatsApp ({H(whatsapp)})</a> : on vous aide gratuitement.</p>"""
            : "<p>Un souci, une question, besoin d'une démonstration ? Contactez l'équipe Finama : on vous aide gratuitement.</p>";

        return $"""
            <div style="font-family:Segoe UI,Arial,sans-serif;max-width:560px;margin:auto;color:#1f2937">
              <h2 style="color:#0f766e">On ne vous voit plus sur Finama</h2>
              <p>Bonjour {H(prenom)},</p>
              <p>Cela fait quelque temps que <b>{H(entreprise)}</b> n'a pas utilisé Finama. Vos données vous attendent, intactes.</p>
              <p>En quelques minutes par jour, Finama vous aide à :</p>
              <ul>
                <li>encaisser vite, même sans connexion Internet ;</li>
                <li>savoir à tout moment ce qu'il reste en stock ;</li>
                <li>connaître votre bénéfice du jour, le soir en un coup d'œil.</li>
              </ul>
              <p style="margin:24px 0">
                <a href="{H(urlConnexion)}" style="background:#0f766e;color:#ffffff;padding:12px 20px;border-radius:8px;text-decoration:none;font-weight:600">Revenir sur Finama</a>
              </p>
              {aide}
              <p>À très vite,<br>L'équipe Finama</p>
            </div>
            """;
    }
}
