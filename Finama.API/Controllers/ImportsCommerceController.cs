using System.Security.Claims;
using ClosedXML.Excel;
using Finama.API.Imports;
using Finama.Commerce.Application.Common;
using Finama.Commerce.Core.Domain;
using Finama.Commerce.Core.DTOs;
using Finama.Commerce.Infrastructure.Persistence;
using Finama.Commerce.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Controllers;

/// <summary>
/// Import depuis Excel : clients, puis articles avec leur stock de départ.
///  1. POST …/import (fichier) : lecture et vérification ; chaque ligne revient avec ses valeurs, rien n'est enregistré.
///  2. POST …/import/lignes (JSON) : les lignes vérifiées à l'écran (corrigées, certaines exclues) sont revérifiées
///     (confirmer=false) ou enregistrées (confirmer=true). Chaque enregistrement est noté dans l'historique.
/// Droits (PermissionsCommerceMiddleware) : clients → « Importer des clients » (clients.importer) ou admin.parametres ; stock → gérer le stock.
/// </summary>
[Authorize]
[ApiController]
public class ImportsCommerceController : ControllerBase
{
    private const string TypeXlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const int LongueurValeurMax = 1000;

    private readonly CommerceDbContext _db;
    private readonly IClientService _clients;
    private readonly IStockService _stock;
    private readonly ILogger<ImportsCommerceController> _log;

    public ImportsCommerceController(CommerceDbContext db, IClientService clients, IStockService stock, ILogger<ImportsCommerceController> log)
    {
        _db = db;
        _clients = clients;
        _stock = stock;
        _log = log;
    }

    // ═══════════════════════════ CLIENTS ═══════════════════════════

    private static readonly Dictionary<string, string[]> ChampsClients = new()
    {
        ["nom"] = ["Nom & Prénom", "Nom et prénom", "Nom prénom", "Nom prénoms", "Nom", "Client", "Nom du client", "Nom complet", "Prénom et nom", "Clients",
                  "Nom et prénoms", "Noms et prénoms", "Nom & Prénoms", "Noms", "Nom client", "Nom de la cliente", "Cliente", "Clientes",
                  "Nom et prénom du client", "Nom et prénoms du client", "Prénoms et nom", "Identité", "Nom du contact"],
        ["telephone"] = ["Téléphone", "Tel", "Tél", "Numéro", "Numéro de téléphone", "N° téléphone", "Contact", "Portable", "Mobile", "Cellulaire", "Téléphones", "Numéro de tel", "Numéro tel", "N° de téléphone", "Tel client", "Téléphone client", "Contacts", "Numéro client", "Contact client"],
        ["telephone2"] = ["Téléphone 2", "Tel 2", "Tél 2", "Téléphone2", "Tel2", "Autre téléphone", "Autre numéro", "Deuxième numéro", "2e numéro", "Numéro 2",
                         "Second numéro", "Contact 2", "Portable 2", "Mobile 2", "Whatsapp", "Numéro WhatsApp", "Fixe", "Téléphone fixe"],
        ["canal"] = ["Canal", "Canal de contact", "Moyen de contact", "Source", "Réseau"],
        ["adresse"] = ["Adresse", "Adresses", "Quartier", "Localisation", "Lieu", "Commune", "Ville", "Adresse de livraison", "Lieu de livraison", "Zone", "Zone de livraison", "Lieu d'habitation", "Domicile", "Quartier / Commune", "Commune / Quartier", "Adresse client"],
        ["commentaire"] = ["Commentaire", "Commentaires", "Note", "Notes", "Remarque", "Remarques", "Observation", "Observations"],
        ["email"] = ["E-mail", "Email", "Mail", "Courriel", "Adresse e-mail"],
    };

    private static readonly List<ChampImportDto> ColonnesClients =
    [
        new("nom", "Nom & Prénom", Obligatoire: true), new("telephone", "Téléphone"), new("telephone2", "Téléphone 2"), new("canal", "Canal"),
        new("adresse", "Adresse"), new("commentaire", "Commentaire"), new("email", "E-mail"),
    ];

