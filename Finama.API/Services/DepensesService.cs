using System.Globalization;
using Finama.Commerce.Application.Common;
using Finama.Commerce.Core.Domain;
using Finama.Core.DTOs;
using Finama.Core.Entities;
using Finama.Core.Securite;
using Finama.Infrastructure.Data;
using Finama.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Services;

/// <summary>Utilisateur qui agit : identité et permissions résolues par le contrôleur.</summary>
public sealed record ActeurDepense(Guid Id, string Nom, IReadOnlySet<string> Droits)
{
    public bool PeutDemander => Droits.Contains(Perm.DepensesDemander);
    public bool PeutValider => Droits.Contains(Perm.DepensesValider);
    public bool PeutPayer => Droits.Contains(Perm.DepensesPayer);
    public bool VoitTout => PeutValider || PeutPayer;
    /// <summary>Régler le seuil, les budgets et les dépenses récurrentes : la direction (ou les paramètres de l'entreprise).</summary>
    public bool PeutRegler => PeutValider || Droits.Contains(Perm.AdminParametres);

    /// <summary>L'application elle-même (dépenses récurrentes créées automatiquement).</summary>
    public static readonly ActeurDepense Systeme = new(Guid.Empty, "Finama", new HashSet<string>());
}

public interface IDepensesService
{
    Task<RegistreDepensesDto> RegistreAsync(ActeurDepense a, DateTime? du, DateTime? au, CancellationToken ct = default);
    Task<DepenseDetailDto> DetailAsync(ActeurDepense a, Guid id, CancellationToken ct = default);
    Task<DepenseDetailDto> CreerAsync(ActeurDepense a, SaveDepenseRequest r, CancellationToken ct = default);
    Task<DepenseDetailDto> ModifierAsync(ActeurDepense a, Guid id, SaveDepenseRequest r, CancellationToken ct = default);
    Task<DepenseDetailDto> DeciderAsync(ActeurDepense a, Guid id, DecisionDepenseRequest r, CancellationToken ct = default);
    Task<DepenseDetailDto> PayerAsync(ActeurDepense a, Guid id, PaiementDepenseRequest r, CancellationToken ct = default);
    Task<DepenseDetailDto> SupprimerPaiementAsync(ActeurDepense a, Guid id, Guid paiementId, CancellationToken ct = default);
    Task<DepenseDetailDto> AnnulerAsync(ActeurDepense a, Guid id, AnnulerDepenseRequest r, CancellationToken ct = default);
    Task<DepenseDetailDto> AjouterPieceAsync(ActeurDepense a, Guid id, TypePieceDepense type, string nom, string mime, byte[] contenu, CancellationToken ct = default);
    Task<DepenseDetailDto> SupprimerPieceAsync(ActeurDepense a, Guid id, Guid pieceId, CancellationToken ct = default);
    Task<PieceDepense> PieceAsync(ActeurDepense a, Guid id, Guid pieceId, CancellationToken ct = default);
    Task<ParametresDepensesDto> ParametresAsync(ActeurDepense a, CancellationToken ct = default);
    Task<ParametresDepensesDto> EnregistrerParametresAsync(ActeurDepense a, ParametresDepensesDto r, CancellationToken ct = default);

    Task<List<CaisseOuverteDto>> CaissesOuvertesAsync(ActeurDepense a, CancellationToken ct = default);

    Task<BudgetsDepensesDto> BudgetsAsync(ActeurDepense a, int? annee, int? mois, CancellationToken ct = default);
    Task<BudgetsDepensesDto> EnregistrerCategoriesAsync(ActeurDepense a, List<SaveCategorieDepenseRequest> r, CancellationToken ct = default);

    Task<List<DepenseRecurrenteDto>> RecurrentesAsync(ActeurDepense a, CancellationToken ct = default);
    Task<DepenseRecurrenteDto> CreerRecurrenteAsync(ActeurDepense a, SaveDepenseRecurrenteRequest r, CancellationToken ct = default);
    Task<DepenseRecurrenteDto> ModifierRecurrenteAsync(ActeurDepense a, Guid id, SaveDepenseRecurrenteRequest r, CancellationToken ct = default);
    Task SupprimerRecurrenteAsync(ActeurDepense a, Guid id, CancellationToken ct = default);
    Task<DepenseDetailDto> GenererRecurrenteAsync(ActeurDepense a, Guid id, CancellationToken ct = default);
    Task<int> GenererEcheancesAsync(Guid tenantId, CancellationToken ct = default);
}

/// <summary>
/// Demandes de dépense : bon numéroté, accord de la direction, paiements (acomptes), justificatifs, historique.
/// Chaque étape notifie sur téléphone la personne qui doit agir ensuite.
/// Liens : espèces sorties d'une caisse ouverte (Commerce), écriture comptable de chaque paiement (liaison comptable),
/// budget mensuel par catégorie, dépenses récurrentes créées automatiquement avant l'échéance.
/// </summary>
public class DepensesService : IDepensesService
{
    public const int TaillePieceMax = 5 * 1024 * 1024;
    public const int PiecesMax = 15;
    private const string SourceSortie = "DEPENSE";
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

    public static readonly string[] CategoriesParDefaut =
        ["Achats de marchandises", "Emballages", "Transport", "Carburant", "Loyer", "Électricité & eau", "Internet & téléphone",
         "Salaires & primes", "Marketing & publicité", "Entretien & réparations", "Fournitures de bureau", "Impôts & taxes", "Frais bancaires", "Autre"];

