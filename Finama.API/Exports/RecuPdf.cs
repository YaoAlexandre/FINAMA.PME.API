using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using L = Finama.API.Localisation.Langue;

namespace Finama.API.Exports;

/// <summary>Reçu de caisse en PDF, au format ticket (80 mm, hauteur selon le contenu), pour WhatsApp ou e-mail.</summary>
public static class RecuPdf
{
    public sealed record Donnees(
        string Entreprise, byte[]? Logo, string? EntrepriseAdresse, string? EntrepriseTelephone, string? Nif,
        string Magasin, string? MagasinAdresse, string? MagasinTelephone, string Caisse,
        string NumeroTicket, DateTime DateVente, string? Client, bool EstAnnule,
        IReadOnlyList<Ligne> Lignes, IReadOnlyList<Reglement> Paiements,
        decimal TotalHT, decimal TotalTVA, decimal TotalRemise, decimal TotalTTC, decimal Rendu, string Devise,
        string? Entete = null, string? Pied = null, bool MentionFacture = true,
        IReadOnlyList<string>? ClientDetails = null, string? Note = null,
        string? Livreur = null, string? LieuLivraison = null, decimal FraisLivraison = 0,
        Mecef? Emecef = null, IReadOnlyList<RetourRecu>? Retours = null);

    /// <summary>Retour d'articles fait après la vente : imprimé sous le règlement, avec le total après retours.</summary>
    public sealed record RetourRecu(string Numero, DateTime Date, IReadOnlyList<Ligne> Lignes, decimal Montant, string Mode);

    /// <summary>Éléments de sécurité e-MECeF (Bénin). Statut « Normalisee » ou ticket en attente de normalisation.</summary>
    public sealed record Mecef(bool Normalisee, string? Ifu, string? CodeMecef, string? QrCode, string? Compteurs, string? Nim, string? DateMecef, bool ModeTest);

    public sealed record Ligne(string Libelle, decimal Quantite, decimal PrixUnitaire, decimal Remise, decimal Montant);
    public sealed record Reglement(string Mode, decimal Montant, string? Reference);

    // Nombres dans la langue de la requête : « 1 250 000 » en français, « 1,250,000 » en anglais
    private static CultureInfo Fr => L.Culture;
    private static string M(decimal v, string devise) => (v.ToString("#,##0", Fr) + " " + devise).Replace('\u202F', ' ').Replace('\u00A0', ' ');