    [HttpGet("api/commerce/clients/import/modele")]
    public IActionResult ModeleClients()
    {
        using var xl = new XLWorkbook();
        var f = xl.AddWorksheet("Clients");
        string[] entetes = ["Nom & Prénom", "Téléphone", "Téléphone 2", "Canal", "Adresse", "Commentaires", "E-mail"];
        double[] largeurs = [30, 16, 16, 14, 32, 40, 28];
        EcrireEntetes(f, entetes, largeurs);
        f.Column(2).Style.NumberFormat.Format = "@";   // téléphones en texte : le 0 du début est gardé
        f.Column(3).Style.NumberFormat.Format = "@";
        f.Cell(1, 1).GetComment().AddText("Obligatoire. Les autres colonnes sont facultatives.");
        f.Cell(1, 2).GetComment().AddText("Gardez le 0 du début, ex. 0709336832 ou +225 07 09 33 68 32.");
        f.Cell(1, 3).GetComment().AddText("Facultatif : deuxième numéro du client.");
        f.Cell(1, 4).GetComment().AddText("WhatsApp, Appel, SMS, Facebook, Instagram, Boutique…");

        var aide = xl.AddWorksheet("Mode d'emploi");
        aide.Cell(1, 1).Value = "Importer vos clients dans Finama";
        aide.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(14);
        string[] lignes =
        [
            "1. Remplissez la feuille « Clients » : une ligne par client, à partir de la ligne 2.",
            "2. Seul « Nom & Prénom » est obligatoire.",
            "3. Dans Finama : Clients → Importer, choisissez ce fichier.",
            "4. Vérifiez les lignes à l'écran : vous pouvez les corriger ou en décocher, puis enregistrez.",
            "5. Un client déjà enregistré avec le même téléphone est ignoré (pas de doublon) ; s'il n'avait pas de 2e numéro, celui du fichier est ajouté.",
            "6. Deux numéros dans la même case (ex. 0700000001 / 0500000002) : le second va dans « Téléphone 2 ».",
            "",
            "Exemple :",
        ];
        for (var i = 0; i < lignes.Length; i++) aide.Cell(i + 3, 1).Value = lignes[i];
        var ex = 3 + lignes.Length;
        for (var c = 0; c < entetes.Length; c++) aide.Cell(ex, c + 1).Value = entetes[c];
        aide.Row(ex).Style.Font.SetBold();
        aide.Cell(ex + 1, 1).Value = "Madame Exemple Awa";
        aide.Cell(ex + 1, 2).Value = "0700000001";
        aide.Cell(ex + 1, 3).Value = "0500000002";
        aide.Cell(ex + 1, 4).Value = "WhatsApp";
        aide.Cell(ex + 1, 5).Value = "Cocody - Angré";
        aide.Cell(ex + 1, 6).Value = "Préfère être livrée le soir";
        aide.Range(ex + 1, 1, ex + 1, entetes.Length).Style.Font.SetFontColor(XLColor.Gray).Font.SetItalic();
        aide.Column(1).Width = 34;
        for (var c = 2; c <= entetes.Length; c++) aide.Column(c).Width = largeurs[c - 1];

        return Fichier(xl, "Modele_import_clients.xlsx");
    }

    /// <summary>Lecture du fichier et vérification : rien n'est enregistré.</summary>
    [HttpPost("api/commerce/clients/import")]
    [RequestSizeLimit(LecteurExcel.TailleMax + 100_000)]
    public async Task<IActionResult> LireClients(IFormFile? fichier, CancellationToken ct)
    {
        if (Verifier(fichier) is { } refus) return refus;
        try
        {
            await using var flux = fichier!.OpenReadStream();
            var lecteur = LecteurExcel.Ouvrir(flux, ChampsClients, "nom", "Nom & Prénom");
            var lignes = LireLignes(lecteur, ChampsClients.Keys, remplirFusions: true);   // nom fusionné sur plusieurs lignes
            if (lignes.Count == 0) return UnprocessableEntity(new { message = "Aucune ligne à importer sous les en-têtes." });
            var analyse = await AnalyserClientsAsync(lignes, lecteur.EntetesTrouves.Values.ToList(), fichier.FileName, false, 0, ct);
            return Ok(analyse with { Avertissement = lecteur.Avertissement("Nom & Prénom"), Feuilles = lecteur.FeuillesLues.ToList() });
        }
        catch (InvalidDataException ex) { return UnprocessableEntity(new { message = ex.Message }); }
    }

    /// <summary>Lignes vérifiées à l'écran : nouvelle vérification (confirmer=false) ou enregistrement.</summary>
    [HttpPost("api/commerce/clients/import/lignes")]
    public async Task<IActionResult> ImporterClients([FromBody] ImportLignesRequest requete, [FromQuery] bool confirmer, CancellationToken ct)
    {
        if (VerifierLignes(requete, ChampsClients.Keys) is { } refus) return refus;
        var lignes = Nettoyer(requete.Lignes, ChampsClients.Keys);
        var colonnes = ColonnesClients.Select(c => c.Libelle).ToList();
        var resultat = await AnalyserClientsAsync(lignes, colonnes, requete.NomFichier, confirmer, requete.NbExclues, ct);

        if (confirmer)
            await NoterAsync("Clients", requete.NomFichier, resultat,
                requete.NbExclues > 0 ? $"{requete.NbExclues} ligne(s) exclue(s) avant l'enregistrement" : null, ct);
        return Ok(resultat);
    }

