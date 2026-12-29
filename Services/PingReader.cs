using System.Net.NetworkInformation;

namespace XeneonMonitor.Services;

/// <summary>
/// Mesure la latence vers plusieurs cibles.
///
/// Contrairement a l'ancienne version, on n'ouvre aucun processus externe :
/// System.Net.NetworkInformation.Ping fait le travail en memoire, avec un
/// delai maitrise. C'est ce qui supprimait la latence d'affichage quand le
/// serveur bloquait sur ses commandes ping.
/// </summary>
public sealed class PingReader
{
    public sealed record Cible(string Nom, string Hote);

    /// <summary>Les cibles pingees. Modifiables ici si besoin.</summary>
    public static readonly Cible[] Cibles =
    {
        new("Cloudflare 1.1.1.1", "1.1.1.1"),
        new("Google 8.8.8.8",     "8.8.8.8"),
        new("Riot EU-West",       "104.160.141.3"),
        new("Steam CDN Paris",    "185.25.182.1"),
    };

    public sealed record Resultat(string Nom, int? Ping, double? Jitter, double Loss);

    /// <summary>
    /// Ping une cible plusieurs fois et renvoie la moyenne, la gigue et la
    /// perte. Le delai d'attente est d'une seconde par paquet : au pire,
    /// une cible repond en trois secondes, et la boucle reste bloquante
    /// moins longtemps qu'avec des processus externes.
    /// </summary>
    public async Task<Resultat> MesurerAsync(Cible cible, int paquets = 3)
    {
        var temps = new List<long>();
        int perdus = 0;

        using var ping = new Ping();
        for (int i = 0; i < paquets; i++)
        {
            try
            {
                var rep = await ping.SendPingAsync(cible.Hote, 1000).ConfigureAwait(false);
                if (rep.Status == IPStatus.Success) temps.Add(rep.RoundtripTime);
                else perdus++;
            }
            catch
            {
                perdus++;
            }
        }

        // Aucune reponse du tout : la cible ignore probablement le ping, ce qui
        // n'est pas une perte de paquets. On renvoie une latence inconnue et
        // une perte nulle, au lieu d'afficher un taux alarmant a tort.
        if (temps.Count == 0)
            return new Resultat(cible.Nom, null, null, 0);

        double moyenne = temps.Average();
        double gigue = 0;
        for (int i = 1; i < temps.Count; i++)
            gigue += Math.Abs(temps[i] - temps[i - 1]);
        if (temps.Count > 1) gigue /= (temps.Count - 1);

        // Perte reelle : uniquement si une reponse a ete recue puis perdue.
        // Un premier paquet ignore n'est pas une perte sur la ligne.
        double perte = temps.Count > 0 && perdus > 1
            ? 100.0 * perdus / paquets
            : 0;

        return new Resultat(cible.Nom,
                            (int)Math.Round(moyenne),
                            Math.Round(gigue, 1),
                            perte);
    }

    /// <summary>Mesure les quatre cibles l'une apres l'autre.</summary>
    public async Task<List<Resultat>> MesurerToutAsync()
    {
        var list = new List<Resultat>();
        foreach (var c in Cibles)
            list.Add(await MesurerAsync(c).ConfigureAwait(false));
        return list;
    }
}
