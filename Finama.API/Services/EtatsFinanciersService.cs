using System.Globalization;
using Finama.API.Exports;
using Finama.Core.DTOs;
using Finama.Core.Entities;
using Finama.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Finama.API.Services;

/// <summary>
/// États financiers SYSCOHADA révisé (système normal) d'un exercice, avec la colonne de comparaison N-1 :
/// bilan actif / passif, compte de résultat, tableau des flux de trésorerie (méthode indirecte, à partir de la CAFG)
/// et contrôles de cohérence. Sert à l'écran et aux éditions Excel / PDF.
/// C'est une aide à la production de la liasse : elle reste à valider par l'expert-comptable avant tout dépôt.
/// </summary>
public interface IEtatsFinanciersService
{
    Task<EtatsFinanciersDto> ObtenirAsync(Guid exerciceId, CancellationToken ct = default);
}

public class EtatsFinanciersService : IEtatsFinanciersService
{
    private const string JournalReportANouveau = "RAN";
    private const string PrefixeClotureGestion = "CLOT-GES-";   // OD de solde des comptes 6/7 (ClotureService)

    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
    private readonly AppDbContext _db;

    public EtatsFinanciersService(AppDbContext db) => _db = db;

    // ═════════════════════════════════════════════════════════════════════════
    // Chargement des soldes
    // ═════════════════════════════════════════════════════════════════════════

    /// <summary>Catégorie d'une ligne : 0 = opération de l'exercice, 1 = report à nouveau, 2 = solde de clôture des comptes de gestion.</summary>
    private sealed record Cumul(Guid CompteId, string Numero, string Libelle, int Classe, int Categorie, decimal Debit, decimal Credit);

    /// <summary>Les différentes vues d'un exercice, chacune sous forme de balance.</summary>
    private sealed class Soldes
    {
        public required ExerciceComptable Exercice { get; init; }
        /// <summary>Tout l'exercice (après clôture : comptes de gestion soldés, résultat en 13).</summary>
        public required List<LigneBalanceDto> Cloture { get; init; }
        /// <summary>Sans l'OD de clôture : sert au compte de résultat.</summary>
        public required List<LigneBalanceDto> Gestion { get; init; }
        /// <summary>Report à nouveau seul (bilan d'ouverture), vide s'il n'y en a pas.</summary>
        public required List<LigneBalanceDto> ReportANouveau { get; init; }
        /// <summary>Opérations de l'exercice (sans report à nouveau ni clôture) : sert aux flux.</summary>
        public required List<LigneBalanceDto> Operations { get; init; }
        public bool ADesReports => ReportANouveau.Count > 0;
    }

    private async Task<Soldes> ChargerAsync(ExerciceComptable exercice, CancellationToken ct)
    {
        var cumuls = await _db.LignesEcriture.AsNoTracking()
            .Where(l => l.Ecriture.ExerciceId == exercice.Id && l.Ecriture.Statut == StatutEcriture.Validee)
            .GroupBy(l => new
            {
                l.CompteId, l.Compte.Numero, l.Compte.Libelle, l.Compte.Classe,
                Categorie = l.Ecriture.Journal == JournalReportANouveau ? 1
                          : l.Ecriture.Reference.StartsWith(PrefixeClotureGestion) ? 2 : 0
            })
            .Select(g => new Cumul(g.Key.CompteId, g.Key.Numero, g.Key.Libelle, (int)g.Key.Classe, g.Key.Categorie,
                                   g.Sum(x => x.Debit), g.Sum(x => x.Credit)))
            .ToListAsync(ct);

        return new Soldes
        {
            Exercice = exercice,
            Cloture = Balance(cumuls),
            Gestion = Balance(cumuls.Where(c => c.Categorie != 2)),
            ReportANouveau = Balance(cumuls.Where(c => c.Categorie == 1)),
            Operations = Balance(cumuls.Where(c => c.Categorie == 0)),
        };
    }