    [HttpGet("api/commerce/clients/import/historique")]
    public Task<List<ImportHistoriqueDto>> HistoriqueClients(CancellationToken ct) => HistoriqueAsync("Clients", ct);

    private async Task<ResultatImportDto> AnalyserClientsAsync(List<LigneSaisieImport> lignes, List<string> colonnes, string? nomFichier,
        bool confirmer, int nbExclues, CancellationToken ct)
    {
        var clients = lignes.Select(l => new LigneClientImport(l.Ligne, V(l, "nom"), V(l, "telephone"), V(l, "canal"),
            V(l, "adresse"), V(l, "commentaire"), V(l, "email"), V(l, "telephone2"))).ToList();
        var resultat = await _clients.ImporterAsync(clients, colonnes, confirmer, ct);

        var valeurs = lignes.ToDictionary(l => l.Ligne, l => l.Valeurs);
        return resultat with
        {
            Lignes = resultat.Lignes.Select(r => r with { Valeurs = valeurs.GetValueOrDefault(r.Ligne) }).ToList(),
            Champs = ColonnesClients,
            NomFichier = nomFichier
        };
    }

    // ═══════════════════════════ ARTICLES ET STOCK ═══════════════════════════

    private static readonly Dictionary<string, string[]> ChampsStock = new()
    {
        ["designation"] = ["Désignation", "Désignation de l'article", "Article", "Articles", "Libellé", "Produit", "Produits", "Nom de l'article", "Nom du produit", "Nom"],
        ["prixvente"] = ["Prix de vente", "Prix vente", "Prix de vente TTC", "Prix TTC", "Prix", "PV", "Prix unitaire", "Prix de vente (FCFA)"],
        ["quantite"] = ["Quantité", "Quantité en stock", "Qté", "Qte", "Stock", "Stock actuel", "Quantités", "Nombre"],
        ["prixachat"] = ["Prix d'achat", "Prix achat", "PA", "Coût", "Coût unitaire", "Prix de revient", "Coût d'achat", "Prix d'achat (FCFA)"],
        ["categorie"] = ["Catégorie", "Famille", "Rayon", "Type", "Catégories"],
        ["reference"] = ["Référence", "Réf", "Ref", "SKU", "Code article", "Code"],
        ["codebarres"] = ["Code-barres", "Code barres", "Code barre", "EAN", "Gencod"],
        ["seuil"] = ["Seuil d'alerte", "Seuil", "Alerte", "Stock minimum", "Stock mini", "Seuil de réapprovisionnement"],
    };

    private static readonly List<ChampImportDto> ColonnesStock =
    [
        new("designation", "Désignation", Obligatoire: true), new("prixvente", "Prix de vente", Obligatoire: true, Nombre: true),
        new("quantite", "Quantité", Nombre: true), new("prixachat", "Prix d'achat", Nombre: true), new("categorie", "Catégorie"),
        new("reference", "Référence"), new("codebarres", "Code-barres"), new("seuil", "Seuil d'alerte", Nombre: true),
    ];

