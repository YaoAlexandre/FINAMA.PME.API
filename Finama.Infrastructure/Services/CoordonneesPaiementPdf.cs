using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Finama.Infrastructure.Services;

/// <summary>
/// Bloc « Coordonnées de paiement » commun aux factures et aux devis : banque, titulaire, RIB, SWIFT
/// et numéros Mobile Money (un par ligne). Rien n'est affiché si aucune coordonnée n'est renseignée.
/// </summary>
public static class CoordonneesPaiementPdf
{
    public sealed record Donnees(string? Banque, string? Titulaire, string? Rib, string? Swift, string? MobileMoney)
    {
        public bool Banquaire => !string.IsNullOrWhiteSpace(Banque) || !string.IsNullOrWhiteSpace(Rib)
                                 || !string.IsNullOrWhiteSpace(Titulaire) || !string.IsNullOrWhiteSpace(Swift);
        public bool Vide => !Banquaire && Lignes(MobileMoney).Count == 0;
    }

    /// <summary>Lignes non vides d'un texte libre (retours à la ligne conservés).</summary>
    public static IReadOnlyList<string> Lignes(string? texte)
        => string.IsNullOrWhiteSpace(texte)
            ? []
            : texte.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();

    public static void Ajouter(ColumnDescriptor col, Donnees d, string fond, string bordure, string gris)
    {
        if (d.Vide) return;
        var mobile = Lignes(d.MobileMoney);

        col.Item().Background(fond).Border(0.5f).BorderColor(bordure).Padding(8).Row(row =>
        {
            if (d.Banquaire)
            {
                row.RelativeItem().Column(c =>
                {
                    c.Item().Text("Virement bancaire").FontSize(7.5f).FontColor(gris);
                    if (!string.IsNullOrWhiteSpace(d.Banque)) c.Item().Text(d.Banque).FontSize(8.5f).SemiBold();
                    if (!string.IsNullOrWhiteSpace(d.Titulaire)) c.Item().Text($"Titulaire : {d.Titulaire}").FontSize(8.5f);
                    if (!string.IsNullOrWhiteSpace(d.Rib)) c.Item().Text($"RIB : {d.Rib}").FontSize(8.5f);
                    if (!string.IsNullOrWhiteSpace(d.Swift)) c.Item().Text($"SWIFT / BIC : {d.Swift}").FontSize(8.5f);
                });
            }

            if (d.Banquaire && mobile.Count > 0)
            {
                row.ConstantItem(10);
                row.ConstantItem(1).Background(bordure);
                row.ConstantItem(10);
            }

            if (mobile.Count > 0)
            {
                row.RelativeItem().Column(c =>
                {
                    c.Item().Text("Mobile Money").FontSize(7.5f).FontColor(gris);
                    foreach (var l in mobile) c.Item().Text(l).FontSize(8.5f);
                });
            }
        });
    }
}
