using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Finama.API.Emecef;

/// <summary>Erreur renvoyée par la DGI ou réseau indisponible : message lisible pour le commerçant.</summary>
public sealed class EmecefException(string message) : Exception(message);

/// <summary>
/// Appels HTTP à l'API e-MECeF de la DGI (Bénin). Une facture se fait en deux temps :
/// 1) POST api/invoice → uid et totaux calculés par la DGI ; 2) PUT api/invoice/{uid}/confirm → code MECeF, QR code, compteurs.
/// Une demande non confirmée est abandonnée par la DGI au bout de quelques minutes.
/// </summary>
public sealed class EmecefClient(IHttpClientFactory fabrique, IConfiguration config)
{
    public const string NomClientHttp = "emecef";

    // Adresses officielles (modifiables par la configuration Emecef:UrlTest / Emecef:UrlProduction)
    private const string UrlTestDefaut = "https://developper.impots.bj/sygmef-emcf/api/";
    private const string UrlProductionDefaut = "https://sygmef.impots.bj/emcf/api/";

    public string UrlBase(bool modeTest)
    {
        var url = modeTest ? config["Emecef:UrlTest"] ?? UrlTestDefaut : config["Emecef:UrlProduction"] ?? UrlProductionDefaut;
        return url.EndsWith('/') ? url : url + "/";
    }

    public Task<StatutDgi> StatutAsync(bool modeTest, string jeton, CancellationToken ct)
        => EnvoyerAsync<StatutDgi>(HttpMethod.Get, modeTest, jeton, "info/status", null, ct);

    public async Task<ReponseFactureDgi> CreerFactureAsync(bool modeTest, string jeton, DemandeFactureDgi demande, CancellationToken ct)
    {
        var r = await EnvoyerAsync<ReponseFactureDgi>(HttpMethod.Post, modeTest, jeton, "invoice", demande, ct);
        if (!string.IsNullOrWhiteSpace(r.CodeErreur) || string.IsNullOrWhiteSpace(r.Uid))
            throw new EmecefException($"Refus de la DGI : {r.MessageErreur ?? r.CodeErreur ?? "réponse sans identifiant"}");
        return r;
    }

    public async Task<ElementsSecuriteDgi> ConfirmerAsync(bool modeTest, string jeton, string uid, CancellationToken ct)
    {
        var r = await EnvoyerAsync<ElementsSecuriteDgi>(HttpMethod.Put, modeTest, jeton, $"invoice/{Uri.EscapeDataString(uid)}/confirm", null, ct);
        if (!string.IsNullOrWhiteSpace(r.CodeErreur) || string.IsNullOrWhiteSpace(r.CodeMecef))
            throw new EmecefException($"Confirmation refusée par la DGI : {r.MessageErreur ?? r.CodeErreur ?? "pas de code MECeF"}");
        return r;
    }

    /// <summary>Abandonne une demande envoyée mais pas confirmée (ex. total différent de celui de la caisse).</summary>
    public Task<ElementsSecuriteDgi> AbandonnerAsync(bool modeTest, string jeton, string uid, CancellationToken ct)
        => EnvoyerAsync<ElementsSecuriteDgi>(HttpMethod.Put, modeTest, jeton, $"invoice/{Uri.EscapeDataString(uid)}/cancel", null, ct);

    private async Task<T> EnvoyerAsync<T>(HttpMethod methode, bool modeTest, string jeton, string chemin, object? corps, CancellationToken ct)
    {
        var http = fabrique.CreateClient(NomClientHttp);
        using var requete = new HttpRequestMessage(methode, UrlBase(modeTest) + chemin);
        requete.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jeton);
        if (corps is not null) requete.Content = JsonContent.Create(corps, corps.GetType());

        HttpResponseMessage reponse;
        try
        {
            reponse = await http.SendAsync(requete, ct);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new EmecefException("Serveur de la DGI injoignable (connexion internet ou service e-MECeF indisponible).");
        }

        using (reponse)
        {
            if (reponse.StatusCode == HttpStatusCode.Unauthorized)
                throw new EmecefException("Jeton e-MECeF refusé par la DGI (expiré ou incorrect).");
            if ((int)reponse.StatusCode >= 500)
                throw new EmecefException($"Serveur de la DGI indisponible (erreur {(int)reponse.StatusCode}). Renvoyez le ticket plus tard.");
            if (!reponse.IsSuccessStatusCode)
            {
                var texte = await reponse.Content.ReadAsStringAsync(ct);
                throw new EmecefException($"Erreur DGI ({(int)reponse.StatusCode}) : {Raccourcir(texte)}");
            }
            return await reponse.Content.ReadFromJsonAsync<T>(ct)
                   ?? throw new EmecefException("Réponse vide de la DGI.");
        }
    }

    private static string Raccourcir(string s) => s.Length <= 200 ? s : s[..200] + "…";
}