    [HttpGet("api/commerce/stock/import/modele")]
    public IActionResult ModeleStock()
    {
        using var xl = new XLWorkbook();
        var f = xl.AddWorksheet("Articles");
        string[] entetes = ["Désignation", "Prix de vente", "Quantité", "Prix d'achat", "Catégorie", "Référence", "Code-barres", "Seuil d'alerte"];
        double[] largeurs = [34, 15, 12, 15, 20, 16, 18, 14];
        EcrireEntetes(f, entetes, largeurs);
        foreach (var c in new[] { 2, 4 }) f.Column(c).Style.NumberFormat.Format = "#,##0";
        f.Column(7).Style.NumberFormat.Format = "@";   // code-barres en texte (sinon Excel l'abîme : 6,1E+12)
        f.Cell(1, 1).GetComment().AddText("Obligatoire : nom de l'article.");
        f.Cell(1, 2).GetComment().AddText("Obligatoire pour un nouvel article : prix de vente TTC, sans le symbole de la devise.");
        f.Cell(1, 3).GetComment().AddText("Quantité en stock aujourd'hui (nombre entier). 0 ou vide : l'article est créé sans stock.");
        f.Cell(1, 4).GetComment().AddText("Facultatif, mais utile pour calculer vos marges.");
        f.Cell(1, 5).GetComment().AddText("Facultatif : créée automatiquement si elle n'existe pas.");
        f.Cell(1, 6).GetComment().AddText("Facultatif : laissée vide, Finama en crée une.");

        var aide = xl.AddWorksheet("Mode d'emploi");
        aide.Cell(1, 1).Value = "Importer vos articles et votre stock dans Finama";
        aide.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(14);
        string[] lignes =
        [
            "1. Remplissez la feuille « Articles » : une ligne par article, à partir de la ligne 2.",
            "2. Obligatoires : Désignation et Prix de vente. La quantité est le stock d'aujourd'hui.",
            "3. Dans Finama : Stocks → Importer, choisissez le magasin puis ce fichier.",
            "4. Vérifiez les lignes à l'écran : vous pouvez les corriger ou en décocher, puis enregistrez.",
            "5. Un article déjà présent (même référence, code-barres ou désignation) est ignoré,",
            "   sauf si vous choisissez « ajouter la quantité au stock ».",
            "6. Les articles suivis par lots (péremption) se saisissent ensuite dans Stocks → Entrée de stock.",
            "",
            "Exemple :",
        ];
        for (var i = 0; i < lignes.Length; i++) aide.Cell(i + 3, 1).Value = lignes[i];
        var ex = 3 + lignes.Length;
        for (var c = 0; c < entetes.Length; c++) aide.Cell(ex, c + 1).Value = entetes[c];
        aide.Row(ex).Style.Font.SetBold();
        object[] exemple = ["Robe wax taille M", 15000, 12, 9000, "Robes", "", "", 3];
        for (var c = 0; c < exemple.Length; c++) aide.Cell(ex + 1, c + 1).Value = XLCellValue.FromObject(exemple[c]);
        aide.Range(ex + 1, 1, ex + 1, entetes.Length).Style.Font.SetFontColor(XLColor.Gray).Font.SetItalic();
        aide.Column(1).Width = 40;
        for (var c = 2; c <= entetes.Length; c++) aide.Column(c).Width = largeurs[c - 1];

        return Fichier(xl, "Modele_import_stock.xlsx");
    }

    /// <summary>Lecture du fichier et vérification : rien n'est enregistré.</summary>
    [HttpPost("api/commerce/stock/import")]
    [RequestSizeLimit(LecteurExcel.TailleMax + 100_000)]
    public async Task<IActionResult> LireStock(IFormFile? fichier, [FromQuery] Guid? magasinId, [FromQuery] string? existants, CancellationToken ct)
    {
        if (Verifier(fichier) is { } refus) return refus;
        try
        {
            await using var flux = fichier!.OpenReadStream();
            var lecteur = LecteurExcel.Ouvrir(flux, ChampsStock, "designation", "Désignation");
            if (!lecteur.A("prixvente"))
                return UnprocessableEntity(new { message = "Colonne « Prix de vente » introuvable. Téléchargez le modèle Excel ou renommez l'en-tête de la colonne." });
            var lignes = LireLignes(lecteur, ChampsStock.Keys);
            if (lignes.Count == 0) return UnprocessableEntity(new { message = "Aucune ligne à importer sous les en-têtes." });
            return await AnalyserStockAsync(lignes, lecteur.EntetesTrouves.Values.ToList(), fichier.FileName, magasinId, existants, false, 0, ct, lecteur);
        }
        catch (InvalidDataException ex) { return UnprocessableEntity(new { message = ex.Message }); }
    }

    /// <summary>
    /// Lignes vérifiées à l'écran : nouvelle vérification (confirmer=false) ou enregistrement.
    /// existants : « ignorer » (par défaut) ou « ajouter » (la quantité s'ajoute au stock de l'article déjà présent).
    /// </summary>
    [HttpPost("api/commerce/stock/import/lignes")]
    public async Task<IActionResult> ImporterStock([FromBody] ImportLignesRequest requete, [FromQuery] Guid? magasinId, [FromQuery] string? existants,
        [FromQuery] bool confirmer, CancellationToken ct)
    {
        if (VerifierLignes(requete, ChampsStock.Keys) is { } refus) return refus;
        var lignes = Nettoyer(requete.Lignes, ChampsStock.Keys);
        return await AnalyserStockAsync(lignes, ColonnesStock.Select(c => c.Libelle).ToList(), requete.NomFichier, magasinId, existants,
            confirmer, requete.NbExclues, ct);
    }

