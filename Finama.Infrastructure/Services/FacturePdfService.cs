using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Finama.Core.DTOs;
using Finama.Infrastructure.Data;

namespace Finama.Infrastructure.Services;

public interface IFacturePdfService
{
    byte[] Generer(FactureDetailDto facture);
}

public class FacturePdfService : IFacturePdfService
{
    private const string GrisTexte = "#374151";
    private const string GrisLeger = "#F9FAFB";
    private const string GrisBordure = "#E5E7EB";
    private const string GrisSoft = "#6B7280";

    private readonly AppDbContext _db;
    private readonly ITenantContext _tenant;

    public FacturePdfService(AppDbContext db, ITenantContext tenant)
    {
        _db = db;
        _tenant = tenant;
    }

    public byte[] Generer(FactureDetailDto f)
    {
        QuestPDF.Settings.License = LicenseType.Community;

        // Logo de l'entreprise (facultatif) : en tête de facture, à gauche du nom
        var logo = LireLogo();

        // Couleur principale : réglage de l'entreprise (abonnés payants), bleu Finama par défaut
        var principal = CouleurDocument.Principale(f.DocumentCouleur, "#185FA5");
        var clair = CouleurDocument.Claire(principal);

        return Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(15, Unit.Millimetre);
                page.DefaultTextStyle(x => x.FontSize(9).FontColor(GrisTexte));

                page.Content().Column(col =>
                {
                    // ── En-tête ───────────────────────────────────────────
                    col.Item().Row(row =>
                    {
                        if (logo is not null)
                        {
                            row.ConstantItem(70).Height(60).AlignMiddle().Image(logo).FitArea();
                            row.ConstantItem(10);
                        }

                        row.RelativeItem().Column(c =>
                        {
                            c.Item().Text(f.EntrepriseNom)
                                .FontSize(18).Bold().FontColor(principal);
                            c.Item().Text(f.EntrepriseAdresse ?? "").FontSize(8).FontColor(GrisSoft);
                            c.Item().Text($"NIF : {f.EntrepriseNumeroFiscal}  |  {f.EntrepriseTelephone}")
                                .FontSize(8).FontColor(GrisSoft);
                            c.Item().Text(f.EntrepriseEmail ?? "").FontSize(8).FontColor(GrisSoft);
                            // En-tête libre (abonnés payants) : RCCM, slogan, agrément…
                            foreach (var l in CoordonneesPaiementPdf.Lignes(f.DocumentEntete))
                                c.Item().Text(l).FontSize(8).FontColor(GrisTexte);
                        });
                        row.RelativeItem().AlignRight().Column(c =>
                        {
                            var titre = f.Type is "AvoirVente" or "AvoirAchat" ? "AVOIR" : "FACTURE";
                            c.Item().AlignRight().Text(titre).FontSize(26).Bold().FontColor(principal);
                            if (f.Statut == "Brouillon")
                                c.Item().AlignRight().Text("BROUILLON : non émise, sans valeur").FontSize(9).Bold().FontColor("#B45309");
                            else if (f.Statut == "Annulee")
                                c.Item().AlignRight().Text($"ANNULÉE{(string.IsNullOrEmpty(f.AvoirNumero) ? "" : $" par l'avoir {f.AvoirNumero}")}").FontSize(9).Bold().FontColor("#B91C1C");
                            c.Item().AlignRight().Text(f.Statut == "Brouillon" ? "N° attribué à l'émission" : $"N° {f.Numero}").FontSize(10);
                            if (!string.IsNullOrEmpty(f.FactureOrigineNumero))
                                c.Item().AlignRight().Text($"Annule la facture {f.FactureOrigineNumero}").FontSize(9).FontColor(GrisSoft);
                            c.Item().AlignRight().Text($"Date : {f.DateFacture:dd MMMM yyyy}").FontSize(9).FontColor(GrisSoft);
                            if (f.DateEcheance.HasValue)
                                c.Item().AlignRight().Text($"Échéance : {f.DateEcheance:dd MMMM yyyy}")
                                    .FontSize(9).FontColor(GrisSoft);
                        });
                    });

                    col.Item().PaddingVertical(5).LineHorizontal(1).LineColor(clair);

                    // ── Bloc client ───────────────────────────────────────
                    col.Item().Background(principal).Padding(5)
                        .Text("  FACTURÉ À").FontColor(Colors.White).Bold().FontSize(8);

                    col.Item().Background(clair).Padding(8).Row(row =>
                    {
                        row.RelativeItem().Column(c =>
                        {
                            c.Item().Text(f.TiersNom).Bold().FontSize(10);
                            if (!string.IsNullOrEmpty(f.TiersAdresse))
                                c.Item().Text(f.TiersAdresse).FontSize(8).FontColor(GrisSoft);
                            if (!string.IsNullOrEmpty(f.TiersNumeroFiscal))
                                c.Item().Text($"NIF : {f.TiersNumeroFiscal}  |  {f.TiersTelephone}")
                                    .FontSize(8).FontColor(GrisSoft);
                        });
                        row.ConstantItem(80).AlignRight()
                            .Text(f.TiersCode).FontSize(8).FontColor(GrisSoft);
                    });

                    col.Item().Height(8);

                    // ── Tableau des lignes ────────────────────────────────
                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(cols =>
                        {
                            cols.RelativeColumn(4);
                            cols.RelativeColumn(1);
                            cols.RelativeColumn(2);
                            cols.RelativeColumn(1);
                            cols.RelativeColumn(2);
                        });

                        IContainer HeaderCell(IContainer c) =>
                            c.Background(principal).Padding(6)
                             .DefaultTextStyle(x => x.FontColor(Colors.White).Bold().FontSize(8.5f));

                        table.Header(h =>
                        {
                            h.Cell().Element(HeaderCell).Text("Description");
                            h.Cell().Element(HeaderCell).AlignCenter().Text("Qté");
                            h.Cell().Element(HeaderCell).AlignRight().Text("Prix unit. HT");
                            h.Cell().Element(HeaderCell).AlignRight().Text("TVA");
                            h.Cell().Element(HeaderCell).AlignRight().Text("Total HT");
                        });

                        var estPair = false;
                        foreach (var ligne in f.Lignes)
                        {
                            estPair = !estPair;
                            var bg = estPair ? Colors.White.ToString() : GrisLeger;

                            IContainer Cell(IContainer c) =>
                                c.Background(bg).BorderBottom(0.3f).BorderColor(GrisBordure)
                                 .PaddingVertical(6).PaddingHorizontal(6);

                            table.Cell().Element(Cell).Text(ligne.Description).FontSize(8.5f);
                            table.Cell().Element(Cell).AlignRight()
                                .Text(ligne.Quantite.ToString("0.###")).FontSize(8.5f);
                            table.Cell().Element(Cell).AlignRight()
                                .Text(FormatMontant(ligne.PrixUnitaireHT, f.EntrepriseDeviseSymbole)).FontSize(8.5f);
                            table.Cell().Element(Cell).AlignRight()
                                .Text($"{ligne.TauxTVA:N0}%").FontSize(8.5f);
                            table.Cell().Element(Cell).AlignRight()
                                .Text(FormatMontant(ligne.MontantHT, f.EntrepriseDeviseSymbole)).FontSize(8.5f);
                        }
                    });

                    col.Item().Height(6);

                    // ── Totaux ────────────────────────────────────────────
                    col.Item().AlignRight().Width(230).Column(c =>
                    {
                        LigneTotaux(c, "Sous-total HT", FormatMontant(f.TotalHT, f.EntrepriseDeviseSymbole));

                        // Taux unique affiché seulement si toutes les lignes ont le même taux
                        var taux = f.Lignes.Select(l => l.TauxTVA).Distinct().ToList();
                        LigneTotaux(c, taux.Count == 1 ? $"TVA ({taux[0]:N0}%)" : "TVA",
                            FormatMontant(f.TotalTVA, f.EntrepriseDeviseSymbole));

                        if (f.MontantRegle > 0)
                            LigneTotaux(c, "Déjà réglé",
                                $"- {FormatMontant(f.MontantRegle, f.EntrepriseDeviseSymbole)}");

                        // Grand total TTC
                        c.Item().Background(principal).Padding(8).Row(r =>
                        {
                            r.RelativeItem().AlignRight()
                                .Text("TOTAL TTC").Bold().FontColor(Colors.White).FontSize(11);
                            r.ConstantItem(10);
                            r.ConstantItem(110).AlignRight()
                                .Text(FormatMontant(f.TotalTTC, f.EntrepriseDeviseSymbole))
                                .Bold().FontColor(Colors.White).FontSize(12);
                        });

                        if (f.Solde > 0 && f.MontantRegle > 0)
                        {
                            c.Item().Background("#FEF3C7").Padding(6).Row(r =>
                            {
                                r.RelativeItem().AlignRight()
                                    .Text("Reste à payer").Bold().FontColor("#92400E").FontSize(9);
                                r.ConstantItem(10);
                                r.ConstantItem(110).AlignRight()
                                    .Text(FormatMontant(f.Solde, f.EntrepriseDeviseSymbole))
                                    .Bold().FontColor("#92400E").FontSize(10);
                            });
                        }
                    });

                    col.Item().Height(8);

                    // ── Pied informations paiement ────────────────────────
                    CoordonneesPaiementPdf.Ajouter(col, new CoordonneesPaiementPdf.Donnees(
                        f.EntrepriseBanqueNom, f.EntrepriseBanqueTitulaire, f.EntrepriseBanqueBIC,
                        f.EntrepriseBanqueSwift, f.EntrepriseMobileMoney), GrisLeger, GrisBordure, GrisSoft);

                    if (!string.IsNullOrEmpty(f.Notes))
                    {
                        col.Item().Height(5);
                        col.Item().Background(GrisLeger).Padding(8).Column(c =>
                        {
                            c.Item().Text("Notes").FontSize(7.5f).FontColor(GrisSoft);
                            c.Item().Text(f.Notes!).FontSize(8.5f);
                        });
                    }
                });

