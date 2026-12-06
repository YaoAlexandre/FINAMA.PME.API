using Finama.Core.Entities;
using Finama.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Finama.Infrastructure.Services.Commercials;

/// <summary>
/// Format des numéros de devis. Réglable par les abonnés payants (préfixe, année, nombre de chiffres) ;
/// pendant l'essai : DEV-2026-0001. Une seule séquence « DEV » : changer de préfixe ne remet pas le compteur à zéro.
/// </summary>
public static class NumerotationDevis
{
    public sealed record Format(string Prefixe, bool AvecAnnee, int Chiffres);

    public static readonly Format ParDefaut = new("DEV", true, 4);
    private const string CleSequence = "DEV";

    public static Format De(Tenant t) => t.Plan == PlanAbonnement.Trial
        ? ParDefaut
        : new(string.IsNullOrWhiteSpace(t.DevisPrefixe) ? "DEV" : t.DevisPrefixe, t.DevisAvecAnnee, Math.Clamp(t.DevisChiffres, 3, 6));

    public static string Numero(Format f, int annee, int n)
    {
        var compteur = n.ToString().PadLeft(f.Chiffres, '0');
        return f.AvecAnnee ? $"{f.Prefixe}-{annee}-{compteur}" : $"{f.Prefixe}-{compteur}";
    }

    /// <summary>Année de la séquence : 0 quand l'année ne figure pas dans le numéro (compteur continu).</summary>
    public static int AnneeSequence(Format f, int annee) => f.AvecAnnee ? annee : 0;

    /// <summary>Prochain numéro libre (à appeler dans une transaction).</summary>
    public static async Task<string> ProchainAsync(AppDbContext db, Guid tenantId, Format f, int annee)
    {
        while (true)
        {
            var n = await db.ProchainNumeroAsync(tenantId, CleSequence, AnneeSequence(f, annee));
            var numero = Numero(f, annee, n);
            if (!await db.Devis.IgnoreQueryFilters().AnyAsync(d => d.TenantId == tenantId && d.Numero == numero))
                return numero;
        }
    }

    /// <summary>Numéro qui sera attribué au prochain devis (sans le réserver).</summary>
    public static async Task<int> ProchainCompteurAsync(AppDbContext db, Guid tenantId, Format f, int annee)
    {
        var a = AnneeSequence(f, annee);
        var dernier = (await db.Database.SqlQueryRaw<int>(
            "SELECT DernierNumero AS [Value] FROM SequencesComptables WHERE TenantId = {0} AND Cle = {1} AND Annee = {2}",
            tenantId, CleSequence, a).ToListAsync()).Cast<int?>().FirstOrDefault();
        return (dernier ?? 0) + 1;
    }

    /// <summary>Fixe le compteur pour que le prochain devis porte ce numéro (reprise d'une numérotation papier).</summary>
    public static async Task DefinirProchainAsync(AppDbContext db, Guid tenantId, Format f, int annee, int prochain)
    {
        var a = AnneeSequence(f, annee);
        await db.Database.ExecuteSqlRawAsync(@"
IF EXISTS (SELECT 1 FROM SequencesComptables WITH (UPDLOCK, HOLDLOCK) WHERE TenantId = {0} AND Cle = {1} AND Annee = {2})
    UPDATE SequencesComptables SET DernierNumero = {3} WHERE TenantId = {0} AND Cle = {1} AND Annee = {2};
ELSE
    INSERT INTO SequencesComptables (Id, TenantId, Cle, Annee, DernierNumero) VALUES (NEWID(), {0}, {1}, {2}, {3});",
            tenantId, CleSequence, a, prochain - 1);
    }
}
