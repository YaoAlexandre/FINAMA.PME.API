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
}

/// <summary>
/// Demandes de dépense : bon numéroté, accord de la direction, paiements (acomptes), justificatifs, historique.
/// Chaque étape notifie sur téléphone la personne qui doit agir ensuite.
/// </summary>
public class DepensesService : IDepensesService
{
    public const int TaillePieceMax = 5 * 1024 * 1024;
    public const int PiecesMax = 15;
    public static readonly string[] CategoriesParDefaut =
        ["Achats de marchandises", "Emballages", "Transport", "Carburant", "Loyer", "Électricité & eau", "Internet & téléphone",
         "Salaires & primes", "Marketing & publicité", "Entretien & réparations", "Fournitures de bureau", "Impôts & taxes", "Frais bancaires", "Autre"];

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenant;
    private readonly IPushService _push;
    private readonly IPermissionsService _permissions;
    private readonly ILogger<DepensesService> _log;

    public DepensesService(AppDbContext db, ITenantContext tenant, IPushService push, IPermissionsService permissions, ILogger<DepensesService> log)
    {
        _db = db;
        _tenant = tenant;
        _push = push;
        _permissions = permissions;
        _log = log;
    }

    private Guid TenantId => _tenant.TenantId ?? throw new UnauthorizedAccessException("Entreprise non identifiée.");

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
                x.DateBesoin, x.Statut, x.DemandeurNom, x.DateDemande,
                NbPieces = x.Pieces.Count(p => !p.IsDeleted),
                AJustificatif = x.Pieces.Any(p => !p.IsDeleted && (p.Type == TypePieceDepense.Facture || p.Type == TypePieceDepense.Recu))
            })
            .ToListAsync(ct);

        var lignes = depenses.Select(x => Resume(x.Id, x.Numero, x.Objet, x.Categorie, x.Beneficiaire, x.MontantEstime, x.MontantAutorise,
            x.MontantPaye, x.DateBesoin, x.Statut, x.DemandeurNom, x.DateDemande, x.NbPieces, x.AJustificatif)).ToList();

        var debutMois = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);
        var visibles = Visibles(a);
        var payeCeMois = await _db.PaiementsDepense.AsNoTracking()
            .Where(p => p.DatePaiement >= debutMois && visibles.Any(x => x.Id == p.DepenseId))
            .SumAsync(p => (decimal?)p.Montant, ct) ?? 0;

        var categories = await _db.Depenses.AsNoTracking().Where(x => x.Categorie != null)
            .Select(x => x.Categorie!).Distinct().ToListAsync(ct);

        return new RegistreDepensesDto(lignes,
            lignes.Count(l => l.Statut == (int)StatutDepense.AValider), lignes.Where(l => l.Statut == (int)StatutDepense.AValider).Sum(l => l.MontantEstime),
            lignes.Count(l => l.Statut is (int)StatutDepense.APayer or (int)StatutDepense.PartiellementPayee),
            lignes.Where(l => l.Statut is (int)StatutDepense.APayer or (int)StatutDepense.PartiellementPayee).Sum(l => l.Solde),
            payeCeMois, lignes.Count(l => l.JustificatifManquant), a.VoitTout,
            CategoriesParDefaut.Union(categories, StringComparer.OrdinalIgnoreCase).ToList());
    }

    public async Task<DepenseDetailDto> DetailAsync(ActeurDepense a, Guid id, CancellationToken ct = default)
        => Detail(a, await ChargerAsync(a, id, ct));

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

        // Numéro BD-AAAA-001 par entreprise et par année ; nouvel essai si deux demandes arrivent en même temps
        for (var essai = 0; ; essai++)
        {
            d.Numero = await ProchainNumeroAsync(ct);
            if (essai == 0) _db.Depenses.Add(d);
            try { await _db.SaveChangesAsync(ct); break; }
            catch (DbUpdateException) when (essai < 3) { }
        }

        await NotifierAsync(Perm.DepensesValider, a, $"Dépense à valider : {d.Numero}",
            $"{d.Objet} · {d.MontantEstime:N0} · demandée par {a.Nom}", d, ct);
        return Detail(a, await ChargerAsync(a, d.Id, ct));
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
        await _db.SaveChangesAsync(ct);

        await NotifierAsync(Perm.DepensesValider, a, $"Dépense à valider : {d.Numero}",
            $"{d.Objet} · {d.MontantEstime:N0} · modifiée par {a.Nom}", d, ct);
        return Detail(a, d);
    }

    public async Task<DepenseDetailDto> AnnulerAsync(ActeurDepense a, Guid id, AnnulerDepenseRequest r, CancellationToken ct = default)
    {
        var d = await ChargerAsync(a, id, ct, suivi: true);
        Exiger(PeutAnnuler(a, d), "Cette demande ne peut pas être annulée.");
        d.Statut = StatutDepense.Annulee;
        Noter(d, a, "Demande annulée", Texte(r.Motif, 500));
        await _db.SaveChangesAsync(ct);
        return Detail(a, d);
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
        return Detail(a, d);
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

        var paiement = new PaiementDepense
        {
            TenantId = TenantId,
            DepenseId = d.Id,
            DatePaiement = r.DatePaiement,
            Montant = r.Montant,
            Mode = (ModePaiementDepense)r.Mode,
            Reference = Texte(r.Reference, 100),
            Note = Texte(r.Note, 300),
            SaisiParId = a.Id,
            SaisiParNom = a.Nom
        };
        d.Paiements.Add(paiement);
        _db.PaiementsDepense.Add(paiement);   // ajout explicite : la clé est déjà générée
        d.MontantPaye += r.Montant;
        d.Statut = d.MontantPaye >= d.MontantAutorise ? StatutDepense.Payee : StatutDepense.PartiellementPayee;
        Noter(d, a, d.Statut == StatutDepense.Payee ? "Payée" : "Acompte payé",
            $"{r.Montant:N0} · {LibelleMode((ModePaiementDepense)r.Mode)}" + (string.IsNullOrWhiteSpace(r.Reference) ? "" : $" · réf. {r.Reference.Trim()}"));
        await _db.SaveChangesAsync(ct);

        var titre = d.Statut == StatutDepense.Payee ? $"Dépense payée : {d.Numero}" : $"Acompte payé : {d.Numero}";
        var corps = $"{d.Objet} · {r.Montant:N0} payés par {a.Nom}" + (d.Statut == StatutDepense.Payee ? "" : $" · reste {d.MontantAutorise - d.MontantPaye:N0}");
        var destinataires = new HashSet<Guid> { d.DemandeurId };
        if (d.DecideurId is { } dec) destinataires.Add(dec);
        await EnvoyerAsync(destinataires, a, titre, corps, d, ct);
        return Detail(a, d);
    }

    public async Task<DepenseDetailDto> SupprimerPaiementAsync(ActeurDepense a, Guid id, Guid paiementId, CancellationToken ct = default)
    {
        var d = await ChargerAsync(a, id, ct, suivi: true);
        Exiger(a.PeutPayer && d.Statut != StatutDepense.Annulee, "Votre profil ne permet pas de corriger les paiements.");
        var p = d.Paiements.FirstOrDefault(x => x.Id == paiementId) ?? throw new KeyNotFoundException("Paiement introuvable.");

        p.IsDeleted = true;
        d.MontantPaye -= p.Montant;
        if (d.Statut is StatutDepense.Payee or StatutDepense.PartiellementPayee)
            d.Statut = d.MontantPaye <= 0 ? StatutDepense.APayer : StatutDepense.PartiellementPayee;
        Noter(d, a, "Paiement supprimé", $"{p.Montant:N0} du {p.DatePaiement:dd/MM/yyyy}");
        await _db.SaveChangesAsync(ct);
        return Detail(a, d);
    }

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
        return Detail(a, d);
    }

    public async Task<DepenseDetailDto> SupprimerPieceAsync(ActeurDepense a, Guid id, Guid pieceId, CancellationToken ct = default)
    {
        var d = await ChargerAsync(a, id, ct, suivi: true);
        Exiger(PeutAjouterPiece(a, d), "Vous ne pouvez pas retirer de pièce de cette demande.");
        var p = d.Pieces.FirstOrDefault(x => x.Id == pieceId) ?? throw new KeyNotFoundException("Pièce introuvable.");
        p.IsDeleted = true;
        Noter(d, a, "Pièce retirée", $"{LibellePiece(p.Type)} : {p.NomFichier}");
        await _db.SaveChangesAsync(ct);
        return Detail(a, d);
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
    {
        var e = new EvenementDepense { TenantId = TenantId, DepenseId = d.Id, Date = DateTime.UtcNow, Action = action, Par = a.Nom, Commentaire = commentaire };
        d.Evenements.Add(e);
        _db.EvenementsDepense.Add(e);   // ajout explicite : la clé est déjà générée, EF croirait à une mise à jour
    }

    private async Task<string> ProchainNumeroAsync(CancellationToken ct)
    {
        var prefixe = $"BD-{DateTime.UtcNow.Year}-";
        var numeros = await _db.Depenses.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.TenantId == TenantId && x.Numero.StartsWith(prefixe))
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
        decimal paye, DateTime? besoin, StatutDepense statut, string demandeur, DateTime date, int nbPieces, bool aJustificatif)
    {
        var reference = autorise ?? estime;
        var solde = statut is StatutDepense.Refusee or StatutDepense.Annulee ? 0 : Math.Max(0, reference - paye);
        var manquant = statut is StatutDepense.Payee or StatutDepense.PartiellementPayee && !aJustificatif;
        var retard = besoin is { } b && b.Date < DateTime.UtcNow.Date
                     && statut is StatutDepense.AValider or StatutDepense.APayer or StatutDepense.PartiellementPayee;
        return new DepenseResumeDto(id, numero, objet, categorie, beneficiaire, estime, autorise, paye, solde, besoin,
            (int)statut, LibelleStatut(statut), demandeur, date, nbPieces, manquant, retard);
    }

    private static DepenseDetailDto Detail(ActeurDepense a, Depense d)
    {
        var pieces = d.Pieces.Where(p => !p.IsDeleted).ToList();
        var resume = Resume(d.Id, d.Numero, d.Objet, d.Categorie, d.Beneficiaire, d.MontantEstime, d.MontantAutorise, d.MontantPaye,
            d.DateBesoin, d.Statut, d.DemandeurNom, d.DateDemande, pieces.Count,
            pieces.Any(p => p.Type is TypePieceDepense.Facture or TypePieceDepense.Recu));
        return new DepenseDetailDto(resume, d.Description, d.DemandeurId, d.DecideurNom, d.DateDecision, d.CommentaireDecision,
            d.Paiements.Where(p => !p.IsDeleted).OrderBy(p => p.DatePaiement)
                .Select(p => new PaiementDepenseDto(p.Id, p.DatePaiement, p.Montant, (int)p.Mode, LibelleMode(p.Mode), p.Reference, p.Note, p.SaisiParNom)).ToList(),
            pieces.OrderBy(p => p.CreatedAt)
                .Select(p => new PieceDepenseDto(p.Id, (int)p.Type, LibellePiece(p.Type), p.NomFichier, p.TypeMime, p.Taille, p.AjouteParNom, p.CreatedAt)).ToList(),
            d.Evenements.OrderByDescending(e => e.Date).Select(e => new EvenementDepenseDto(e.Date, e.Action, e.Par, e.Commentaire)).ToList(),
            new ActionsDepenseDto(PeutModifier(a, d), PeutDecider(a, d), PeutPayer(a, d), PeutAnnuler(a, d), PeutAjouterPiece(a, d),
                a.PeutPayer && d.Statut != StatutDepense.Annulee && d.Paiements.Any(p => !p.IsDeleted)));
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