                // ── Pied de page ──────────────────────────────────────────
                page.Footer().AlignCenter().Column(c =>
                {
                    c.Item().LineHorizontal(0.5f).LineColor(GrisBordure);
                    c.Item().Height(4);
                    // Pied de page libre (abonnés payants) : conditions, pénalités de retard, mentions…
                    // Défini par l'utilisateur, il remplace la ligne « Nom — Adresse — NIF » par défaut.
                    var piedPerso = CoordonneesPaiementPdf.Lignes(f.DocumentPied).ToList();
                    foreach (var l in piedPerso)
                        c.Item().AlignCenter().Text(l).FontSize(7.5f).FontColor(GrisTexte);
                    c.Item().AlignCenter().Text(piedPerso.Count > 0
                            ? "Généré par Finama"
                            : $"{f.EntrepriseNom}  —  {f.EntrepriseAdresse}  —  NIF : {f.EntrepriseNumeroFiscal}  —  Généré par Finama")
                        .FontSize(7).FontColor(GrisSoft);
                });
            });
        }).GeneratePdf();
    }

    private byte[]? LireLogo()
    {
        try
        {
            if (_tenant.TenantId is not { } id) return null;
            var dataUrl = _db.Tenants.Where(t => t.Id == id).Select(t => t.LogoDataUrl).FirstOrDefault();
            return LogoHelper.Decoder(dataUrl);
        }
        catch
        {
            return null;   // jamais de facture bloquée à cause du logo
        }
    }

    private static void LigneTotaux(ColumnDescriptor col, string label, string valeur)
    {
        col.Item().BorderBottom(0.3f).BorderColor(GrisBordure).PaddingVertical(4).Row(r =>
        {
            r.RelativeItem().AlignRight().Text(label).FontSize(9).FontColor(GrisTexte);
            r.ConstantItem(10);
            r.ConstantItem(110).AlignRight().Text(valeur).FontSize(9).FontColor(GrisTexte);
        });
    }

    private static string FormatMontant(decimal montant, string symbole)
        => $"{montant:N0} {symbole}";
}