    private static List<LigneBalanceDto> Balance(IEnumerable<Cumul> cumuls) => cumuls
        .GroupBy(c => (c.CompteId, c.Numero, c.Libelle, c.Classe))
        .Select(g =>
        {
            decimal d = g.Sum(x => x.Debit), c = g.Sum(x => x.Credit);
            return new LigneBalanceDto(g.Key.CompteId, g.Key.Numero, g.Key.Libelle, g.Key.Classe,
                0, 0, d, c, Math.Max(0, d - c), Math.Max(0, c - d));
        })
        .OrderBy(l => l.Numero)
        .ToList();

    private Task<ExerciceComptable?> ExerciceAsync(int annee, CancellationToken ct)
        => _db.Exercices.AsNoTracking().FirstOrDefaultAsync(e => e.Annee == annee, ct);

    /// <summary>
    /// Bilan d'ouverture : clôture de l'exercice précédent s'il existe dans Finama, sinon report à nouveau saisi
    /// (reprise d'un dossier existant), sinon rien (premier exercice).
    /// </summary>
    private async Task<(List<LigneBalanceDto>? Bilan, string? Libelle)> OuvertureAsync(Soldes s, CancellationToken ct)
    {
        var precedent = await ExerciceAsync(s.Exercice.Annee - 1, ct);
        if (precedent is not null) return ((await ChargerAsync(precedent, ct)).Cloture, precedent.Annee.ToString());
        return s.ADesReports ? (s.ReportANouveau, $"Ouverture {s.Exercice.Annee}") : (null, null);
    }

    // ═════════════════════════════════════════════════════════════════════════
    // États
    // ═════════════════════════════════════════════════════════════════════════

    public async Task<EtatsFinanciersDto> ObtenirAsync(Guid exerciceId, CancellationToken ct = default)
    {
        var exercice = await _db.Exercices.AsNoTracking().FirstOrDefaultAsync(e => e.Id == exerciceId, ct)
            ?? throw new KeyNotFoundException("Exercice comptable introuvable.");

        var n = await ChargerAsync(exercice, ct);
        var (bilanN1, libelleN1) = await OuvertureAsync(n, ct);

        var precedent = await ExerciceAsync(exercice.Annee - 1, ct);
        Soldes? n1 = precedent is null ? null : await ChargerAsync(precedent, ct);

        // ── Bilan ──
        var actifN = EtatsFinanciersSyscohada.Actif(n.Cloture);
        var actifN1 = bilanN1 is null ? null : EtatsFinanciersSyscohada.Actif(bilanN1);
        var actif = actifN.Select((sec, i) =>
        {
            var lignes = sec.Lignes.Select((l, j) => new LigneActifDto(l.Ref, l.Libelle, l.Brut, l.AmortDeprec, l.Net,
                actifN1?[i].Lignes[j].Net)).ToList();
            return new SectionActifDto(sec.Section, lignes, lignes.Sum(x => x.Brut), lignes.Sum(x => x.AmortDeprec),
                lignes.Sum(x => x.Net), actifN1 is null ? null : lignes.Sum(x => x.NetN1 ?? 0));
        }).ToList();

        var passifN = EtatsFinanciersSyscohada.Passif(n.Cloture);
        var passifN1 = bilanN1 is null ? null : EtatsFinanciersSyscohada.Passif(bilanN1);
        var passif = passifN.Select((sec, i) =>
        {
            var lignes = sec.Lignes.Select((l, j) => new LignePassifDto(l.Ref, l.Libelle, l.Montant,
                passifN1?[i].Lignes[j].Montant)).ToList();
            return new SectionPassifDto(sec.Section, lignes, lignes.Sum(x => x.Montant),
                passifN1 is null ? null : lignes.Sum(x => x.MontantN1 ?? 0));
        }).ToList();

        decimal totalActif = actif.Sum(s => s.TotalNet), totalPassif = passif.Sum(s => s.Total);
        decimal? totalActifN1 = bilanN1 is null ? null : actif.Sum(s => s.TotalNetN1 ?? 0);
        decimal? totalPassifN1 = bilanN1 is null ? null : passif.Sum(s => s.TotalN1 ?? 0);

        // ── Compte de résultat (sans l'OD de clôture, sinon un exercice clôturé afficherait zéro) ──
        var crN = EtatsFinanciersSyscohada.CompteDeResultat(n.Gestion);
        var crN1 = n1 is null ? null : EtatsFinanciersSyscohada.CompteDeResultat(n1.Gestion);
        var compteResultat = crN.Select((l, i) =>
            new LigneEtatDto(l.Ref, l.Libelle, l.Montant, crN1?[i].Montant, l.EstSolde ? "solde" : "ligne")).ToList();

        // ── Flux de trésorerie ──
        var tftN = FluxTresorerie(bilanN1 ?? [], n, exercice);
        List<(string Ref, string Libelle, decimal? Montant, string Type)>? tftN1 = null;
        if (n1 is not null)
        {
            var (ouvN1, _) = await OuvertureAsync(n1, ct);
            tftN1 = FluxTresorerie(ouvN1 ?? [], n1, n1.Exercice);
        }
        var flux = tftN.Select((l, i) => new LigneEtatDto(l.Ref, l.Libelle, l.Montant, tftN1?[i].Montant, l.Type)).ToList();

        // ── Contrôles ──
        var controles = await ControlesAsync(n, bilanN1, libelleN1, totalActif, totalPassif, totalActifN1, totalPassifN1,
            passif, compteResultat, flux, ct);

        return new EtatsFinanciersDto(
            new ExerciceResumeDto(exercice.Id, exercice.Annee, exercice.DateDebut, exercice.DateFin, exercice.EstCloture),
            libelleN1, actif, totalActif, totalActifN1, passif, totalPassif, totalPassifN1, compteResultat, flux, controles);
    }

