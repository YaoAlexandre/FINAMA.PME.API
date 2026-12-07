using System.Security.Claims;
using Finama.API.Exports;
using Finama.API.Services;
using Finama.Core.DTOs;
using Finama.Core.Entities;
using Finama.Infrastructure.Data;
using Finama.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Controllers;

/// <summary>
/// Demandes de dépense : registre, bon détaillé, décision de la direction, paiements, justificatifs et export.
/// Les droits fins (demander / valider / payer) sont vérifiés par le service selon l'utilisateur connecté.
/// </summary>
[ApiController]
[Route("api/depenses")]
[Authorize]
public class DepensesController : ControllerBase
{
    private readonly IDepensesService _service;
    private readonly IPermissionsService _permissions;
    private readonly AppDbContext _db;
    private readonly ITenantContext _tenant;

    public DepensesController(IDepensesService service, IPermissionsService permissions, AppDbContext db, ITenantContext tenant)
    {
        _service = service;
        _permissions = permissions;
        _db = db;
        _tenant = tenant;
    }

    [HttpGet("registre")]
    public async Task<IActionResult> Registre([FromQuery] DateTime? du, [FromQuery] DateTime? au, CancellationToken ct)
        => Ok(await _service.RegistreAsync(await ActeurAsync(), du, au, ct));

    /// <summary>Seuil de validation automatique (0 = la direction valide tout).</summary>
    [HttpGet("parametres")]
    public async Task<IActionResult> Parametres(CancellationToken ct)
        => Ok(await _service.ParametresAsync(await ActeurAsync(), ct));

    [HttpPut("parametres")]
    public async Task<IActionResult> EnregistrerParametres([FromBody] ParametresDepensesDto r, CancellationToken ct)
        => Ok(await _service.EnregistrerParametresAsync(await ActeurAsync(), r, ct));

    /// <summary>Caisses ouvertes (module Commerce) d'où sortir des espèces pour payer.</summary>
    [HttpGet("caisses")]
    public async Task<IActionResult> Caisses(CancellationToken ct)
        => Ok(await _service.CaissesOuvertesAsync(await ActeurAsync(), ct));

    /// <summary>Budgets du mois par catégorie (engagé, payé, en attente) et compte de charge.</summary>
    [HttpGet("budgets")]
    public async Task<IActionResult> Budgets([FromQuery] int? annee, [FromQuery] int? mois, CancellationToken ct)
        => Ok(await _service.BudgetsAsync(await ActeurAsync(), annee, mois, ct));

    [HttpPut("budgets")]
    public async Task<IActionResult> EnregistrerBudgets([FromBody] List<SaveCategorieDepenseRequest> r, CancellationToken ct)
        => Ok(await _service.EnregistrerCategoriesAsync(await ActeurAsync(), r, ct));

    [HttpGet("recurrentes")]
    public async Task<IActionResult> Recurrentes(CancellationToken ct)
        => Ok(await _service.RecurrentesAsync(await ActeurAsync(), ct));

    [HttpPost("recurrentes")]
    public async Task<IActionResult> CreerRecurrente([FromBody] SaveDepenseRecurrenteRequest r, CancellationToken ct)
        => Ok(await _service.CreerRecurrenteAsync(await ActeurAsync(), r, ct));

    [HttpPut("recurrentes/{id:guid}")]
    public async Task<IActionResult> ModifierRecurrente(Guid id, [FromBody] SaveDepenseRecurrenteRequest r, CancellationToken ct)
        => Ok(await _service.ModifierRecurrenteAsync(await ActeurAsync(), id, r, ct));

    [HttpDelete("recurrentes/{id:guid}")]
    public async Task<IActionResult> SupprimerRecurrente(Guid id, CancellationToken ct)
    {
        await _service.SupprimerRecurrenteAsync(await ActeurAsync(), id, ct);
        return NoContent();
    }

    /// <summary>Crée tout de suite la demande de la prochaine échéance.</summary>
    [HttpPost("recurrentes/{id:guid}/generer")]
    public async Task<IActionResult> GenererRecurrente(Guid id, CancellationToken ct)
        => Ok(await _service.GenererRecurrenteAsync(await ActeurAsync(), id, ct));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Detail(Guid id, CancellationToken ct)
        => Ok(await _service.DetailAsync(await ActeurAsync(), id, ct));

    [HttpPost]
    public async Task<IActionResult> Creer([FromBody] SaveDepenseRequest r, CancellationToken ct)
        => Ok(await _service.CreerAsync(await ActeurAsync(), r, ct));

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Modifier(Guid id, [FromBody] SaveDepenseRequest r, CancellationToken ct)
        => Ok(await _service.ModifierAsync(await ActeurAsync(), id, r, ct));