    [HttpGet("api/commerce/stock/import/historique")]
    public Task<List<ImportHistoriqueDto>> HistoriqueStock(CancellationToken ct) => HistoriqueAsync("Stock", ct);

    private sealed record LigneStock(int Ligne, string Designation, decimal? PrixVente, decimal Quantite, decimal? PrixAchat,
        string? Categorie, string? Reference, string? CodeBarres, decimal? Seuil);

    private async Task<IActionResult> AnalyserStockAsync(List<LigneSaisieImport> saisies, List<string> colonnes, string? nomFichier,
        Guid? magasinId, string? existants, bool confirmer, int nbExclues, CancellationToken ct, LecteurExcel? lecteur = null)
    {
        var ajouter = string.Equals(existants, "ajouter", StringComparison.OrdinalIgnoreCase);

        // Magasin : celui choisi, sinon le principal
        var magasin = magasinId is { } mid && mid != Guid.Empty
            ? await _db.Magasins.FirstOrDefaultAsync(m => m.Id == mid, ct)
            : await _db.Magasins.Where(m => m.EstActif).OrderByDescending(m => m.EstPrincipal).ThenBy(m => m.Nom).FirstOrDefaultAsync(ct);
        if (magasin is null) return UnprocessableEntity(new { message = "Aucun magasin : créez d'abord votre magasin (Stocks → Magasins & dépôts)." });
        if (!magasin.EstActif) return UnprocessableEntity(new { message = $"Le magasin « {magasin.Nom} » est désactivé." });

        var resultat = new List<LigneImportDto>();
        var lignes = new List<LigneStock>();
        foreach (var s in saisies)
        {
            var designation = V(s, "designation") ?? "";
            try
            {
                lignes.Add(new LigneStock(s.Ligne, designation,
                    LecteurExcel.LireNombre(V(s, "prixvente"), "Prix de vente"),
                    LecteurExcel.LireNombre(V(s, "quantite"), "Quantité") ?? 0,
                    LecteurExcel.LireNombre(V(s, "prixachat"), "Prix d'achat"),
                    V(s, "categorie"), V(s, "reference"), V(s, "codebarres"),
                    LecteurExcel.LireNombre(V(s, "seuil"), "Seuil d'alerte")));
            }
            catch (FormatException ex)
            {
                resultat.Add(new LigneImportDto(s.Ligne, "erreur", designation.Length > 0 ? designation : "(sans désignation)", null, ex.Message));
            }
        }

        // Articles déjà dans Finama : par référence, puis code-barres, puis désignation
        var produits = await _db.Produits.AsNoTracking()
            .Select(p => new { p.Id, p.Reference, p.Libelle, p.Type, p.SuiviLots, p.EstActif }).ToListAsync(ct);
        var parReference = produits.GroupBy(p => p.Reference.Trim().ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First());
        var parLibelle = produits.GroupBy(p => p.Libelle.Trim().ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First());
        var codes = await _db.CodesBarres.AsNoTracking().Select(c => new { c.Code, c.ProduitId }).ToListAsync(ct);
        var parCode = codes.GroupBy(c => c.Code).ToDictionary(g => g.Key, g => g.First().ProduitId);
        var parId = produits.ToDictionary(p => p.Id);

        var designationsFichier = new HashSet<string>();
        var referencesFichier = new HashSet<string>();
        var codesFichier = new HashSet<string>();
        var nouveaux = new List<(int Ligne, LigneStock L)>();
        var ajouts = new List<(int Ligne, LigneStock L, Guid ProduitId)>();

        foreach (var l in lignes)
        {
            var details = Details(l);
            string? erreur = null;
            if (l.Designation.Length < 2) erreur = "Désignation obligatoire (2 caractères au moins).";
            else if (l.Designation.Length > 200) erreur = "Désignation : 200 caractères au maximum.";
            else if (l.Quantite < 0) erreur = "La quantité ne peut pas être négative.";
            else if (l.Quantite != Math.Floor(l.Quantite)) erreur = "Quantité entière attendue (les articles importés se vendent à l'unité).";
            else if (l.PrixAchat is < 0 || l.Seuil is < 0 || l.PrixVente is < 0) erreur = "Les prix et le seuil ne peuvent pas être négatifs.";
            else if (l.Reference is { Length: > 50 } || l.CodeBarres is { Length: > 50 }) erreur = "Référence et code-barres : 50 caractères au maximum.";
            if (erreur != null) { resultat.Add(new LigneImportDto(l.Ligne, "erreur", Libelle(l), details, erreur)); continue; }

            var cleDesignation = l.Designation.ToLowerInvariant();
            if (!designationsFichier.Add(cleDesignation))
            {
                resultat.Add(new LigneImportDto(l.Ligne, "erreur", l.Designation, details, "Cette désignation apparaît plus haut dans le fichier."));
                continue;
            }

            // Article déjà présent ?
            Guid? existant = null;
            if (l.Reference != null && parReference.TryGetValue(l.Reference.ToLowerInvariant(), out var pr)) existant = pr.Id;
            else if (l.CodeBarres != null && parCode.TryGetValue(l.CodeBarres, out var pc)) existant = pc;
            else if (parLibelle.TryGetValue(cleDesignation, out var pl)) existant = pl.Id;

            if (existant is { } id)
            {
                var p = parId[id];
                string message;
                if (!ajouter || l.Quantite <= 0) message = "Déjà dans Finama : ignoré.";
                else if (p.Type == TypeProduit.Service) message = "Déjà dans Finama (service, sans stock) : ignoré.";
                else if (!p.EstActif) message = "Déjà dans Finama mais désactivé : ignoré.";
                else if (p.SuiviLots) message = "Déjà dans Finama, suivi par lots : faites l'entrée dans Stocks → Entrée de stock.";
                else
                {
                    ajouts.Add((l.Ligne, l, id));
                    resultat.Add(new LigneImportDto(l.Ligne, confirmer ? "ajoute" : "existant", l.Designation, details,
                        confirmer ? $"Déjà dans Finama : +{l.Quantite:0} ajouté au stock." : $"Déjà dans Finama : +{l.Quantite:0} sera ajouté au stock."));
                    continue;
                }
                resultat.Add(new LigneImportDto(l.Ligne, confirmer ? "ignore" : "existant", l.Designation, details, message));
                continue;
            }

            // Nouvel article
            if (l.PrixVente is not > 0) erreur = "Prix de vente obligatoire et supérieur à 0.";
            else if (l.Reference != null && !referencesFichier.Add(l.Reference.ToLowerInvariant())) erreur = "Cette référence apparaît plus haut dans le fichier.";
            else if (l.CodeBarres != null && !codesFichier.Add(l.CodeBarres)) erreur = "Ce code-barres apparaît plus haut dans le fichier.";
            if (erreur != null) { resultat.Add(new LigneImportDto(l.Ligne, "erreur", l.Designation, details, erreur)); continue; }

            nouveaux.Add((l.Ligne, l));
            resultat.Add(new LigneImportDto(l.Ligne, confirmer ? "cree" : "ok", l.Designation, details,
                l.Quantite > 0 ? null : "Créé sans stock."));
        }

        var enregistrees = 0;
        if (confirmer)
        {
            var parametres = await _db.ParametresOuDefautAsync(ct);
            var categories = (await _db.Categories.Select(c => new { c.Id, c.Libelle }).ToListAsync(ct))
                .GroupBy(c => c.Libelle.Trim().ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First().Id);
            var references = produits.Select(p => p.Reference.Trim().ToLowerInvariant()).ToHashSet();
            var numero = produits.Count + 1;

            foreach (var (ligne, l) in nouveaux)
            {
                try
                {
                    Guid? categorieId = null;
                    if (!string.IsNullOrWhiteSpace(l.Categorie))
                    {
                        var libelle = l.Categorie.Length > 100 ? l.Categorie[..100] : l.Categorie;
                        if (!categories.TryGetValue(libelle.ToLowerInvariant(), out var cid))
                        {
                            var categorie = new Categorie { Libelle = libelle };
                            _db.Categories.Add(categorie);
                            await _db.SaveChangesAsync(ct);
                            cid = categorie.Id;
                            categories[libelle.ToLowerInvariant()] = cid;
                        }
                        categorieId = cid;
                    }

                    var reference = l.Reference;
                    if (string.IsNullOrEmpty(reference))
                    {
                        do { reference = $"ART-{numero++:D5}"; } while (references.Contains(reference.ToLowerInvariant()));
                    }
                    references.Add(reference.ToLowerInvariant());

                    var produit = new Produit
                    {
                        Reference = reference,
                        Libelle = l.Designation,
                        Type = TypeProduit.Standard,
                        Unite = UniteMesure.Piece,
                        CategorieId = categorieId,
                        PrixVenteTTC = l.PrixVente!.Value,
                        TauxTva = parametres.TauxTvaDefaut,
                        DernierPrixAchat = l.PrixAchat,
                        PrixAchatMoyen = l.PrixAchat ?? 0,
                        SeuilReappro = l.Seuil ?? 0,
                        EstActif = true
                    };
                    if (!string.IsNullOrWhiteSpace(l.CodeBarres) && !parCode.ContainsKey(l.CodeBarres))
                        produit.CodesBarres.Add(new CodeBarresProduit { Code = l.CodeBarres, EstPrincipal = true });

                    _db.Produits.Add(produit);
                    await _db.SaveChangesAsync(ct);

                    if (l.Quantite > 0)
                        await _stock.EntreeInitialeAsync(new EntreeInitialeRequest(magasin.Id, produit.Id, l.Quantite, l.PrixAchat, null, null), ct);
                    enregistrees++;
                }
                catch (Exception ex) when (ex is BusinessRuleException or NotFoundException or DbUpdateException)
                {
                    _db.ChangeTracker.Clear();
                    _log.LogWarning(ex, "Import stock : ligne {Ligne}", ligne);
                    Remplacer(resultat, ligne, "erreur", ex is DbUpdateException ? "Enregistrement refusé : vérifiez la référence et le code-barres." : ex.Message);
                }
            }

            foreach (var (ligne, l, produitId) in ajouts)
            {
                try
                {
                    await _stock.EntreeInitialeAsync(new EntreeInitialeRequest(magasin.Id, produitId, l.Quantite, l.PrixAchat, null, null), ct);
                    enregistrees++;
                }
                catch (Exception ex) when (ex is BusinessRuleException or NotFoundException or DbUpdateException)
                {
                    _db.ChangeTracker.Clear();
                    Remplacer(resultat, ligne, "erreur", ex.Message);
                }
            }
        }

        var valeurs = saisies.ToDictionary(s => s.Ligne, s => s.Valeurs);
        resultat = resultat.OrderBy(r => r.Ligne).Select(r => r with { Valeurs = valeurs.GetValueOrDefault(r.Ligne) }).ToList();
        var dto = new ResultatImportDto(confirmer, resultat.Count,
            resultat.Count(r => r.Statut is "ok" or "cree"),
            resultat.Count(r => r.Statut is "existant" or "ajoute" or "ignore"),
            resultat.Count(r => r.Statut == "erreur"),
            enregistrees, colonnes, resultat,
            lecteur?.Avertissement("Désignation") is { } lu ? $"Magasin : {magasin.Nom}. {lu}" : $"Magasin : {magasin.Nom}",
            ColonnesStock, nomFichier, lecteur?.FeuillesLues.ToList());

        if (confirmer)
        {
            var precisions = $"Magasin : {magasin.Nom} · articles déjà présents : {(ajouter ? "quantité ajoutée" : "ignorés")}"
                             + (nbExclues > 0 ? $" · {nbExclues} ligne(s) exclue(s)" : "");
            await NoterAsync("Stock", nomFichier, dto, precisions, ct);
        }
        return Ok(dto);
    }