    // ═════════════════════════════════════════════════════════════════════════
    // Tableau des flux de trésorerie (SYSCOHADA révisé, méthode indirecte)
    // ═════════════════════════════════════════════════════════════════════════

    private static List<(string Ref, string Libelle, decimal? Montant, string Type)> FluxTresorerie(
        List<LigneBalanceDto> ouverture, Soldes s, ExerciceComptable ex)
    {
        var o = ouverture;           // bilan d'ouverture
        var f = s.Cloture;           // bilan de clôture
        var m = s.Operations;        // mouvements de l'exercice
        var g = s.Gestion;           // comptes de gestion

        // Trésorerie nette = comptes 50 à 58 (hors dépréciations 59), découverts compris
        decimal Treso(List<LigneBalanceDto> b) => Sd(b, ["5"], ["59"]);

        // ── Capacité d'autofinancement globale (CAFG) ──
        var resultat = EtatsFinanciersSyscohada.CompteDeResultat(g).Last().Montant;                 // XI
        var dotations = Sd(g, ["681", "691", "697", "659", "85"]);
        var reprises = -Sd(g, ["791", "797", "798", "799", "759", "86"]);
        var valeurCession = Sd(g, ["81"]);
        var produitsCession = -Sd(g, ["82"]);
        var cafg = resultat + dotations - reprises + valeurCession - produitsCession;

        // ── Variations du besoin de financement (valeurs brutes : les dépréciations sont dans la CAFG) ──
        decimal Var(Func<List<LigneBalanceDto>, decimal> mesure) => mesure(f) - mesure(o);
        string[] tiers = ["40", "41", "42", "43", "44", "45", "46", "47"];
        string[] horsTiers = ["465", "478", "479", "48", "49"];   // dividendes, écarts de conversion, HAO, dépréciations
        decimal Creances(List<LigneBalanceDto> b) => Comptes(b, tiers, horsTiers).Sum(x => Math.Max(0, x.SoldeFinalDebit - x.SoldeFinalCredit));
        decimal Dettes(List<LigneBalanceDto> b) => Comptes(b, tiers, horsTiers).Sum(x => Math.Max(0, x.SoldeFinalCredit - x.SoldeFinalDebit));

        var fb = -Var(b => Sd(b, ["485", "488"]));
        var fc = -Var(b => Sd(b, ["3"], ["39"]));
        var fd = -Var(Creances);
        var fe = Var(Dettes);
        var zb = cafg + fb + fc + fd + fe;

        // ── Investissement ──
        // Les dettes sur immobilisations (481, 482, 484) non encore payées réduisent le décaissement de l'année.
        var detteImmo = -Var(b => Sd(b, ["481", "482", "484"]));    // hausse de la dette = moins de décaissement
        var ff = -MvtD(m, ["21"]);
        var fg = -(MvtD(m, ["22", "23", "24", "25"]) - MvtC(m, ["23", "25"])) + detteImmo;  // les mises en service (23, 25 → 22/24) ne sont pas des achats
        var fh = -MvtD(m, ["26", "27"]);
        var fi = -Sd(g, ["82"], ["826"]);
        var fj = -Sd(g, ["826"]);
        var zc = ff + fg + fh + fi + fj;

        // ── Financement ──
        var fk = MvtC(m, ["101", "102", "103", "104", "105"]);
        var fl = MvtC(m, ["14"]);
        var fm = -MvtD(m, ["101", "102", "103", "104"]);
        var fn = -MvtD(m, ["465"]);
        var zd = fk + fl + fm + fn;

        var fo = MvtC(m, ["16"]);
        var fp = MvtC(m, ["17", "18"]);
        var fq = -MvtD(m, ["16", "17", "18"]);
        var ze = fo + fp + fq;

        var zf = zd + ze;
        var za = Treso(o);
        var zg = zb + zc + zf;

        return
        [
            ("ZA", $"Trésorerie nette au {ex.DateDebut:dd/MM/yyyy} (trésorerie actif − trésorerie passif)", za, "solde"),
            ("", "Flux de trésorerie provenant des activités opérationnelles", null, "titre"),
            ("FA", "Capacité d'autofinancement globale (CAFG)", cafg, "ligne"),
            ("FB", "− Variation de l'actif circulant HAO", fb, "ligne"),
            ("FC", "− Variation des stocks", fc, "ligne"),
            ("FD", "− Variation des créances", fd, "ligne"),
            ("FE", "+ Variation du passif circulant", fe, "ligne"),
            ("ZB", "Flux de trésorerie provenant des activités opérationnelles (B)", zb, "solde"),
            ("", "Flux de trésorerie provenant des activités d'investissement", null, "titre"),
            ("FF", "− Décaissements liés aux acquisitions d'immobilisations incorporelles", ff, "ligne"),
            ("FG", "− Décaissements liés aux acquisitions d'immobilisations corporelles", fg, "ligne"),
            ("FH", "− Décaissements liés aux acquisitions d'immobilisations financières", fh, "ligne"),
            ("FI", "+ Encaissements liés aux cessions d'immobilisations incorporelles et corporelles", fi, "ligne"),
            ("FJ", "+ Encaissements liés aux cessions d'immobilisations financières", fj, "ligne"),
            ("ZC", "Flux de trésorerie provenant des activités d'investissement (C)", zc, "solde"),
            ("", "Flux de trésorerie provenant du financement par les capitaux propres", null, "titre"),
            ("FK", "+ Augmentations de capital par apports nouveaux", fk, "ligne"),
            ("FL", "+ Subventions d'investissement reçues", fl, "ligne"),
            ("FM", "− Prélèvements sur le capital", fm, "ligne"),
            ("FN", "− Dividendes versés", fn, "ligne"),
            ("ZD", "Flux de trésorerie provenant des capitaux propres (D)", zd, "solde"),
            ("", "Trésorerie provenant du financement par les capitaux étrangers", null, "titre"),
            ("FO", "+ Emprunts", fo, "ligne"),
            ("FP", "+ Autres dettes financières", fp, "ligne"),
            ("FQ", "− Remboursements des emprunts et autres dettes financières", fq, "ligne"),
            ("ZE", "Flux de trésorerie provenant des capitaux étrangers (E)", ze, "solde"),
            ("ZF", "Flux de trésorerie provenant des activités de financement (D + E)", zf, "solde"),
            ("ZG", "VARIATION DE LA TRÉSORERIE NETTE DE LA PÉRIODE (B + C + F)", zg, "solde"),
            ("ZH", $"Trésorerie nette au {ex.DateFin:dd/MM/yyyy} (G + A)", za + zg, "solde"),
        ];
    }

