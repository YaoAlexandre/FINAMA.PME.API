using System.Collections.Concurrent;

namespace Finama.Infrastructure.Services;

/// <summary>
/// Mémoire des envois d'e-mails ratés de la dernière heure (clé Resend refusée, service indisponible…),
/// pour alerter le SuperAdmin : sans e-mail, les clients ne reçoivent plus leur code de connexion.
/// </summary>
public static class SuiviEmails
{
    private static readonly ConcurrentQueue<(DateTime Quand, string Raison)> Echecs = new();

    /// <summary>Dernier envoi réussi (UTC), null si aucun depuis le démarrage de l'API.</summary>
    public static DateTime? DernierSucces { get; private set; }

    public static void Succes() => DernierSucces = DateTime.UtcNow;

    public static void Echec(string raison)
    {
        Echecs.Enqueue((DateTime.UtcNow, raison));
        while (Echecs.TryPeek(out var plusAncien) && plusAncien.Quand < DateTime.UtcNow.AddHours(-1))
            Echecs.TryDequeue(out _);
    }

    /// <summary>Échecs depuis cette date, et la raison du plus récent.</summary>
    public static (int Nombre, string? DerniereRaison) Depuis(DateTime depuis)
    {
        var liste = Echecs.Where(e => e.Quand >= depuis).ToList();
        return (liste.Count, liste.LastOrDefault().Raison);
    }

    /// <summary>Raison lisible à partir de la réponse de Resend.</summary>
    public static string Expliquer(int statut, string? details)
    {
        var d = details ?? "";
        if (statut == 401 || statut == 403 || d.Contains("API key is invalid", StringComparison.OrdinalIgnoreCase))
            return "Clé Resend refusée : créez une nouvelle clé sur resend.com et mettez-la dans le .env du serveur.";
        if (d.Contains("domain", StringComparison.OrdinalIgnoreCase) && d.Contains("verif", StringComparison.OrdinalIgnoreCase))
            return "Domaine d'envoi non vérifié chez Resend.";
        if (statut == 429)
            return "Limite d'envoi Resend atteinte (quota ou trop d'envois d'un coup).";
        if (statut >= 500)
            return $"Resend indisponible (erreur {statut}).";
        return $"Resend a refusé l'envoi (erreur {statut}).";
    }
}