    // ═══════════════════════════ OUTILS ═══════════════════════════

    private static string? V(LigneSaisieImport l, string cle) => l.Valeurs.TryGetValue(cle, out var v) ? v : null;

    private static void Remplacer(List<LigneImportDto> resultat, int ligne, string statut, string message)
    {
        var i = resultat.FindIndex(r => r.Ligne == ligne);
        if (i >= 0) resultat[i] = resultat[i] with { Statut = statut, Message = message };
    }

    /// <summary>Toutes les clés présentes (null si la colonne manque), textes nettoyés.</summary>
    private static List<LigneSaisieImport> LireLignes(LecteurExcel lecteur, IEnumerable<string> cles, bool remplirFusions = false)
        => lecteur.Lignes(remplirFusions).Select(l => new LigneSaisieImport(l.Numero, cles.ToDictionary(c => c, c => l.Texte(c)))).ToList();

    private static List<LigneSaisieImport> Nettoyer(List<LigneSaisieImport> lignes, IEnumerable<string> cles)
        => lignes.Select(l => new LigneSaisieImport(l.Ligne, cles.ToDictionary(c => c, c =>
        {
            var v = l.Valeurs.TryGetValue(c, out var brut) ? brut?.Replace(' ', ' ').Trim() : null;
            return string.IsNullOrEmpty(v) ? null : v;
        }))).ToList();

