using Finama.API.Localisation;

namespace Finama.API.Middleware;

/// <summary>
/// Langue de la requête (Accept-Language, ou « ?l=en » sur les liens publics) : fr par défaut, en.
/// Ne change que la culture d'interface (CurrentUICulture) : les formats de saisie et de calcul ne bougent pas.
/// En anglais, les messages des réponses JSON (« message », « erreurs »…) sont traduits à la sortie :
/// les services gardent leurs messages en français, qui servent de clés.
/// </summary>
public class LangueMiddleware(RequestDelegate next)
{
    private const int TailleMaxTraduite = 512 * 1024;

    public async Task InvokeAsync(HttpContext context)
    {
        var anglais = Langue.Detecter(context.Request) == "en";
        System.Globalization.CultureInfo.CurrentUICulture = anglais ? Langue.Anglais : Langue.Francais;
        if (!anglais) { await next(context); return; }

        var original = context.Response.Body;
        using var tampon = new MemoryStream();
        context.Response.Body = tampon;
        try { await next(context); }
        finally { context.Response.Body = original; }

        tampon.Position = 0;
        if (context.Response.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true
            && tampon.Length is > 0 and < TailleMaxTraduite
            && Langue.TraduireJson(tampon.ToArray()) is { } traduit)
        {
            context.Response.ContentLength = traduit.Length;
            await original.WriteAsync(traduit, context.RequestAborted);
            return;
        }
        await tampon.CopyToAsync(original, context.RequestAborted);
    }
}

public static class LangueMiddlewareExtensions
{
    public static IApplicationBuilder UseLangue(this IApplicationBuilder app) => app.UseMiddleware<LangueMiddleware>();
}