    /// <summary>Compte de charge SYSCOHADA proposé pour chaque catégorie (modifiable par catégorie dans les budgets).</summary>
    private static readonly Dictionary<string, string> ComptesParDefaut = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Achats de marchandises"] = "601100",
        ["Emballages"] = "608100",
        ["Transport"] = "618100",
        ["Carburant"] = "605300",
        ["Loyer"] = "622200",
        ["Électricité & eau"] = "605200",
        ["Internet & téléphone"] = "628100",
        ["Salaires & primes"] = "661100",
        ["Marketing & publicité"] = "627100",
        ["Entretien & réparations"] = "624100",
        ["Fournitures de bureau"] = "605500",
        ["Impôts & taxes"] = "641000",
        ["Frais bancaires"] = "631100",
    };

    public static string CompteParDefaut(string? categorie)
        => categorie is not null && ComptesParDefaut.TryGetValue(categorie.Trim(), out var c) ? c : "638100";   // 638 : autres charges externes

    private readonly AppDbContext _db;
    private readonly ICommerceDbContext _commerce;
    private readonly ILiaisonComptableService _liaison;
    private readonly ITenantContext _tenant;
    private readonly IPushService _push;
    private readonly IPermissionsService _permissions;
    private readonly ILogger<DepensesService> _log;
    private Guid? _tenantForce;   // traitement de fond (dépenses récurrentes) : pas d'utilisateur connecté

    public DepensesService(AppDbContext db, ICommerceDbContext commerce, ILiaisonComptableService liaison, ITenantContext tenant,
        IPushService push, IPermissionsService permissions, ILogger<DepensesService> log)
    {
        _db = db;
        _commerce = commerce;
        _liaison = liaison;
        _tenant = tenant;
        _push = push;
        _permissions = permissions;
        _log = log;
    }

    private Guid TenantId => _tenantForce ?? _tenant.TenantId ?? throw new UnauthorizedAccessException("Entreprise non identifiée.");

    /// <summary>Dépenses de l'entreprise, sans dépendre du filtre lié à l'utilisateur connecté (utilisable en tâche de fond).</summary>
    private IQueryable<Depense> DepensesEntreprise
    {
        get
        {
            var tenantId = TenantId;
            return _db.Depenses.IgnoreQueryFilters().Where(x => x.TenantId == tenantId && !x.IsDeleted);
        }
    }

    // ═══════════════════════════ LECTURE ═══════════════════════════

    public async Task<RegistreDepensesDto> RegistreAsync(ActeurDepense a, DateTime? du, DateTime? au, CancellationToken ct = default)
    {
        Exiger(a.PeutDemander || a.VoitTout, "Votre profil ne permet pas de voir les dépenses.");

        var requete = Visibles(a);
        // Période sur la date de demande ; les demandes encore ouvertes restent toujours visibles
        if (du is { } d) requete = requete.Where(x => x.DateDemande >= d.Date || Ouverts.Contains(x.Statut));
        if (au is { } f) requete = requete.Where(x => x.DateDemande < f.Date.AddDays(1));

        var depenses = await requete.AsNoTracking()
            .OrderByDescending(x => x.DateDemande)
            .Take(2000)
            .Select(x => new
            {
                x.Id, x.Numero, x.Objet, x.Categorie, x.Beneficiaire, x.MontantEstime, x.MontantAutorise, x.MontantPaye,
                x.DateBesoin, x.Statut, x.DemandeurNom, x.DateDemande, x.RecurrenteId,
                NbPieces = x.Pieces.Count(p => !p.IsDeleted),
                AJustificatif = x.Pieces.Any(p => !p.IsDeleted && (p.Type == TypePieceDepense.Facture || p.Type == TypePieceDepense.Recu))
            })
            .ToListAsync(ct);

        var lignes = depenses.Select(x => Resume(x.Id, x.Numero, x.Objet, x.Categorie, x.Beneficiaire, x.MontantEstime, x.MontantAutorise,
            x.MontantPaye, x.DateBesoin, x.Statut, x.DemandeurNom, x.DateDemande, x.NbPieces, x.AJustificatif, x.RecurrenteId != null)).ToList();

        var debutMois = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);
        var visibles = Visibles(a);
        var payeCeMois = await _db.PaiementsDepense.AsNoTracking()
            .Where(p => p.DatePaiement >= debutMois && visibles.Any(x => x.Id == p.DepenseId))
            .SumAsync(p => (decimal?)p.Montant, ct) ?? 0;

        var budgets = (await CalculerBudgetsAsync(debutMois, ct)).Where(b => b.BudgetMensuel is not null).ToList();
        var liaison = await _liaison.ParametresAsync(TenantId, ct);

        return new RegistreDepensesDto(lignes,
            lignes.Count(l => l.Statut == (int)StatutDepense.AValider), lignes.Where(l => l.Statut == (int)StatutDepense.AValider).Sum(l => l.MontantEstime),
            lignes.Count(l => l.Statut is (int)StatutDepense.APayer or (int)StatutDepense.PartiellementPayee),
            lignes.Where(l => l.Statut is (int)StatutDepense.APayer or (int)StatutDepense.PartiellementPayee).Sum(l => l.Solde),
            payeCeMois, lignes.Count(l => l.JustificatifManquant), a.VoitTout,
            await CategoriesAsync(ct),
            await SeuilAsync(ct), a.PeutRegler,
            budgets, a.PeutPayer && await CommerceActifAsync(ct), liaison.LiaisonActive);
    }

    public async Task<DepenseDetailDto> DetailAsync(ActeurDepense a, Guid id, CancellationToken ct = default)
        => await DetailCompletAsync(a, await ChargerAsync(a, id, ct), ct);

    // ═══════════════════════════ DEMANDE ═══════════════════════════

    public async Task<DepenseDetailDto> CreerAsync(ActeurDepense a, SaveDepenseRequest r, CancellationToken ct = default)
    {
        Exiger(a.PeutDemander, "Votre profil ne permet pas de demander une dépense.");
        Valider(r);

        var d = new Depense
        {
            TenantId = TenantId,
            DemandeurId = a.Id,
            DemandeurNom = a.Nom,
            DateDemande = DateTime.UtcNow,
            Statut = StatutDepense.AValider
        };
        Appliquer(d, r);
        Noter(d, a, "Demande créée", $"{r.MontantEstime:N0}");
        var automatique = ValiderSousSeuil(d, await SeuilAsync(ct));

        await AjouterNumeroteeAsync(d, ct);
        await NotifierApresDemandeAsync(a, d, automatique, "demandée", ct);
        return await DetailCompletAsync(a, await ChargerAsync(a, d.Id, ct), ct);
    }

    public async Task<DepenseDetailDto> ModifierAsync(ActeurDepense a, Guid id, SaveDepenseRequest r, CancellationToken ct = default)
    {
        var d = await ChargerAsync(a, id, ct, suivi: true);
        Exiger(PeutModifier(a, d), "Cette demande ne peut plus être modifiée.");
        Valider(r);
        if (r.MontantEstime < d.MontantPaye)
            throw new InvalidOperationException($"Le montant ne peut pas être inférieur à ce qui est déjà payé ({d.MontantPaye:N0}).");

        var avant = d.Statut;
        Appliquer(d, r);
        // Toute modification repart chez la direction (y compris un complément après validation)
        d.Statut = StatutDepense.AValider;
        Noter(d, a, avant is StatutDepense.APayer or StatutDepense.PartiellementPayee ? "Modifiée après validation : nouvel accord demandé" : "Demande modifiée et renvoyée",
            $"{r.MontantEstime:N0}");
        var automatique = ValiderSousSeuil(d, await SeuilAsync(ct));
        await _db.SaveChangesAsync(ct);

        await NotifierApresDemandeAsync(a, d, automatique, "modifiée", ct);
        return await DetailCompletAsync(a, d, ct);
    }

    /// <summary>Numéro BD-AAAA-001 par entreprise et par année ; nouvel essai si deux demandes arrivent en même temps.</summary>
    private async Task AjouterNumeroteeAsync(Depense d, CancellationToken ct)
    {
        for (var essai = 0; ; essai++)
        {
            d.Numero = await ProchainNumeroAsync(ct);
            if (essai == 0) _db.Depenses.Add(d);
            try { await _db.SaveChangesAsync(ct); break; }
            catch (DbUpdateException) when (essai < 3) { }
        }
    }

    // ═══════════════════════════ SEUIL DE VALIDATION ═══════════════════════════

    public async Task<ParametresDepensesDto> ParametresAsync(ActeurDepense a, CancellationToken ct = default)
    {
        Exiger(a.PeutDemander || a.VoitTout, "Votre profil ne permet pas de voir les dépenses.");
        return new ParametresDepensesDto(await SeuilAsync(ct));
    }

    public async Task<ParametresDepensesDto> EnregistrerParametresAsync(ActeurDepense a, ParametresDepensesDto r, CancellationToken ct = default)
    {
        Exiger(a.PeutRegler, "Seule la direction peut régler le seuil de validation.");
        if (r.SeuilValidation < 0) throw new InvalidOperationException("Le seuil ne peut pas être négatif.");
        if (r.SeuilValidation > 1_000_000_000_000m) throw new InvalidOperationException("Seuil trop élevé.");

        var p = await _db.ParametresDepenses.FirstOrDefaultAsync(ct);
        if (p is null)
        {
            p = new ParametresDepenses { TenantId = TenantId };
            _db.ParametresDepenses.Add(p);
        }
        p.SeuilValidation = Math.Round(r.SeuilValidation, 2);
        await _db.SaveChangesAsync(ct);
        _log.LogInformation("Seuil de validation des dépenses : {Seuil} (par {Nom})", p.SeuilValidation, a.Nom);
        return new ParametresDepensesDto(p.SeuilValidation);
    }

    private async Task<decimal> SeuilAsync(CancellationToken ct)
    {
        var tenantId = TenantId;
        return await _db.ParametresDepenses.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.TenantId == tenantId && !p.IsDeleted).Select(p => p.SeuilValidation).FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// Jusqu'au seuil, la demande est validée sans attendre la direction (montant autorisé = montant demandé).
    /// Au-dessus, ou sans seuil, elle reste « À valider ».
    /// </summary>
    private bool ValiderSousSeuil(Depense d, decimal seuil)
    {
        if (seuil <= 0 || d.MontantEstime > seuil) return false;

        d.MontantAutorise = d.MontantEstime;
        d.Statut = d.MontantPaye <= 0 ? StatutDepense.APayer
                 : d.MontantPaye >= d.MontantEstime ? StatutDepense.Payee : StatutDepense.PartiellementPayee;
        d.DecideurId = null;
        d.DecideurNom = "Validation automatique";
        d.DateDecision = DateTime.UtcNow;
        d.CommentaireDecision = $"Montant jusqu'à {seuil:N0} : validée sans attendre la direction.";
        NoterSysteme(d, "Validée automatiquement", $"Montant ({d.MontantEstime:N0}) jusqu'au seuil de {seuil:N0}");
        return true;
    }

    /// <summary>À valider : la direction est prévenue (avec l'alerte budget s'il y en a une). Validée sous le seuil : ce sont les personnes qui paient.</summary>
    private async Task NotifierApresDemandeAsync(ActeurDepense a, Depense d, bool automatique, string verbe, CancellationToken ct)
    {
        if (automatique)
        {
            await NotifierAsync(Perm.DepensesPayer, a, $"Dépense à payer : {d.Numero}",
                $"{d.Objet} · {d.MontantEstime:N0} · {verbe} par {a.Nom} (validée sous le seuil)", d, ct);
            return;
        }
        var budget = await BudgetCategorieAsync(d, ct);
        var depasse = budget is { BudgetMensuel: { } plafond } && budget.Engage + d.MontantEstime > plafond;
        await NotifierAsync(Perm.DepensesValider, a, $"Dépense à valider : {d.Numero}",
            $"{d.Objet} · {d.MontantEstime:N0} · {verbe} par {a.Nom}" + (depasse ? $" · dépasse le budget {d.Categorie}" : ""), d, ct);
    }

    public async Task<DepenseDetailDto> AnnulerAsync(ActeurDepense a, Guid id, AnnulerDepenseRequest r, CancellationToken ct = default)
    {
        var d = await ChargerAsync(a, id, ct, suivi: true);
        Exiger(PeutAnnuler(a, d), "Cette demande ne peut pas être annulée.");
        d.Statut = StatutDepense.Annulee;
        Noter(d, a, "Demande annulée", Texte(r.Motif, 500));
        await _db.SaveChangesAsync(ct);
        return await DetailCompletAsync(a, d, ct);
    }

    // ═══════════════════════════ DÉCISION ═══════════════════════════

    public async Task<DepenseDetailDto> DeciderAsync(ActeurDepense a, Guid id, DecisionDepenseRequest r, CancellationToken ct = default)
    {
        var d = await ChargerAsync(a, id, ct, suivi: true);
        Exiger(PeutDecider(a, d), "Cette demande n'attend pas de décision.");
        var commentaire = Texte(r.Commentaire, 500);

        string titre, corps;
        switch ((r.Decision ?? "").Trim().ToLowerInvariant())
        {
            case "valider":
                var montant = r.MontantAutorise ?? d.MontantEstime;
                if (montant <= 0) throw new InvalidOperationException("Le montant autorisé doit être positif.");
                if (montant < d.MontantPaye) throw new InvalidOperationException($"Le montant autorisé ne peut pas être inférieur à ce qui est déjà payé ({d.MontantPaye:N0}).");
                d.MontantAutorise = montant;
                d.Statut = d.MontantPaye <= 0 ? StatutDepense.APayer : d.MontantPaye >= montant ? StatutDepense.Payee : StatutDepense.PartiellementPayee;
                Noter(d, a, "Validée", $"Montant autorisé : {montant:N0}" + (commentaire is null ? "" : $" · {commentaire}"));
                titre = $"Dépense validée : {d.Numero}";
                corps = $"{d.Objet} · {montant:N0} autorisés par {a.Nom}" + (commentaire is null ? "" : $" · {commentaire}");
                break;
            case "refuser":
                Exiger(commentaire is not null, "Indiquez le motif du refus.");
                d.Statut = StatutDepense.Refusee;
                Noter(d, a, "Refusée", commentaire);
                titre = $"Dépense refusée : {d.Numero}";
                corps = $"{d.Objet} · {commentaire}";
                break;
            case "modifier":
                Exiger(commentaire is not null, "Indiquez ce qu'il faut modifier.");
                d.Statut = StatutDepense.AModifier;
                Noter(d, a, "À modifier", commentaire);
                titre = $"Dépense à modifier : {d.Numero}";
                corps = $"{d.Objet} · {commentaire}";
                break;
            case "reporter":
                d.Statut = StatutDepense.Reportee;
                Noter(d, a, "Reportée", commentaire);
                titre = $"Dépense reportée : {d.Numero}";
                corps = $"{d.Objet}" + (commentaire is null ? "" : $" · {commentaire}");
                break;
            default:
                throw new InvalidOperationException("Décision inconnue.");
        }

        d.DecideurId = a.Id;
        d.DecideurNom = a.Nom;
        d.DateDecision = DateTime.UtcNow;
        d.CommentaireDecision = commentaire;
        await _db.SaveChangesAsync(ct);

        // Le demandeur est toujours prévenu ; les personnes qui paient le sont quand il y a quelque chose à payer
        var destinataires = new HashSet<Guid> { d.DemandeurId };
        if (d.Statut is StatutDepense.APayer or StatutDepense.PartiellementPayee)
            destinataires.UnionWith(await AyantAsync(Perm.DepensesPayer, ct));
        await EnvoyerAsync(destinataires, a, titre, corps, d, ct);
        return await DetailCompletAsync(a, d, ct);
    }

    // ═══════════════════════════ PAIEMENTS ═══════════════════════════

    public async Task<DepenseDetailDto> PayerAsync(ActeurDepense a, Guid id, PaiementDepenseRequest r, CancellationToken ct = default)
    {
        var d = await ChargerAsync(a, id, ct, suivi: true);
        Exiger(PeutPayer(a, d), "Cette dépense n'est pas à payer : elle doit d'abord être validée par la direction.");
        if (r.Montant <= 0) throw new InvalidOperationException("Le montant payé doit être positif.");
        if (!Enum.IsDefined(typeof(ModePaiementDepense), r.Mode)) throw new InvalidOperationException("Mode de paiement inconnu.");
        if (r.DatePaiement.Date > DateTime.UtcNow.Date.AddDays(1)) throw new InvalidOperationException("La date de paiement ne peut pas être dans le futur.");
        var solde = (d.MontantAutorise ?? 0) - d.MontantPaye;
        if (r.Montant > solde)
            throw new InvalidOperationException($"Ce paiement dépasse le montant autorisé (reste à payer : {solde:N0}). Modifiez la demande pour obtenir l'accord de la direction sur le complément.");

        var mode = (ModePaiementDepense)r.Mode;
        CaisseOuverteDto? caisse = null;
        if (r.SessionCaisseId is { } sessionId)
        {
            if (mode != ModePaiementDepense.Especes) throw new InvalidOperationException("Seules les espèces peuvent être prises dans une caisse.");
            caisse = (await CaissesOuvertesAsync(a, ct)).FirstOrDefault(c => c.SessionId == sessionId)
                     ?? throw new InvalidOperationException("Cette caisse n'est plus ouverte : choisissez une autre caisse ou payez hors caisse.");
            if (r.Montant > caisse.EspecesDisponibles)
                throw new InvalidOperationException($"La caisse « {caisse.Caisse} » n'a que {caisse.EspecesDisponibles:N0} en espèces.");
        }

        var paiement = new PaiementDepense
        {
            TenantId = TenantId,
            DepenseId = d.Id,
            DatePaiement = r.DatePaiement,
            Montant = r.Montant,
            Mode = mode,
            Reference = Texte(r.Reference, 100),
            Note = Texte(r.Note, 300),
            SaisiParId = a.Id,
            SaisiParNom = a.Nom,
            SessionCaisseId = caisse?.SessionId,
            CaisseLibelle = caisse is null ? null : Texte(caisse.Caisse, 100)
        };
        d.Paiements.Add(paiement);
        _db.PaiementsDepense.Add(paiement);   // ajout explicite : la clé est déjà générée
        d.MontantPaye += r.Montant;
        d.Statut = d.MontantPaye >= d.MontantAutorise ? StatutDepense.Payee : StatutDepense.PartiellementPayee;
        Noter(d, a, d.Statut == StatutDepense.Payee ? "Payée" : "Acompte payé",
            $"{r.Montant:N0} · {LibelleMode(mode)}" + (caisse is null ? "" : $" · sortis de la caisse {caisse.Caisse}")
            + (string.IsNullOrWhiteSpace(r.Reference) ? "" : $" · réf. {r.Reference.Trim()}"));

        // La sortie de caisse est enregistrée d'abord : si le paiement échoue ensuite, elle est retirée
        SortieCaisse? sortie = null;
        if (caisse is not null)
        {
            var caisseId = await _commerce.Sessions.Where(s => s.Id == caisse.SessionId).Select(s => s.CaisseId).FirstAsync(ct);
            sortie = new SortieCaisse
            {
                TenantId = TenantId, SessionCaisseId = caisse.SessionId, CaisseId = caisseId, DateSortie = DateTime.UtcNow,
                Montant = r.Montant, Motif = Texte($"Dépense {d.Numero} — {d.Objet}", 200)!, Source = SourceSortie, SourceId = paiement.Id,
                SaisiParNom = a.Nom
            };
            _commerce.SortiesCaisse.Add(sortie);
            await _commerce.SaveChangesAsync(ct);
        }
        try { await _db.SaveChangesAsync(ct); }
        catch when (sortie is not null)
        {
            _commerce.SortiesCaisse.Remove(sortie);
            await _commerce.SaveChangesAsync(CancellationToken.None);
            throw;
        }

        await ComptabiliserAsync(d, paiement, a, ct);

        var titre = d.Statut == StatutDepense.Payee ? $"Dépense payée : {d.Numero}" : $"Acompte payé : {d.Numero}";
        var corps = $"{d.Objet} · {r.Montant:N0} payés par {a.Nom}" + (d.Statut == StatutDepense.Payee ? "" : $" · reste {d.MontantAutorise - d.MontantPaye:N0}");
        var destinataires = new HashSet<Guid> { d.DemandeurId };
        if (d.DecideurId is { } dec) destinataires.Add(dec);
        await EnvoyerAsync(destinataires, a, titre, corps, d, ct);
        return await DetailCompletAsync(a, d, ct);
    }

    public async Task<DepenseDetailDto> SupprimerPaiementAsync(ActeurDepense a, Guid id, Guid paiementId, CancellationToken ct = default)
    {
        var d = await ChargerAsync(a, id, ct, suivi: true);
        Exiger(a.PeutPayer && d.Statut != StatutDepense.Annulee, "Votre profil ne permet pas de corriger les paiements.");
        var p = d.Paiements.FirstOrDefault(x => x.Id == paiementId) ?? throw new KeyNotFoundException("Paiement introuvable.");

        // Espèces prises dans une caisse : on ne les rend à la caisse que tant qu'elle n'est pas clôturée
        if (p.SessionCaisseId is { } sessionId)
        {
            var ouverte = await _commerce.Sessions.AnyAsync(s => s.Id == sessionId && s.Statut == StatutSession.Ouverte, ct);
            if (!ouverte)
                throw new InvalidOperationException($"Ces espèces sont sorties de la caisse « {p.CaisseLibelle} », déjà clôturée : le paiement ne peut plus être supprimé.");
            var sorties = await _commerce.SortiesCaisse.Where(s => s.Source == SourceSortie && s.SourceId == p.Id).ToListAsync(ct);
            _commerce.SortiesCaisse.RemoveRange(sorties);
            await _commerce.SaveChangesAsync(ct);
        }

        p.IsDeleted = true;
        d.MontantPaye -= p.Montant;
        if (d.Statut is StatutDepense.Payee or StatutDepense.PartiellementPayee)
            d.Statut = d.MontantPaye <= 0 ? StatutDepense.APayer : StatutDepense.PartiellementPayee;
        Noter(d, a, "Paiement supprimé", $"{p.Montant:N0} du {p.DatePaiement:dd/MM/yyyy}" + (p.SessionCaisseId is null ? "" : $" · rendus à la caisse {p.CaisseLibelle}"));
        await _db.SaveChangesAsync(ct);

        if (p.EcritureReference is not null)
        {
            try
            {
                var res = await _liaison.ExtournerPaiementDepenseAsync(p.Id, a.Id, ct);
                if (res.Comptabilise) NoterSysteme(d, "Écriture annulée", $"{p.EcritureReference} annulée par {res.Reference}");
            }
            catch (InvalidOperationException ex)
            {
                OublierEcrituresNonEnregistrees();
                NoterSysteme(d, "Écriture à annuler", Texte($"{p.EcritureReference} : {ex.Message}", 500));
            }
            await _db.SaveChangesAsync(ct);
        }
        return await DetailCompletAsync(a, d, ct);
    }

    /// <summary>
    /// Écriture comptable du paiement si la liaison comptable est active. Un échec (compte absent, exercice fermé…)
    /// ne bloque jamais le paiement : il est noté dans l'historique et le rattrapage de la liaison le reprendra.
    /// </summary>
    private async Task ComptabiliserAsync(Depense d, PaiementDepense p, ActeurDepense a, CancellationToken ct)
    {
        if (!(await _liaison.ParametresAsync(TenantId, ct)).LiaisonActive) return;
        try
        {
            var res = await _liaison.ComptabiliserPaiementDepenseAsync(p.Id, a.Id, ct);
            if (res.Comptabilise) NoterSysteme(d, "Comptabilisée", $"Écriture {res.Reference}");
        }
        catch (InvalidOperationException ex)
        {
            OublierEcrituresNonEnregistrees();
            p.EcritureReference = null;
            NoterSysteme(d, "À comptabiliser", Texte(ex.Message, 500));
        }
        await _db.SaveChangesAsync(ct);
    }

    private void OublierEcrituresNonEnregistrees()
    {
        foreach (var e in _db.ChangeTracker.Entries()
                     .Where(e => e.State == EntityState.Added && e.Entity is EcritureComptable or LigneEcriture or PieceComptabilisee).ToList())
            e.State = EntityState.Detached;
    }

    // ═══════════════════════════ CAISSE ═══════════════════════════

    /// <summary>Caisses ouvertes de l'entreprise (module Commerce) avec les espèces qui s'y trouvent en théorie.</summary>
    public async Task<List<CaisseOuverteDto>> CaissesOuvertesAsync(ActeurDepense a, CancellationToken ct = default)
    {
        Exiger(a.PeutPayer, "Votre profil ne permet pas de payer les dépenses.");
        if (!await CommerceActifAsync(ct)) return [];

        var sessions = await (from s in _commerce.Sessions
                              join c in _commerce.Caisses on s.CaisseId equals c.Id
                              join m in _commerce.Magasins on s.MagasinId equals m.Id
                              where s.Statut == StatutSession.Ouverte
                              orderby m.Nom, c.Libelle
                              select new { s.Id, s.CaissierId, s.DateOuverture, s.FondDeCaisse, Caisse = c.Libelle, Magasin = m.Nom })
            .AsNoTracking().ToListAsync(ct);
        if (sessions.Count == 0) return [];

        var ids = sessions.Select(s => s.Id).ToList();
        var especes = await (from p in _commerce.Paiements
                             join v in _commerce.Ventes on p.VenteId equals v.Id
                             where ids.Contains(v.SessionCaisseId) && v.Statut == StatutVente.Validee && p.Mode == ModePaiement.Especes
                             group p by v.SessionCaisseId into g
                             select new { SessionId = g.Key, Montant = g.Sum(x => x.Montant) }).ToDictionaryAsync(x => x.SessionId, x => x.Montant, ct);
        var sorties = await _commerce.SortiesCaisse.Where(s => ids.Contains(s.SessionCaisseId) && !s.IsDeleted)
            .GroupBy(s => s.SessionCaisseId).Select(g => new { g.Key, Montant = g.Sum(x => x.Montant) })
            .ToDictionaryAsync(x => x.Key, x => x.Montant, ct);
        var caissiers = sessions.Select(s => s.CaissierId).Distinct().ToList();
        var noms = await _db.Utilisateurs.IgnoreQueryFilters().AsNoTracking().Where(u => caissiers.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => $"{u.Prenom} {u.Nom}".Trim(), ct);

        return sessions.Select(s => new CaisseOuverteDto(s.Id, s.Caisse, s.Magasin, noms.GetValueOrDefault(s.CaissierId, "Caissier"), s.DateOuverture,
            Math.Max(0, s.FondDeCaisse + especes.GetValueOrDefault(s.Id) - sorties.GetValueOrDefault(s.Id)))).ToList();
    }

    private async Task<bool> CommerceActifAsync(CancellationToken ct)
    {
        var tenantId = TenantId;
        var modules = await _db.Tenants.IgnoreQueryFilters().Where(t => t.Id == tenantId).Select(t => t.Modules).FirstOrDefaultAsync(ct);
        return modules.HasFlag(ModuleFinama.Commerce);
    }

    // ═══════════════════════════ CATÉGORIES & BUDGETS ═══════════════════════════

    public async Task<BudgetsDepensesDto> BudgetsAsync(ActeurDepense a, int? annee, int? mois, CancellationToken ct = default)
    {
        Exiger(a.VoitTout || a.PeutRegler, "Votre profil ne permet pas de voir les budgets.");
        var debut = new DateTime(annee ?? DateTime.UtcNow.Year, Math.Clamp(mois ?? DateTime.UtcNow.Month, 1, 12), 1);
        var liaison = await _liaison.ParametresAsync(TenantId, ct);
        return new BudgetsDepensesDto(debut.Year, debut.Month, await CalculerBudgetsAsync(debut, ct), a.PeutRegler, liaison.LiaisonActive);
    }

    public async Task<BudgetsDepensesDto> EnregistrerCategoriesAsync(ActeurDepense a, List<SaveCategorieDepenseRequest> r, CancellationToken ct = default)
    {
        Exiger(a.PeutRegler, "Seule la direction peut régler les budgets.");
        var liaison = await _liaison.ParametresAsync(TenantId, ct);
        var existantes = await _db.CategoriesDepense.ToListAsync(ct);

        foreach (var g in (r ?? []).Where(x => !string.IsNullOrWhiteSpace(x.Categorie)).GroupBy(x => x.Categorie.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            var c = g.Last();
            var nom = Texte(g.Key, 60)!;
            if (c.BudgetMensuel is < 0) throw new InvalidOperationException($"Budget négatif pour « {nom} ».");
            if (c.BudgetMensuel > 1_000_000_000_000m) throw new InvalidOperationException($"Budget trop élevé pour « {nom} ».");
            var compte = Texte(c.CompteCharge, 20);
            if (compte is not null)
            {
                if (!compte.All(char.IsDigit)) throw new InvalidOperationException($"Compte « {compte} » invalide pour « {nom} » : chiffres seulement (ex. 622200).");
                if (liaison.LiaisonActive && (await _liaison.VerifierCompteAsync(TenantId, compte, ct)).Id is null)
                    throw new InvalidOperationException($"Le compte {compte} (« {nom} ») n'existe pas dans le plan comptable.");
            }
            var budget = c.BudgetMensuel is > 0 ? Math.Round(c.BudgetMensuel.Value, 2) : (decimal?)null;

            var e = existantes.FirstOrDefault(x => string.Equals(x.Nom, nom, StringComparison.OrdinalIgnoreCase));
            // Catégorie ajoutée par l'entreprise : gardée même sans budget ni compte, jusqu'à ce qu'on la retire
            var parDefaut = CategoriesParDefaut.Contains(nom, StringComparer.OrdinalIgnoreCase);
            if (c.Supprimer || (budget is null && compte is null && parDefaut))
            {
                if (e is not null) _db.CategoriesDepense.Remove(e);
                continue;
            }
            if (e is null)
            {
                e = new CategorieDepense { TenantId = TenantId, Nom = nom };
                _db.CategoriesDepense.Add(e);
                existantes.Add(e);
            }
            e.BudgetMensuel = budget;
            e.CompteCharge = compte;
        }
        await _db.SaveChangesAsync(ct);
        _log.LogInformation("Budgets des dépenses mis à jour par {Nom}", a.Nom);
        return await BudgetsAsync(a, null, null, ct);
    }

    /// <summary>
    /// Pour chaque catégorie, sur le mois (date de demande) : engagé = dépenses validées (montant autorisé),
    /// en attente = demandes pas encore validées, payé = paiements du mois.
    /// </summary>
    private async Task<List<BudgetCategorieDto>> CalculerBudgetsAsync(DateTime debut, CancellationToken ct)
    {
        var fin = debut.AddMonths(1);
        var tenantId = TenantId;
        var reglages = await _db.CategoriesDepense.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.TenantId == tenantId && !c.IsDeleted).ToListAsync(ct);

        var mois = await DepensesEntreprise.AsNoTracking()
            .Where(x => x.DateDemande >= debut && x.DateDemande < fin && x.Categorie != null)
            .GroupBy(x => x.Categorie!)
            .Select(g => new
            {
                Categorie = g.Key,
                Engage = g.Where(x => x.Statut == StatutDepense.APayer || x.Statut == StatutDepense.PartiellementPayee || x.Statut == StatutDepense.Payee)
                          .Sum(x => x.MontantAutorise ?? x.MontantEstime),
                EnAttente = g.Where(x => x.Statut == StatutDepense.AValider || x.Statut == StatutDepense.AModifier || x.Statut == StatutDepense.Reportee)
                             .Sum(x => x.MontantEstime)
            }).ToListAsync(ct);

        var payes = await _db.PaiementsDepense.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.TenantId == tenantId && !p.IsDeleted && p.DatePaiement >= debut && p.DatePaiement < fin && p.Depense!.Categorie != null)
            .GroupBy(p => p.Depense!.Categorie!)
            .Select(g => new { Categorie = g.Key, Montant = g.Sum(p => p.Montant) }).ToListAsync(ct);

        var noms = CategoriesParDefaut
            .Concat(reglages.Select(c => c.Nom)).Concat(mois.Select(m => m.Categorie))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        return noms.Select(nom =>
            {
                var r = reglages.FirstOrDefault(c => string.Equals(c.Nom, nom, StringComparison.OrdinalIgnoreCase));
                var m = mois.Where(x => string.Equals(x.Categorie, nom, StringComparison.OrdinalIgnoreCase)).ToList();
                var engage = m.Sum(x => x.Engage);
                var budget = r?.BudgetMensuel;
                return new BudgetCategorieDto(r?.Nom ?? nom, budget, r?.CompteCharge, CompteParDefaut(nom), engage,
                    payes.Where(x => string.Equals(x.Categorie, nom, StringComparison.OrdinalIgnoreCase)).Sum(x => x.Montant),
                    m.Sum(x => x.EnAttente),
                    budget is { } b ? b - engage : null,
                    budget is > 0 ? (int)Math.Round(engage * 100 / budget.Value) : null,
                    !CategoriesParDefaut.Contains(nom, StringComparer.OrdinalIgnoreCase));
            })
            .OrderBy(b => b.BudgetMensuel is null)
            .ThenByDescending(b => b.Engage + b.EnAttente)
            .ThenBy(b => Array.IndexOf(CategoriesParDefaut, b.Categorie) is var i && i < 0 ? int.MaxValue : i)
            .ToList();
    }

    private async Task<BudgetCategorieDto?> BudgetCategorieAsync(Depense d, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(d.Categorie)) return null;
        var debut = new DateTime(d.DateDemande.Year, d.DateDemande.Month, 1);
        return (await CalculerBudgetsAsync(debut, ct)).FirstOrDefault(b => string.Equals(b.Categorie, d.Categorie, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Avant la décision : prévient si la dépense fait dépasser (ou approcher) le budget mensuel de sa catégorie.</summary>
    private async Task<string?> AlerteBudgetAsync(Depense d, CancellationToken ct)
    {
        if (d.Statut is not (StatutDepense.AValider or StatutDepense.AModifier or StatutDepense.Reportee)) return null;
        if (await BudgetCategorieAsync(d, ct) is not { BudgetMensuel: { } plafond and > 0 } b) return null;
        var total = b.Engage + d.MontantEstime;
        var pct = (int)Math.Round(total * 100 / plafond);
        if (total > plafond)
            return $"Dépasse le budget « {b.Categorie} » : {b.Engage:N0} déjà engagés sur {plafond:N0} ce mois. Avec cette dépense : {total:N0} ({pct} %).";
        if (total >= plafond * 0.8m)
            return $"Budget « {b.Categorie} » presque atteint : {total:N0} sur {plafond:N0} avec cette dépense ({pct} %).";
        return null;
    }

    private async Task<List<string>> CategoriesAsync(CancellationToken ct)
    {
        var utilisees = await _db.Depenses.AsNoTracking().Where(x => x.Categorie != null).Select(x => x.Categorie!).Distinct().ToListAsync(ct);
        var reglees = await _db.CategoriesDepense.AsNoTracking().Select(c => c.Nom).ToListAsync(ct);
        return CategoriesParDefaut.Union(reglees, StringComparer.OrdinalIgnoreCase).Union(utilisees, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ═══════════════════════════ DÉPENSES RÉCURRENTES ═══════════════════════════

    public async Task<List<DepenseRecurrenteDto>> RecurrentesAsync(ActeurDepense a, CancellationToken ct = default)
    {
        Exiger(a.VoitTout || a.PeutRegler, "Votre profil ne permet pas de voir les dépenses récurrentes.");
        var liste = await _db.DepensesRecurrentes.AsNoTracking().OrderByDescending(x => x.Active).ThenBy(x => x.ProchaineEcheance).ToListAsync(ct);
        return liste.Select(VersDto).ToList();
    }

    public async Task<DepenseRecurrenteDto> CreerRecurrenteAsync(ActeurDepense a, SaveDepenseRecurrenteRequest r, CancellationToken ct = default)
    {
        Exiger(a.PeutRegler, "Seule la direction peut programmer des dépenses récurrentes.");
        var rec = new DepenseRecurrente { TenantId = TenantId, DemandeurId = a.Id, DemandeurNom = a.Nom };
        Appliquer(rec, r);
        _db.DepensesRecurrentes.Add(rec);
        await _db.SaveChangesAsync(ct);
        _log.LogInformation("Dépense récurrente « {Objet} » programmée par {Nom}", rec.Objet, a.Nom);
        return VersDto(rec);
    }

    public async Task<DepenseRecurrenteDto> ModifierRecurrenteAsync(ActeurDepense a, Guid id, SaveDepenseRecurrenteRequest r, CancellationToken ct = default)
    {
        Exiger(a.PeutRegler, "Seule la direction peut modifier les dépenses récurrentes.");
        var rec = await _db.DepensesRecurrentes.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new KeyNotFoundException("Dépense récurrente introuvable.");
        Appliquer(rec, r);
        await _db.SaveChangesAsync(ct);
        return VersDto(rec);
    }

    public async Task SupprimerRecurrenteAsync(ActeurDepense a, Guid id, CancellationToken ct = default)
    {
        Exiger(a.PeutRegler, "Seule la direction peut supprimer les dépenses récurrentes.");
        var rec = await _db.DepensesRecurrentes.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new KeyNotFoundException("Dépense récurrente introuvable.");
        rec.IsDeleted = true;   // les demandes déjà créées restent dans le registre
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>Crée tout de suite la demande de la prochaine échéance (sans attendre la date prévue).</summary>
    public async Task<DepenseDetailDto> GenererRecurrenteAsync(ActeurDepense a, Guid id, CancellationToken ct = default)
    {
        Exiger(a.PeutRegler, "Seule la direction peut créer une échéance à l'avance.");
        var rec = await _db.DepensesRecurrentes.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new KeyNotFoundException("Dépense récurrente introuvable.");
        Exiger(rec.Active, "Cette dépense récurrente est en pause : réactivez-la d'abord.");
        var d = await CreerOccurrenceAsync(rec, a, ct);
        return await DetailCompletAsync(a, await ChargerAsync(a, d.Id, ct), ct);
    }

    /// <summary>
    /// Tâche de fond : crée les demandes dont la date de création est arrivée (échéance moins le délai d'avance).
    /// Rattrape les échéances manquées (serveur arrêté), 12 au plus par dépense et par passage.
    /// </summary>
    public async Task<int> GenererEcheancesAsync(Guid tenantId, CancellationToken ct = default)
    {
        _tenantForce = tenantId;
        var aujourdhui = DateTime.UtcNow.Date;
        var recurrentes = await _db.DepensesRecurrentes.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && !x.IsDeleted && x.Active)
            .ToListAsync(ct);

        var nb = 0;
        foreach (var rec in recurrentes)
        {
            for (var i = 0; i < 12 && rec.ProchaineEcheance.Date.AddDays(-rec.JoursAvance) <= aujourdhui; i++)
            {
                try { await CreerOccurrenceAsync(rec, ActeurDepense.Systeme, ct); nb++; }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.LogWarning(ex, "Dépense récurrente {Id} : création impossible", rec.Id);
                    _db.ChangeTracker.Clear();
                    break;
                }
            }
        }
        return nb;
    }

    private async Task<Depense> CreerOccurrenceAsync(DepenseRecurrente rec, ActeurDepense a, CancellationToken ct)
    {
        var echeance = rec.ProchaineEcheance.Date;
        var d = new Depense
        {
            TenantId = rec.TenantId,
            DemandeurId = rec.DemandeurId,
            DemandeurNom = rec.DemandeurNom,
            DateDemande = DateTime.UtcNow,
            Statut = StatutDepense.AValider,
            RecurrenteId = rec.Id,
            Objet = Texte($"{rec.Objet} — {LibellePeriode(rec.Frequence, echeance)}", 200)!,
            Categorie = rec.Categorie,
            Beneficiaire = rec.Beneficiaire,
            Description = rec.Description,
            MontantEstime = rec.Montant,
            DateBesoin = echeance
        };
        NoterPar(d, a == ActeurDepense.Systeme ? "Finama (automatique)" : a.Nom, "Demande créée (dépense récurrente)",
            $"{LibelleFrequence(rec.Frequence)} · échéance du {echeance:dd/MM/yyyy} · {rec.Montant:N0}", DateTime.UtcNow);
        var automatique = ValiderSousSeuil(d, await SeuilAsync(ct));

        rec.ProchaineEcheance = Suivante(rec, echeance);
        rec.DerniereCreation = DateTime.UtcNow;
        rec.NbCreees++;
        await AjouterNumeroteeAsync(d, ct);
        _log.LogInformation("Dépense récurrente {Id} → {Numero} (échéance {Echeance:dd/MM/yyyy})", rec.Id, d.Numero, echeance);

        await NotifierApresDemandeAsync(a, d, automatique, a == ActeurDepense.Systeme ? "créée automatiquement" : "créée", ct);
        return d;
    }

    private static void Appliquer(DepenseRecurrente rec, SaveDepenseRecurrenteRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.Objet)) throw new InvalidOperationException("Indiquez l'objet de la dépense.");
        if (r.Montant <= 0) throw new InvalidOperationException("Le montant doit être positif.");
        if (r.Montant > 1_000_000_000_000m) throw new InvalidOperationException("Montant trop élevé.");
        if (!Enum.IsDefined(typeof(FrequenceDepense), r.Frequence)) throw new InvalidOperationException("Fréquence inconnue.");
        if (r.JoursAvance is < 0 or > 60) throw new InvalidOperationException("Le délai d'avance doit être entre 0 et 60 jours.");
        if (r.ProchaineEcheance.Date < DateTime.UtcNow.Date.AddYears(-1)) throw new InvalidOperationException("La prochaine échéance est trop ancienne.");

        rec.Objet = Texte(r.Objet, 150)!;   // place pour « — décembre 2026 » dans l'objet de chaque demande
        rec.Categorie = Texte(r.Categorie, 60);
        rec.Beneficiaire = Texte(r.Beneficiaire, 150);
        rec.Description = Texte(r.Description, 1000);
        rec.Montant = Math.Round(r.Montant, 2);
        rec.Frequence = (FrequenceDepense)r.Frequence;
        rec.ProchaineEcheance = r.ProchaineEcheance.Date;
        rec.Jour = r.ProchaineEcheance.Day;
        rec.JoursAvance = r.JoursAvance;
        rec.Active = r.Active;
    }

    /// <summary>Échéance suivante, en gardant le jour choisi (31 → dernier jour des mois plus courts).</summary>
    private static DateTime Suivante(DepenseRecurrente rec, DateTime echeance)
    {
        if (rec.Frequence == FrequenceDepense.Hebdomadaire) return echeance.AddDays(7);
        var mois = rec.Frequence switch { FrequenceDepense.Trimestrielle => 3, FrequenceDepense.Annuelle => 12, _ => 1 };
        var m = echeance.AddMonths(mois);
        return new DateTime(m.Year, m.Month, Math.Min(Math.Max(rec.Jour, 1), DateTime.DaysInMonth(m.Year, m.Month)));
    }

    private static string LibellePeriode(FrequenceDepense f, DateTime echeance) => f switch
    {
        FrequenceDepense.Hebdomadaire => $"semaine du {echeance:dd/MM/yyyy}",
        FrequenceDepense.Trimestrielle => $"T{(echeance.Month - 1) / 3 + 1} {echeance.Year}",
        FrequenceDepense.Annuelle => echeance.Year.ToString(),
        _ => echeance.ToString("MMMM yyyy", Fr)
    };

    public static string LibelleFrequence(FrequenceDepense f) => f switch
    {
        FrequenceDepense.Hebdomadaire => "Chaque semaine",
        FrequenceDepense.Trimestrielle => "Chaque trimestre",
        FrequenceDepense.Annuelle => "Chaque année",
        _ => "Chaque mois"
    };

    private static DepenseRecurrenteDto VersDto(DepenseRecurrente r)
        => new(r.Id, r.Objet, r.Categorie, r.Beneficiaire, r.Description, r.Montant, (int)r.Frequence, LibelleFrequence(r.Frequence), r.Jour,
            r.ProchaineEcheance, r.ProchaineEcheance.AddDays(-r.JoursAvance), r.JoursAvance, r.Active, r.DemandeurNom, r.DerniereCreation, r.NbCreees);

    // ═══════════════════════════ JUSTIFICATIFS ═══════════════════════════

    public async Task<DepenseDetailDto> AjouterPieceAsync(ActeurDepense a, Guid id, TypePieceDepense type, string nom, string mime, byte[] contenu, CancellationToken ct = default)
    {
        var d = await ChargerAsync(a, id, ct, suivi: true);
        Exiger(PeutAjouterPiece(a, d), "Vous ne pouvez pas ajouter de pièce à cette demande.");
        if (contenu.Length == 0) throw new InvalidOperationException("Le fichier est vide.");
        if (contenu.Length > TaillePieceMax) throw new InvalidOperationException("Fichier trop lourd : 5 Mo au maximum (prenez la photo en qualité normale).");
        if (!(mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase) || mime.Equals("application/pdf", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Seules les photos et les fichiers PDF sont acceptés.");
        if (d.Pieces.Count >= PiecesMax) throw new InvalidOperationException($"{PiecesMax} pièces au maximum par demande.");

        var propre = new string(Path.GetFileName(nom).Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (propre.Length == 0) propre = "piece";
        if (propre.Length > 200) propre = propre[^200..];

        var piece = new PieceDepense
        {
            TenantId = TenantId,
            DepenseId = d.Id,
            Type = type,
            NomFichier = propre,
            TypeMime = mime.ToLowerInvariant(),
            Taille = contenu.Length,
            Contenu = contenu,
            AjouteParNom = a.Nom
        };
        d.Pieces.Add(piece);
        _db.PiecesDepense.Add(piece);
        Noter(d, a, "Pièce ajoutée", $"{LibellePiece(type)} : {propre}");
        await _db.SaveChangesAsync(ct);
        return await DetailCompletAsync(a, d, ct);
    }

    public async Task<DepenseDetailDto> SupprimerPieceAsync(ActeurDepense a, Guid id, Guid pieceId, CancellationToken ct = default)
    {
        var d = await ChargerAsync(a, id, ct, suivi: true);
        Exiger(PeutAjouterPiece(a, d), "Vous ne pouvez pas retirer de pièce de cette demande.");
        var p = d.Pieces.FirstOrDefault(x => x.Id == pieceId) ?? throw new KeyNotFoundException("Pièce introuvable.");
        p.IsDeleted = true;
        Noter(d, a, "Pièce retirée", $"{LibellePiece(p.Type)} : {p.NomFichier}");
        await _db.SaveChangesAsync(ct);
        return await DetailCompletAsync(a, d, ct);
    }

    public async Task<PieceDepense> PieceAsync(ActeurDepense a, Guid id, Guid pieceId, CancellationToken ct = default)
    {
        Exiger(a.PeutDemander || a.VoitTout, "Votre profil ne permet pas de voir les dépenses.");
        var visibles = Visibles(a);
        return await _db.PiecesDepense.AsNoTracking()
                   .Where(p => p.Id == pieceId && p.DepenseId == id && visibles.Any(x => x.Id == id))
                   .FirstOrDefaultAsync(ct)
               ?? throw new KeyNotFoundException("Pièce introuvable.");
    }

    // ═══════════════════════════ RÈGLES ═══════════════════════════

    private static readonly StatutDepense[] Ouverts = [StatutDepense.AValider, StatutDepense.AModifier, StatutDepense.APayer, StatutDepense.PartiellementPayee, StatutDepense.Reportee];

    private static bool EstDemandeur(ActeurDepense a, Depense d) => d.DemandeurId == a.Id;

    private static bool PeutModifier(ActeurDepense a, Depense d)
        => (EstDemandeur(a, d) && a.PeutDemander || a.VoitTout)
           && d.Statut is StatutDepense.AValider or StatutDepense.AModifier or StatutDepense.Reportee or StatutDepense.APayer or StatutDepense.PartiellementPayee;

    private static bool PeutDecider(ActeurDepense a, Depense d)
        => a.PeutValider && d.Statut is StatutDepense.AValider or StatutDepense.Reportee;

    private static bool PeutPayer(ActeurDepense a, Depense d)
        => a.PeutPayer && d.Statut is StatutDepense.APayer or StatutDepense.PartiellementPayee;

    private static bool PeutAnnuler(ActeurDepense a, Depense d)
        => (EstDemandeur(a, d) || a.PeutValider) && d.MontantPaye <= 0
           && d.Statut is StatutDepense.AValider or StatutDepense.AModifier or StatutDepense.Reportee or StatutDepense.APayer;

    private static bool PeutAjouterPiece(ActeurDepense a, Depense d)
        => (EstDemandeur(a, d) || a.VoitTout) && d.Statut != StatutDepense.Annulee;

    private IQueryable<Depense> Visibles(ActeurDepense a)
        => a.VoitTout ? _db.Depenses : _db.Depenses.Where(x => x.DemandeurId == a.Id);

    private static void Exiger(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Valider(SaveDepenseRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.Objet)) throw new InvalidOperationException("Indiquez l'objet de la dépense.");
        if (r.Objet.Trim().Length > 200) throw new InvalidOperationException("L'objet est trop long (200 caractères au maximum).");
        if (r.MontantEstime <= 0) throw new InvalidOperationException("Le montant doit être positif.");
        if (r.MontantEstime > 1_000_000_000_000m) throw new InvalidOperationException("Montant trop élevé.");
    }

    private static void Appliquer(Depense d, SaveDepenseRequest r)
    {
        d.Objet = r.Objet.Trim();
        d.Categorie = Texte(r.Categorie, 60);
        d.Beneficiaire = Texte(r.Beneficiaire, 150);
        d.Description = Texte(r.Description, 1000);
        d.MontantEstime = Math.Round(r.MontantEstime, 2);
        d.DateBesoin = r.DateBesoin?.Date;
    }

    private static string? Texte(string? t, int max)
    {
        if (string.IsNullOrWhiteSpace(t)) return null;
        var s = t.Trim();
        return s.Length > max ? s[..max] : s;
    }

    private void Noter(Depense d, ActeurDepense a, string action, string? commentaire)
        => NoterPar(d, a.Nom, action, commentaire, DateTime.UtcNow);

    /// <summary>Événement de l'application elle-même (juste après l'action qui l'a déclenché, pour l'ordre de l'historique).</summary>
    private void NoterSysteme(Depense d, string action, string? commentaire)
        => NoterPar(d, "Finama (automatique)", action, commentaire, DateTime.UtcNow.AddMilliseconds(10));

    private void NoterPar(Depense d, string par, string action, string? commentaire, DateTime date)
    {
        var e = new EvenementDepense { TenantId = d.TenantId, DepenseId = d.Id, Date = date, Action = action, Par = par, Commentaire = commentaire };
        d.Evenements.Add(e);
        _db.EvenementsDepense.Add(e);   // ajout explicite : la clé est déjà générée, EF croirait à une mise à jour
    }

    private async Task<string> ProchainNumeroAsync(CancellationToken ct)
    {
        var prefixe = $"BD-{DateTime.UtcNow.Year}-";
        var tenantId = TenantId;
        var numeros = await _db.Depenses.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.Numero.StartsWith(prefixe))
            .Select(x => x.Numero).ToListAsync(ct);
        var max = numeros.Select(n => int.TryParse(n[prefixe.Length..], out var v) ? v : 0).DefaultIfEmpty(0).Max();
        return $"{prefixe}{max + 1:D3}";
    }

    private async Task<Depense> ChargerAsync(ActeurDepense a, Guid id, CancellationToken ct, bool suivi = false)
    {
        Exiger(a.PeutDemander || a.VoitTout, "Votre profil ne permet pas de voir les dépenses.");
        var q = Visibles(a)
            .Include(x => x.Paiements.Where(p => !p.IsDeleted))
            .Include(x => x.Pieces.Where(p => !p.IsDeleted))
            .Include(x => x.Evenements)
            .AsSplitQuery();
        if (!suivi) q = q.AsNoTracking();
        return await q.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new KeyNotFoundException("Demande de dépense introuvable.");
    }

    // ═══════════════════════════ PROJECTIONS ═══════════════════════════

    public static string LibelleStatut(StatutDepense s) => s switch
    {
        StatutDepense.AValider => "À valider",
        StatutDepense.AModifier => "À modifier",
        StatutDepense.APayer => "À payer",
        StatutDepense.PartiellementPayee => "Partiellement payée",
        StatutDepense.Payee => "Payée",
        StatutDepense.Refusee => "Refusée",
        StatutDepense.Reportee => "Reportée",
        StatutDepense.Annulee => "Annulée",
        _ => s.ToString()
    };

    public static string LibelleMode(ModePaiementDepense m) => m switch
    {
        ModePaiementDepense.Especes => "Espèces",
        ModePaiementDepense.Banque => "Banque / virement",
        ModePaiementDepense.MobileMoney => "Mobile Money",
        ModePaiementDepense.Cheque => "Chèque",
        _ => "Autre"
    };

    public static string LibellePiece(TypePieceDepense t) => t switch
    {
        TypePieceDepense.Devis => "Devis",
        TypePieceDepense.Facture => "Facture",
        TypePieceDepense.Recu => "Reçu",
        TypePieceDepense.PreuvePaiement => "Preuve de paiement",
        TypePieceDepense.BonLivraison => "Bon de livraison",
        _ => "Autre"
    };

    private static DepenseResumeDto Resume(Guid id, string numero, string objet, string? categorie, string? beneficiaire, decimal estime, decimal? autorise,
        decimal paye, DateTime? besoin, StatutDepense statut, string demandeur, DateTime date, int nbPieces, bool aJustificatif, bool recurrente = false)
    {
        var reference = autorise ?? estime;
        var solde = statut is StatutDepense.Refusee or StatutDepense.Annulee ? 0 : Math.Max(0, reference - paye);
        var manquant = statut is StatutDepense.Payee or StatutDepense.PartiellementPayee && !aJustificatif;
        var retard = besoin is { } b && b.Date < DateTime.UtcNow.Date
                     && statut is StatutDepense.AValider or StatutDepense.APayer or StatutDepense.PartiellementPayee;
        return new DepenseResumeDto(id, numero, objet, categorie, beneficiaire, estime, autorise, paye, solde, besoin,
            (int)statut, LibelleStatut(statut), demandeur, date, nbPieces, manquant, retard, recurrente);
    }

    private async Task<DepenseDetailDto> DetailCompletAsync(ActeurDepense a, Depense d, CancellationToken ct)
        => Detail(a, d) with { AlerteBudget = await AlerteBudgetAsync(d, ct) };

    private static DepenseDetailDto Detail(ActeurDepense a, Depense d)
    {
        var pieces = d.Pieces.Where(p => !p.IsDeleted).ToList();
        var resume = Resume(d.Id, d.Numero, d.Objet, d.Categorie, d.Beneficiaire, d.MontantEstime, d.MontantAutorise, d.MontantPaye,
            d.DateBesoin, d.Statut, d.DemandeurNom, d.DateDemande, pieces.Count,
            pieces.Any(p => p.Type is TypePieceDepense.Facture or TypePieceDepense.Recu), d.RecurrenteId is not null);
        return new DepenseDetailDto(resume, d.Description, d.DemandeurId, d.DecideurNom, d.DateDecision, d.CommentaireDecision,
            d.Paiements.Where(p => !p.IsDeleted).OrderBy(p => p.DatePaiement)
                .Select(p => new PaiementDepenseDto(p.Id, p.DatePaiement, p.Montant, (int)p.Mode, LibelleMode(p.Mode), p.Reference, p.Note, p.SaisiParNom,
                    p.CaisseLibelle, p.EcritureReference)).ToList(),
            pieces.OrderBy(p => p.CreatedAt)
                .Select(p => new PieceDepenseDto(p.Id, (int)p.Type, LibellePiece(p.Type), p.NomFichier, p.TypeMime, p.Taille, p.AjouteParNom, p.CreatedAt)).ToList(),
            d.Evenements.OrderByDescending(e => e.Date).Select(e => new EvenementDepenseDto(e.Date, e.Action, e.Par, e.Commentaire)).ToList(),
            new ActionsDepenseDto(PeutModifier(a, d), PeutDecider(a, d), PeutPayer(a, d), PeutAnnuler(a, d), PeutAjouterPiece(a, d),
                a.PeutPayer && d.Statut != StatutDepense.Annulee && d.Paiements.Any(p => !p.IsDeleted)),
            Recurrente: d.RecurrenteId is not null);
    }

    // ═══════════════════════════ NOTIFICATIONS ═══════════════════════════

    /// <summary>Utilisateurs actifs de l'entreprise qui ont cette permission.</summary>
    private async Task<List<Guid>> AyantAsync(string permission, CancellationToken ct)
    {
        var tenantId = TenantId;
        var utilisateurs = await _db.Utilisateurs.IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.TenantId == tenantId && u.EstActif && !u.IsDeleted)
            .Select(u => u.Id).ToListAsync(ct);
        var resultat = new List<Guid>();
        foreach (var u in utilisateurs)
            if ((await _permissions.DeUtilisateurAsync(u)).Contains(permission)) resultat.Add(u);
        return resultat;
    }

    private async Task NotifierAsync(string permission, ActeurDepense a, string titre, string corps, Depense d, CancellationToken ct)
        => await EnvoyerAsync(await AyantAsync(permission, ct), a, titre, corps, d, ct);

    /// <summary>Envoi aux destinataires, sauf la personne qui vient d'agir. Une erreur d'envoi ne bloque jamais l'action.</summary>
    private async Task EnvoyerAsync(IEnumerable<Guid> destinataires, ActeurDepense a, string titre, string corps, Depense d, CancellationToken ct)
    {
        var liste = destinataires.Where(id => id != a.Id).Distinct().ToList();
        if (liste.Count == 0 || !_push.EstActif) return;
        try { await _push.EnvoyerAsync(TenantId, liste, new MessagePush(titre, corps, $"/depenses/{d.Id}", $"depense-{d.Id}"), ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogWarning(ex, "Notification dépense {Numero}", d.Numero); }
    }
}
