using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace PlayAsTV;

internal enum EtatFlux { Inactif, Attente, Lecture, AppareilRefuse, Abonnement, Erreur, Expire }

internal sealed record EtatVideo(int ReadyState, bool Paused, bool Ended, bool Seeking, bool Error);

internal sealed record ReleveVideos(string Url, EtatVideo[] Videos)
{
    public bool EnLecture =>
        Uri.TryCreate(Url, UriKind.Absolute, out var uri)
        && uri.AbsolutePath.Contains("/stream/", StringComparison.OrdinalIgnoreCase)
        && Videos.Any(v => v.ReadyState >= 3 && !v.Paused && !v.Ended && !v.Seeking && !v.Error);

    public static async Task<ReleveVideos> LireAsync(CoreWebView2 coeur)
    {
        const string script = """
            ({
              Url: location.href,
              Videos: Array.from(document.querySelectorAll("video"), v => ({
                ReadyState: v.readyState, Paused: v.paused, Ended: v.ended, Seeking: v.seeking, Error: !!v.error
              }))
            })
            """;
        var json = await coeur.ExecuteScriptAsync(script);
        return JsonSerializer.Deserialize<ReleveVideos>(json) ?? new ReleveVideos(coeur.Source, []);
    }
}

/// <summary>
/// Vérifie qu'une navigation vers le flux produit vraiment une vidéo en lecture.
/// Le refus explicite du service prime sur la présence d'une vidéo.
/// </summary>
internal sealed class FluxDiagnostic : IDisposable
{
    private const int DureeSecondes = 90;

    private readonly System.Windows.Forms.Timer _sondage = new() { Interval = 2000 };
    private CoreWebView2? _coeur;
    private DateTime _echeanceUtc;
    private int _generation;
    private bool _sondageEnCours;
    private int _dernierHttp;
    private Func<string, bool>? _estFiche;

    public event Action<string>? Verdict;
    public EtatFlux Etat { get; private set; }

    public FluxDiagnostic()
    {
        _sondage.Tick += (_, _) => _ = SonderAsync();
    }

    public void Attacher(CoreWebView2 coeur)
    {
        _coeur = coeur;
    }

    public void ReconnaitreFiche(Func<string, bool> estFiche)
    {
        _estFiche = estFiche;
    }

    public void NoterHttp(int http)
    {
        _dernierHttp = http;
    }

    /// <summary>Relance l'observation à chaque navigation vers stream_url.</summary>
    public void Demarrer()
    {
        _generation++;
        Etat = EtatFlux.Attente;
        _dernierHttp = 0;
        _echeanceUtc = DateTime.UtcNow.AddSeconds(DureeSecondes);
        _sondage.Start();
        Verdict?.Invoke(
            "Video stream: waiting — no HTML5 playback yet ("
            + DureeSecondes.ToString(CultureInfo.InvariantCulture) + "s probe)");
    }

    public void Dispose()
    {
        _generation++;
        _sondage.Stop();
        _sondage.Dispose();
    }

    private void Terminer(EtatFlux etat, string message)
    {
        Etat = etat;
        _sondage.Stop();
        Verdict?.Invoke(message);
    }

    public void NoterReponseSession(int status, string corps)
    {
        if (status is < 400 or >= 500 || Etat == EtatFlux.AppareilRefuse)
            return;

        try
        {
            using var document = JsonDocument.Parse(corps);
            var racine = document.RootElement;
            if (racine.ValueKind == JsonValueKind.Object && racine.TryGetProperty("code", out var code)
                && code.ValueKind == JsonValueKind.String && code.ValueEquals("DeviceTypeNotAllowed"))
            {
                Terminer(EtatFlux.AppareilRefuse, "Cloud unavailable on this device (DeviceTypeNotAllowed)");
            }
        }
        catch (JsonException)
        {
            // Une réponse tronquée ou non JSON ne suffit pas pour conclure à un refus.
        }
    }

    public bool LectureConfirmee(ReleveVideos? dernier) =>
        Etat == EtatFlux.Lecture
        || (Etat is (EtatFlux.Inactif or EtatFlux.Attente or EtatFlux.Expire) && dernier?.EnLecture == true);