    // ═════════════════════════════════════════════════════════════════════════
    // Contrôles de cohérence
    // ═════════════════════════════════════════════════════════════════════════

    private async Task<List<ControleEtatDto>> ControlesAsync(
        Soldes n, List<LigneBalanceDto>? bilanN1, string? libelleN1,
        decimal totalActif, decimal totalPassif, decimal? totalActifN1, decimal? totalPassifN1,
        List<SectionPassifDto> passif, List<LigneEtatDto> cr, List<LigneEtatDto> flux, CancellationToken ct)
    {
        var c = new List<ControleEtatDto>();
        var annee = n.Exercice.Annee;

        // 1. Balance équilibrée
        decimal d = n.Cloture.Sum(x => x.MouvementsDebit), k = n.Cloture.Sum(x => x.MouvementsCredit);
        c.Add(d == k
            ? new("ok", "La balance est équilibrée", $"Total débit = total crédit = {M(d)}.")
            : new("erreur", "La balance est déséquilibrée", $"Débit {M(d)} ≠ crédit {M(k)} : écart de {M(d - k)}. Les états ne peuvent pas être justes."));

        // 2. Bilan équilibré
        var ecart = totalActif - totalPassif;
        c.Add(ecart == 0
            ? new("ok", $"Bilan {annee} équilibré", $"Total actif = total passif = {M(totalActif)}.")
            : new("erreur", $"Bilan {annee} déséquilibré", $"Actif {M(totalActif)} − passif {M(totalPassif)} = {M(ecart)}. Voyez les comptes à reclasser ci-dessous."));
        if (totalActifN1 is { } an1 && totalPassifN1 is { } pn1 && an1 != pn1)
            c.Add(new("attention", $"Bilan {libelleN1} déséquilibré", $"Écart actif − passif : {M(an1 - pn1)}."));

        // 3. Résultat du bilan = résultat du compte de résultat
        var resultatBilan = passif.SelectMany(s => s.Lignes).First(l => l.Ref == "CJ").Montant;
        var resultatCr = cr.First(l => l.Ref == "XI").Montant ?? 0;
        // Résultat d'un exercice précédent resté en 13 (affectation pas encore passée)
        var solde13 = -Sd(n.Cloture, ["13"]);
        var resultatAnterieur = n.Exercice.EstCloture ? solde13 - resultatCr : solde13;
        if (resultatBilan == resultatCr)
            c.Add(new("ok", "Le résultat du bilan est celui du compte de résultat", $"Résultat net : {M(resultatCr)}."));
        else if (resultatAnterieur != 0 && resultatBilan - resultatCr == resultatAnterieur)
            c.Add(new("attention", "Le résultat de l'exercice précédent n'est pas affecté",
                $"{M(resultatAnterieur)} sont encore en compte 13 et s'ajoutent au résultat de l'année au bilan. Passez l'écriture " +
                "d'affectation décidée par l'assemblée (réserves 11, report à nouveau 12, dividendes 465)."));
        else
            c.Add(new("erreur", "Le résultat du bilan diffère du compte de résultat",
                $"Bilan (CJ) : {M(resultatBilan)} · compte de résultat (XI) : {M(resultatCr)}. Vérifiez le compte 13 et l'écriture de clôture."));

        // 3 bis. Comptes de gestion qu'aucune ligne du compte de résultat ne reprend
        var horsResultat = n.Gestion
            .Where(x => x.Classe is >= 6 and <= 8 && x.SoldeFinalDebit != x.SoldeFinalCredit && !PrefixesResultat.Any(x.Numero.StartsWith))
            .ToList();
        foreach (var x in horsResultat.Take(15))
            c.Add(new("erreur", $"Compte {x.Numero} {x.Libelle} : absent du compte de résultat",
                $"Solde de {M(Math.Abs(x.SoldeFinalDebit - x.SoldeFinalCredit))} non repris : ce numéro n'existe pas dans la nomenclature SYSCOHADA révisé. Reclassez les écritures sur le bon compte."));

        // 4. Trésorerie du tableau des flux = trésorerie du bilan
        var tresoBilan = Sd(n.Cloture, ["5"], ["59"]);
        var zh = flux.First(l => l.Ref == "ZH").Montant ?? 0;
        c.Add(zh == tresoBilan
            ? new("ok", "Le tableau des flux retrouve la trésorerie du bilan", $"Trésorerie nette de fin d'exercice : {M(zh)}.")
            : new("attention", "Le tableau des flux ne retrouve pas la trésorerie du bilan",
                $"Flux : {M(zh)} · bilan : {M(tresoBilan)} (écart {M(zh - tresoBilan)}). Certaines opérations ne sont pas classables " +
                "automatiquement (incorporation de réserves, réévaluation, opérations en devises...) : ajustez le tableau avec votre expert-comptable."));

        // 5. Soldes non repris dans le bilan (compte du mauvais côté ou hors nomenclature)
        var aReclasser = n.Cloture
            .Where(x => x.Classe is >= 1 and <= 5 && x.SoldeFinalDebit != x.SoldeFinalCredit && !EstRepris(x))
            .ToList();
        if (aReclasser.Count == 0)
            c.Add(new("ok", "Tous les soldes de bilan sont repris dans une rubrique", null));
        else
            foreach (var x in aReclasser.Take(15))
                c.Add(new("erreur", $"Compte {x.Numero} {x.Libelle} : solde non repris au bilan", ConseilReclassement(x)));

        // 6. Caisse créditrice : impossible, signe d'un oubli de saisie
        foreach (var caisse in n.Cloture.Where(x => x.Numero.StartsWith("57") && x.SoldeFinalCredit > 0))
            c.Add(new("erreur", $"Caisse {caisse.Numero} créditrice de {M(caisse.SoldeFinalCredit)}",
                "Une caisse ne peut pas sortir plus d'argent qu'elle n'en a reçu : une recette n'a sans doute pas été saisie."));

        // 7. Brouillons non pris en compte
        var brouillons = await _db.Ecritures.CountAsync(e => e.ExerciceId == n.Exercice.Id && e.Statut == StatutEcriture.Brouillon, ct);
        if (brouillons > 0)
            c.Add(new("attention", $"{brouillons} écriture(s) en brouillon ne sont pas prises en compte", "Validez-les ou supprimez-les avant d'arrêter les comptes."));

        // 8. Informations
        if (!n.Exercice.EstCloture)
            c.Add(new("info", $"L'exercice {annee} n'est pas clôturé", "Les états sont provisoires : ils changeront avec les prochaines écritures."));
        if (bilanN1 is null)
            c.Add(new("info", "Pas de colonne N-1",
                "Aucun exercice précédent ni report à nouveau : c'est un premier exercice. Toute la trésorerie de fin d'année apparaît comme un flux de l'année."));

        return c;
    }

