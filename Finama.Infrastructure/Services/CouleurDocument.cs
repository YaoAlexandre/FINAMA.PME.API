using System.Globalization;

namespace Finama.Infrastructure.Services;

/// <summary>Couleur principale des factures et devis (réglage de l'entreprise, abonnés payants).</summary>
public static class CouleurDocument
{
    /// <summary>Couleur choisie si elle est valide (#RRGGBB), sinon la couleur par défaut du document.</summary>
    public static string Principale(string? choisie, string parDefaut)
        => choisie is { Length: 7 } c && c[0] == '#' && int.TryParse(c[1..], NumberStyles.HexNumber, null, out _) ? c : parDefaut;

    /// <summary>Teinte très claire de la couleur (fonds de cartouches) : 90 % de blanc.</summary>
    public static string Claire(string hex)
    {
        int Canal(int i) => Convert.ToInt32(hex.Substring(i, 2), 16);
        int Melange(int v) => (int)Math.Round(v + (255 - v) * 0.9);
        return $"#{Melange(Canal(1)):X2}{Melange(Canal(3)):X2}{Melange(Canal(5)):X2}";
    }
}