    public static byte[] Generer(Donnees d)
    {
        QuestPDF.Settings.License = LicenseType.Community;

        return Document.Create(doc => doc.Page(page =>
        {
            page.ContinuousSize(80, Unit.Millimetre);
            page.Margin(4, Unit.Millimetre);
            page.DefaultTextStyle(x => x.FontSize(8).FontColor("#111111"));

            page.Content().Column(c =>
            {
                c.Spacing(2);

                if (d.Logo is not null)
                    c.Item().AlignCenter().Height(16, Unit.Millimetre).Image(d.Logo).FitArea();

                c.Item().AlignCenter().Text(d.Entreprise).Bold().FontSize(11);
                foreach (var info in new[] { d.MagasinAdresse ?? d.EntrepriseAdresse, d.MagasinTelephone ?? d.EntrepriseTelephone, string.IsNullOrWhiteSpace(d.Nif) ? null : L.T("NIF : {0}", d.Nif) })
                    if (!string.IsNullOrWhiteSpace(info)) c.Item().AlignCenter().Text(info!).FontSize(7);
                foreach (var ligne in Lignes(d.Entete))
                    c.Item().AlignCenter().Text(ligne).FontSize(7);

                c.Item().PaddingVertical(2).LineHorizontal(0.5f).LineColor(Colors.Grey.Medium);

                c.Item().Row(r =>
                {
                    r.RelativeItem().Text(L.T("Ticket {0}", d.NumeroTicket)).Bold();
                    r.RelativeItem().AlignRight().Text(d.DateVente.ToString("dd/MM/yyyy HH:mm"));
                });
                c.Item().Text($"{d.Magasin} · {d.Caisse}").FontSize(7);
                if (!string.IsNullOrWhiteSpace(d.Client) || (d.ClientDetails?.Count ?? 0) > 0)
                {
                    // Bloc CLIENT : la personne qui achète (et reçoit la marchandise)
                    c.Item().PaddingTop(3).Text(L.T("CLIENT")).Bold().FontSize(7.5f);
                    if (!string.IsNullOrWhiteSpace(d.Client)) c.Item().Text(d.Client!).FontSize(7);
                    foreach (var detail in d.ClientDetails ?? [])
                        c.Item().Text(detail).FontSize(7);
                }
                // Frais de livraison ajoutés au total seulement quand un livreur emporte la vente
                var fraisAvecLivreur = !string.IsNullOrWhiteSpace(d.Livreur) ? d.FraisLivraison : 0m;
                if (!string.IsNullOrWhiteSpace(d.Livreur) || !string.IsNullOrWhiteSpace(d.LieuLivraison) || d.FraisLivraison > 0)
                {
                    // Bloc LIVRAISON : le livreur qui apporte la commande, distinct du client
                    c.Item().PaddingTop(3).Text(L.T("LIVRAISON")).Bold().FontSize(7.5f);
                    if (!string.IsNullOrWhiteSpace(d.Livreur)) c.Item().Text(L.T("Livreur : {0}", d.Livreur)).FontSize(7);
                    if (!string.IsNullOrWhiteSpace(d.LieuLivraison)) c.Item().Text(L.T("Adresse : {0}", d.LieuLivraison)).FontSize(7);
                    var aEncaisser = d.Paiements.Where(p => p.Mode == L.T("Payé au livreur")).Sum(p => p.Montant);
                    if (aEncaisser > 0) c.Item().Text(L.T("À encaisser par le livreur : {0}", M(aEncaisser + fraisAvecLivreur, d.Devise))).FontSize(7).SemiBold();
                }
                if (!string.IsNullOrWhiteSpace(d.Note)) c.Item().Text(L.T("Note : {0}", d.Note)).FontSize(7).Italic();
                if (d.EstAnnule) c.Item().AlignCenter().Text(L.T("*** TICKET ANNULÉ ***")).Bold().FontColor(Colors.Red.Darken2);

                c.Item().PaddingVertical(2).LineHorizontal(0.5f).LineColor(Colors.Grey.Medium);

                foreach (var l in d.Lignes)
                {
                    c.Item().Text(l.Libelle).SemiBold();
                    c.Item().Row(r =>
                    {
                        r.RelativeItem().Text($"{l.Quantite.ToString("0.###", Fr)} x {M(l.PrixUnitaire, "")}{(l.Remise > 0 ? L.T("  (remise -{0})", M(l.Remise, "")) : "")}").FontSize(7);
                        r.ConstantItem(26, Unit.Millimetre).AlignRight().Text(M(l.Montant, d.Devise));
                    });
                }

                c.Item().PaddingVertical(2).LineHorizontal(0.5f).LineColor(Colors.Grey.Medium);

                void Total(string libelle, string valeur, bool gras = false)
                    => c.Item().Row(r =>
                    {
                        var a = r.RelativeItem().Text(libelle);
                        var b = r.ConstantItem(30, Unit.Millimetre).AlignRight().Text(valeur);
                        if (gras) { a.Bold().FontSize(10); b.Bold().FontSize(10); }
                    });

                if (d.TotalRemise > 0) Total(L.T("Remises"), "-" + M(d.TotalRemise, d.Devise));
                Total(L.T("Total HT"), M(d.TotalHT, d.Devise));
                Total(L.T("TVA"), M(d.TotalTVA, d.Devise));
                Total(L.T("TOTAL TTC"), M(d.TotalTTC, d.Devise), gras: true);
                if (fraisAvecLivreur > 0)
                {
                    // Frais encaissés par le livreur : ajoutés au total pour que le client voie ce qu'il paie vraiment
                    Total(L.T("Frais de livraison"), M(fraisAvecLivreur, d.Devise));
                    Total(L.T("TOTAL À PAYER"), M(d.TotalTTC + fraisAvecLivreur, d.Devise), gras: true);
                }

                c.Item().PaddingTop(3).Text(L.T("Règlement")).SemiBold();
                var fraisAAjouter = fraisAvecLivreur;
                foreach (var p in d.Paiements)
                {
                    // Le client paie au livreur les articles + ses frais : les frais s'ajoutent à la première ligne « Payé au livreur »
                    var montant = p.Montant;
                    if (p.Mode == L.T("Payé au livreur") && fraisAAjouter > 0) { montant += fraisAAjouter; fraisAAjouter = 0; }
                    Total($"{p.Mode}{(string.IsNullOrWhiteSpace(p.Reference) ? "" : $" ({p.Reference})")}", M(montant, d.Devise));
                }
                if (d.Rendu > 0) Total(L.T("Rendu monnaie"), M(d.Rendu, d.Devise));

                if (d.Retours is { Count: > 0 } retours)
                {
                    c.Item().PaddingVertical(2).LineHorizontal(0.5f).LineColor(Colors.Grey.Medium);
                    c.Item().Text(L.T("RETOURS")).Bold().FontSize(7.5f);
                    foreach (var r in retours)
                    {
                        c.Item().Text(L.EstAnglais ? $"{r.Numero} of {r.Date:dd/MM/yyyy HH:mm}" : $"{r.Numero} du {r.Date:dd/MM/yyyy HH:mm}").FontSize(7).SemiBold();
                        foreach (var l in r.Lignes)
                            c.Item().Row(x =>
                            {
                                x.RelativeItem().Text($"{l.Quantite.ToString("0.###", Fr)} x {l.Libelle}").FontSize(7);
                                x.ConstantItem(26, Unit.Millimetre).AlignRight().Text("-" + M(l.Montant, d.Devise)).FontSize(7);
                            });
                        c.Item().Text(L.T("Remboursé : {0}", r.Mode)).FontSize(7).Italic();
                    }
                    Total(L.T("TOTAL APRÈS RETOURS"), M(d.TotalTTC - retours.Sum(r => r.Montant), d.Devise), gras: true);
                }

                if (d.Emecef is { } e)
                {
                    // Facture normalisée DGI (Bénin) : éléments de sécurité obligatoires + QR code
                    c.Item().PaddingVertical(2).LineHorizontal(0.5f).LineColor(Colors.Grey.Medium);
                    if (e.Normalisee)
                    {
                        c.Item().AlignCenter().Text(L.T(e.ModeTest ? "FACTURE NORMALISÉE (TEST)" : "FACTURE NORMALISÉE")).Bold();
                        if (!string.IsNullOrWhiteSpace(e.Ifu)) c.Item().Text($"IFU : {e.Ifu}").FontSize(7);
                        c.Item().Text(L.T("Code MECeF/DGI : {0}", e.CodeMecef)).FontSize(7).SemiBold();
                        c.Item().Text($"MECeF NIM : {e.Nim}").FontSize(7);
                        c.Item().Text(L.T("Compteurs : {0}", e.Compteurs)).FontSize(7);
                        c.Item().Text(L.T("Heure MECeF : {0}", e.DateMecef)).FontSize(7);
                        if (QrPng(e.QrCode) is { } qr)
                            c.Item().PaddingTop(2).AlignCenter().Width(26, Unit.Millimetre).Image(qr);
                    }
                    else
                    {
                        c.Item().AlignCenter().Text(L.T("Facture normalisée en attente (DGI)")).FontSize(7).Italic();
                    }
                }

                var pied = Lignes(d.Pied).ToList();
                if (pied.Count == 0) pied.Add(L.T("Merci de votre visite !"));
                c.Item().PaddingTop(6).AlignCenter().Text(pied[0]).Bold();
                foreach (var ligne in pied.Skip(1))
                    c.Item().AlignCenter().Text(ligne);
                if (d.MentionFacture && d.Emecef is not { Normalisee: true })
                    c.Item().AlignCenter().Text(L.T("Ce ticket ne tient pas lieu de facture.")).FontSize(6);
                c.Item().AlignCenter().Text(L.T("Reçu émis avec Finama")).FontSize(6).FontColor(Colors.Grey.Darken1);
            });
        })).GeneratePdf();
    }

    private static byte[]? QrPng(string? texte)
    {
        if (string.IsNullOrWhiteSpace(texte)) return null;
        using var generateur = new QRCoder.QRCodeGenerator();
        using var donnees = generateur.CreateQrCode(texte, QRCoder.QRCodeGenerator.ECCLevel.M);
        return new QRCoder.PngByteQRCode(donnees).GetGraphic(8);
    }

    private static IEnumerable<string> Lignes(string? texte) =>
        (texte ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);
}