    // Préfixes repris par EtatsFinanciersSyscohada.CompteDeResultat (à garder alignés).
    private static readonly string[] PrefixesResultat =
        ["601", "602", "603", "604", "605", "608", "609", "61", "62", "63", "64", "65", "66", "67", "681", "691", "697",
         "701", "702", "703", "704", "705", "706", "707", "709", "71", "72", "73", "75", "77", "781", "787", "791", "797", "798", "799",
         "81", "82", "83", "84", "85", "86", "87", "88", "89"];

    // Côtés repris par le bilan (EtatsFinanciersSyscohada) : classe 1 en net, sinon selon le sens du solde.
    private static readonly string[] Classe1Reprise =
        ["101", "102", "103", "104", "105", "106", "108", "109", "111", "112", "113", "118", "12", "13", "14", "15", "16", "17", "18", "19"];
    private static readonly string[] RepriseDebit =
        ["21", "22", "23", "24", "25", "26", "27", "31", "32", "33", "34", "35", "36", "37", "38",
         "409", "41", "42", "43", "44", "45", "46", "47", "485", "488", "50", "51", "52", "53", "54", "55", "57", "58"];
    private static readonly string[] RepriseCredit =
        ["28", "29", "39", "49", "59", "40", "419", "42", "43", "44", "45", "46", "47", "481", "482", "484", "52", "53", "561", "564", "565", "566"];