    private async Task SonderAsync()
    {
        if (Etat != EtatFlux.Attente || _sondageEnCours || _coeur is null)
            return;

        var generation = _generation;
        bool Obsolete() => generation != _generation || Etat != EtatFlux.Attente;
        _sondageEnCours = true;
        try
        {
            var releve = await ReleveVideos.LireAsync(_coeur);
            if (Obsolete())
                return;
            Journal.Flux("vidéos=" + releve.Videos.Length.ToString(CultureInfo.InvariantCulture)
                + " readyState=" + string.Join(",", releve.Videos.Select(v => v.ReadyState)));

            if (releve.EnLecture)
            {
                Terminer(EtatFlux.Lecture, "Video stream: playing — active video on the stream page");
                return;
            }

            var texte = await PageWeb.TexteAsync(_coeur.ExecuteScriptAsync, 8000);
            if (Obsolete())
                return;
            if (ContientMurAbonnement(texte))
            {
                var jouable = _estFiche?.Invoke(_coeur.Source) == true && await ABoutonLancementAsync(_coeur);
                if (Obsolete())
                    return;
                if (!jouable)
                {
                    Terminer(EtatFlux.Abonnement, "Video stream: subscription wall — upgrade / subscribe text on screen");
                    return;
                }
            }
            if (ContientErreurFlux(texte))
            {
                Terminer(EtatFlux.Erreur, "Video stream: page error — visible failure text");
                return;
            }

            if (DateTime.UtcNow < _echeanceUtc)
                return;

            var sb = new StringBuilder();
            sb.AppendLine("STREAM FAIL: no active video on the stream page within 90 s.");
            sb.Append("URL: ").AppendLine(_coeur.Source);
            sb.Append("HTTP: ").AppendLine(_dernierHttp.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("Visible text:");
            sb.Append(texte.Length <= 2000 ? texte : texte[..2000]);
            Journal.Flux(sb.ToString().TrimEnd());
            Terminer(EtatFlux.Expire, "Video stream: failed — no active video within 90s");
        }
        catch (Exception ex)
        {
            Journal.Erreur(ex, "Sonde du flux vidéo");
        }
        finally
        {
            _sondageEnCours = false;
        }
    }

    private static bool ContientErreurFlux(string texte)
    {
        string[] mots = ["erreur", "error", "impossible", "pas compatible", "réessayer"];
        foreach (var mot in mots)
        {
            if (texte.Contains(mot, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static bool ContientMurAbonnement(string texte)
    {
        string[] mots = ["mise à niveau", "passez à", "abonnez-vous", "abonnement requis"];
        foreach (var mot in mots)
        {
            if (texte.Contains(mot, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>Une fiche avec un bouton Jouer / Play n'est pas un mur d'abonnement.</summary>
    private static async Task<bool> ABoutonLancementAsync(CoreWebView2 coeur)
    {
        const string script = """
            (function () {
              function lancement(texte) {
                if (texte === "jouer" || texte === "play" || texte === "lancer" || texte === "diffuser" || texte === "stream")
                  return true;
                if (texte.indexOf("jouer") === 0 || texte.indexOf("play") === 0 || texte.indexOf("lancer") === 0)
                  return true;
                var cloud = texte.indexOf("cloud") !== -1;
                return cloud && (texte.indexOf("jouer") !== -1 || texte.indexOf("play") !== -1 || texte.indexOf("stream") !== -1);
              }
              var noeuds = document.querySelectorAll("button, a, [role='button']");
              for (var i = 0; i < noeuds.length; i++) {
                var texte = (noeuds[i].innerText || "").replace(/\s+/g, " ").trim().toLowerCase();
                if (texte.length === 0 || texte.length > 80) continue;
                if (lancement(texte)) return true;
              }
              return false;
            })()
            """;

        var json = await coeur.ExecuteScriptAsync(script);
        return string.Equals(json, "true", StringComparison.Ordinal);
    }
}