    [HttpPost("{id:guid}/decision")]
    public async Task<IActionResult> Decider(Guid id, [FromBody] DecisionDepenseRequest r, CancellationToken ct)
        => Ok(await _service.DeciderAsync(await ActeurAsync(), id, r, ct));

    [HttpPost("{id:guid}/paiements")]
    public async Task<IActionResult> Payer(Guid id, [FromBody] PaiementDepenseRequest r, CancellationToken ct)
        => Ok(await _service.PayerAsync(await ActeurAsync(), id, r, ct));

    [HttpDelete("{id:guid}/paiements/{paiementId:guid}")]
    public async Task<IActionResult> SupprimerPaiement(Guid id, Guid paiementId, CancellationToken ct)
        => Ok(await _service.SupprimerPaiementAsync(await ActeurAsync(), id, paiementId, ct));

    [HttpPost("{id:guid}/annuler")]
    public async Task<IActionResult> Annuler(Guid id, [FromBody] AnnulerDepenseRequest r, CancellationToken ct)
        => Ok(await _service.AnnulerAsync(await ActeurAsync(), id, r, ct));

    /// <summary>Ajoute un justificatif (photo ou PDF, 5 Mo max).</summary>
    [HttpPost("{id:guid}/pieces")]
    [RequestSizeLimit(DepensesService.TaillePieceMax + 64 * 1024)]
    public async Task<IActionResult> AjouterPiece(Guid id, [FromForm] IFormFile fichier, [FromForm] int type, CancellationToken ct)
    {
        if (fichier is null || fichier.Length == 0) throw new InvalidOperationException("Aucun fichier reçu.");
        if (fichier.Length > DepensesService.TaillePieceMax) throw new InvalidOperationException("Le fichier dépasse 5 Mo.");
        if (!Enum.IsDefined(typeof(TypePieceDepense), type)) throw new InvalidOperationException("Type de justificatif inconnu.");

        using var ms = new MemoryStream();
        await fichier.CopyToAsync(ms, ct);
        return Ok(await _service.AjouterPieceAsync(await ActeurAsync(), id, (TypePieceDepense)type,
            Path.GetFileName(fichier.FileName), fichier.ContentType ?? "application/octet-stream", ms.ToArray(), ct));
    }

    [HttpGet("{id:guid}/pieces/{pieceId:guid}")]
    public async Task<IActionResult> Piece(Guid id, Guid pieceId, CancellationToken ct)
    {
        var p = await _service.PieceAsync(await ActeurAsync(), id, pieceId, ct);
        return File(p.Contenu, p.TypeMime, p.NomFichier);
    }

    [HttpDelete("{id:guid}/pieces/{pieceId:guid}")]
    public async Task<IActionResult> SupprimerPiece(Guid id, Guid pieceId, CancellationToken ct)
        => Ok(await _service.SupprimerPieceAsync(await ActeurAsync(), id, pieceId, ct));

    /// <summary>Registre et paiements de la période, en Excel (par défaut) ou PDF (?format=pdf).</summary>
    [HttpGet("export")]
    public async Task<IActionResult> Export([FromQuery] DateTime? du, [FromQuery] DateTime? au, [FromQuery] string? format, CancellationToken ct)
    {
        var a = await ActeurAsync();
        var debut = (du ?? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)).Date;
        var fin = (au ?? DateTime.Today).Date;
        if (fin < debut) (debut, fin) = (fin, debut);

        var registre = await _service.RegistreAsync(a, debut, fin, ct);
        var lignes = registre.Lignes.Where(l => l.DateDemande.Date >= debut && l.DateDemande.Date <= fin).ToList();
        var ids = registre.Lignes.Select(l => l.Id).ToList();

        var paiements = await _db.PaiementsDepense.AsNoTracking()
            .Where(p => ids.Contains(p.DepenseId) && p.DatePaiement >= debut && p.DatePaiement < fin.AddDays(1))
            .OrderBy(p => p.DatePaiement)
            .Select(p => new { p.DatePaiement, p.Depense!.Numero, p.Depense.Objet, p.Depense.Beneficiaire, p.Montant, p.Mode, p.Reference, p.SaisiParNom, p.CaisseLibelle, p.EcritureReference })
            .ToListAsync(ct);

        var (nom, logo) = await LogoHelper.EnteteAsync(_db, _tenant.TenantId);
        using var xl = Editions.Creer(format, nom, logo);
        var periode = $"Du {debut:dd/MM/yyyy} au {fin:dd/MM/yyyy}";