    private static bool EstRepris(LigneBalanceDto x)
    {
        var n = x.Numero;
        bool Dans(string[] p) => p.Any(n.StartsWith);
        if (x.Classe == 1) return Dans(Classe1Reprise);
        var debiteur = x.SoldeFinalDebit > x.SoldeFinalCredit;

        // Les 48x (HAO) ne sont repris que par leurs rubriques dédiées, pas par les « autres créances / dettes »
        if (n.StartsWith("48")) return debiteur ? Dans(["485", "488"]) : Dans(["481", "482", "484"]);
        if (n.StartsWith("478")) return debiteur;
        if (n.StartsWith("479")) return !debiteur;
        return debiteur ? Dans(RepriseDebit) : Dans(RepriseCredit);
    }

    private static string ConseilReclassement(LigneBalanceDto x)
    {
        var debiteur = x.SoldeFinalDebit > x.SoldeFinalCredit;
        var solde = $"Solde {(debiteur ? "débiteur" : "créditeur")} de {M(Math.Abs(x.SoldeFinalDebit - x.SoldeFinalCredit))}";
        if (x.Numero.StartsWith("40") && debiteur)
            return $"{solde} : un fournisseur qui vous doit de l'argent se reclasse en 409 « Fournisseurs débiteurs ».";
        if (x.Numero.StartsWith("41") && !debiteur)
            return $"{solde} : un client qui a payé d'avance se reclasse en 419 « Clients créditeurs ».";
        return $"{solde} : ce compte n'entre dans aucune rubrique du bilan de ce côté. Vérifiez la saisie ou reclassez-le.";
    }

    // ═════════════════════════════════════════════════════════════════════════
    // Outils
    // ═════════════════════════════════════════════════════════════════════════

    private static IEnumerable<LigneBalanceDto> Comptes(List<LigneBalanceDto> b, string[] prefixes, string[]? exclus = null)
        => b.Where(x => prefixes.Any(x.Numero.StartsWith) && (exclus is null || !exclus.Any(x.Numero.StartsWith)));

    /// <summary>Solde net débiteur (débit − crédit) d'un groupe de comptes.</summary>
    private static decimal Sd(List<LigneBalanceDto> b, string[] prefixes, string[]? exclus = null)
        => Comptes(b, prefixes, exclus).Sum(x => x.SoldeFinalDebit - x.SoldeFinalCredit);

    private static decimal MvtD(List<LigneBalanceDto> b, string[] prefixes) => Comptes(b, prefixes).Sum(x => x.MouvementsDebit);
    private static decimal MvtC(List<LigneBalanceDto> b, string[] prefixes) => Comptes(b, prefixes).Sum(x => x.MouvementsCredit);

    private static string M(decimal v) => v.ToString("N0", Fr);
}