    private IActionResult? VerifierLignes(ImportLignesRequest? r, IEnumerable<string> cles)
    {
        if (r?.Lignes is null || r.Lignes.Count == 0) return UnprocessableEntity(new { message = "Aucune ligne à importer." });
        if (r.Lignes.Count > LecteurExcel.LignesMax) return UnprocessableEntity(new { message = $"{LecteurExcel.LignesMax} lignes au maximum par import." });
        if (r.Lignes.Select(l => l.Ligne).Distinct().Count() != r.Lignes.Count) return UnprocessableEntity(new { message = "Numéros de ligne en double." });
        if (r.Lignes.Any(l => l.Valeurs is null || l.Valeurs.Values.Any(v => v?.Length > LongueurValeurMax)))
            return UnprocessableEntity(new { message = $"Une valeur dépasse {LongueurValeurMax} caractères." });
        if (r.NbExclues < 0 || (r.NomFichier?.Length ?? 0) > 200) return UnprocessableEntity(new { message = "Requête invalide." });
        return null;
    }

    private async Task NoterAsync(string type, string? nomFichier, ResultatImportDto r, string? details, CancellationToken ct)
    {
        try
        {
            var sub = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
            var nom = User.FindFirst("nom")?.Value ?? User.FindFirst(ClaimTypes.Email)?.Value ?? User.FindFirst("email")?.Value;
            _db.ChangeTracker.Clear();
            _db.ImportsHistorique.Add(new ImportHistorique
            {
                DateImport = DateTime.UtcNow,
                Type = type,
                UtilisateurId = Guid.TryParse(sub, out var id) ? id : null,
                UtilisateurNom = Tronquer(nom, 150),
                NomFichier = Tronquer(nomFichier, 200),
                NbLignes = r.NbLignes,
                NbEnregistrees = r.NbEnregistrees,
                NbIgnorees = r.NbExistants,
                NbErreurs = r.NbErreurs,
                Details = Tronquer(details, 500)
            });
            await _db.SaveChangesAsync(ct);
        }
        catch (Exception ex) { _log.LogWarning(ex, "Historique d'import non enregistré ({Type})", type); }
    }