        var f = xl.AjouterFeuille("Registre", "Registre des dépenses", periode,
        [
            new("N° bon", 14), new("Date", 11, FormatColonne.Date), new("Objet", 32), new("Catégorie", 16), new("Bénéficiaire", 22),
            new("Demandé par", 20), new("Estimé", 13, FormatColonne.Montant), new("Autorisé", 13, FormatColonne.Montant),
            new("Payé", 13, FormatColonne.Montant), new("Reste", 13, FormatColonne.Montant), new("Statut", 18), new("Justificatif", 12), new("Origine", 12),
        ]);
        foreach (var l in lignes)
            f.AjouterLigne(l.Numero, l.DateDemande, l.Objet, l.Categorie, l.Beneficiaire, l.DemandeurNom,
                           l.MontantEstime, l.MontantAutorise, l.MontantPaye, l.Solde, l.StatutLibelle,
                           l.JustificatifManquant ? "Manquant" : l.NbPieces > 0 ? "Oui" : "", l.Recurrente ? "Récurrente" : "");
        f.AjouterTotalFormule("TOTAL", 7, 8, 9, 10);
        f.AjouterNote("Les demandes refusées, reportées ou annulées restent listées pour la traçabilité. Origine « Récurrente » : demande créée automatiquement (loyer, électricité…).");
        f.Terminer();

        var fp = xl.AjouterFeuille("Paiements", "Paiements des dépenses", periode,
        [
            new("Date", 11, FormatColonne.Date), new("N° bon", 14), new("Objet", 32), new("Bénéficiaire", 22),
            new("Montant", 14, FormatColonne.Montant), new("Mode", 14), new("Référence", 20), new("Saisi par", 20), new("Caisse", 14), new("Écriture", 18),
        ]);
        foreach (var p in paiements)
            fp.AjouterLigne(p.DatePaiement, p.Numero, p.Objet, p.Beneficiaire, p.Montant,
                            DepensesService.LibelleMode(p.Mode), p.Reference, p.SaisiParNom, p.CaisseLibelle, p.EcritureReference);
        fp.AjouterTotalFormule("TOTAL", 5);
        fp.Terminer(filtres: false);

        // Budgets : un bloc par mois de la période (12 au plus), pour la direction et les personnes qui paient
        if (a.VoitTout || a.PeutRegler)
        {
            var fb = xl.AjouterFeuille("Budgets", "Budgets des dépenses", periode,
            [
                new("Catégorie", 28), new("Budget", 14, FormatColonne.Montant), new("Engagé", 14, FormatColonne.Montant),
                new("En attente", 14, FormatColonne.Montant), new("Payé", 14, FormatColonne.Montant),
                new("Reste", 14, FormatColonne.Montant), new("Utilisé", 10),
            ]);
            var fr = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
            for (var m = new DateTime(debut.Year, debut.Month, 1); m <= fin && m < new DateTime(debut.Year, debut.Month, 1).AddMonths(12); m = m.AddMonths(1))
            {
                var budgets = await _service.BudgetsAsync(a, m.Year, m.Month, ct);
                var actives = budgets.Categories.Where(c => c.BudgetMensuel is not null || c.Engage + c.EnAttente + c.Paye > 0).ToList();
                fb.AjouterSection(m.ToString("MMMM yyyy", fr).ToUpper(fr));
                if (actives.Count == 0) { fb.AjouterLigne("Aucun budget ni dépense ce mois"); continue; }
                foreach (var c in actives)
                    fb.AjouterLigne(c.Categorie, c.BudgetMensuel, c.Engage, c.EnAttente, c.Paye, c.Reste,
                        c.Pourcentage is { } p ? $"{p} %{(p > 100 ? " (dépassé)" : "")}" : "");
            }
            fb.AjouterNote("Engagé : dépenses validées demandées dans le mois. En attente : demandes pas encore validées.");
            fb.Terminer(filtres: false);
        }

        return File(xl.Generer(), xl.TypeMime, $"Depenses_{debut:yyyy-MM-dd}_{fin:yyyy-MM-dd}.{xl.Extension}");
    }

    /// <summary>Identité, nom et droits de l'utilisateur connecté ; 403 s'il n'a aucun droit sur les dépenses.</summary>
    private async Task<ActeurDepense> ActeurAsync()
    {
        var id = Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value, out var g)
            ? g : throw new UnauthorizedAccessException("Utilisateur non identifié.");
        var droits = await _permissions.DeAsync(User);
        var a = new ActeurDepense(id, "", droits);
        if (!a.PeutDemander && !a.VoitTout)
            throw new InvalidOperationException("Votre profil ne donne pas accès aux dépenses.");

        var u = await _db.Utilisateurs.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new { x.Prenom, x.Nom }).FirstOrDefaultAsync();
        var nom = u is null ? (User.Identity?.Name ?? "Utilisateur") : $"{u.Prenom} {u.Nom}".Trim();
        return a with { Nom = nom };
    }
}