    private async Task<List<ImportHistoriqueDto>> HistoriqueAsync(string type, CancellationToken ct)
        => await _db.ImportsHistorique.AsNoTracking().Where(i => i.Type == type)
            .OrderByDescending(i => i.DateImport).Take(10)
            .Select(i => new ImportHistoriqueDto(i.DateImport, i.UtilisateurNom, i.NomFichier, i.NbLignes, i.NbEnregistrees, i.NbIgnorees, i.NbErreurs, i.Details))
            .ToListAsync(ct);

    private static string? Tronquer(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];

    private static string Libelle(LigneStock l) => l.Designation.Length > 0 ? l.Designation : "(sans désignation)";

    private static string Details(LigneStock l)
    {
        var morceaux = new List<string>();
        if (l.PrixVente is { } pv) morceaux.Add($"Prix {pv:N0}");
        morceaux.Add($"Qté {l.Quantite:0.###}");
        if (l.PrixAchat is { } pa) morceaux.Add($"Achat {pa:N0}");
        if (!string.IsNullOrWhiteSpace(l.Categorie)) morceaux.Add(l.Categorie);
        return string.Join(" · ", morceaux);
    }

    private IActionResult? Verifier(IFormFile? fichier)
    {
        if (fichier is null || fichier.Length == 0) return UnprocessableEntity(new { message = "Choisissez un fichier Excel (.xlsx)." });
        if (fichier.Length > LecteurExcel.TailleMax) return UnprocessableEntity(new { message = "Fichier trop lourd : 5 Mo au maximum." });
        var ext = Path.GetExtension(fichier.FileName).ToLowerInvariant();
        if (ext == ".xls" || ext == ".csv")
            return UnprocessableEntity(new { message = $"Format {ext} non pris en charge : ouvrez le fichier dans Excel et enregistrez-le au format .xlsx." });
        if (ext != ".xlsx") return UnprocessableEntity(new { message = "Choisissez un fichier Excel au format .xlsx." });
        return null;
    }

    private static void EcrireEntetes(IXLWorksheet f, string[] entetes, double[] largeurs)
    {
        for (var c = 0; c < entetes.Length; c++)
        {
            var cell = f.Cell(1, c + 1);
            cell.Value = entetes[c];
            cell.Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#E8F3EC")).Border.SetBottomBorder(XLBorderStyleValues.Thin);
            f.Column(c + 1).Width = largeurs[c];
        }
        f.Cell(1, 1).Style.Font.SetFontColor(XLColor.FromHtml("#1E6B3A"));
        f.SheetView.FreezeRows(1);
    }

    private FileContentResult Fichier(XLWorkbook xl, string nom)
    {
        using var ms = new MemoryStream();
        xl.SaveAs(ms);
        return File(ms.ToArray(), TypeXlsx, nom);
    }
}
