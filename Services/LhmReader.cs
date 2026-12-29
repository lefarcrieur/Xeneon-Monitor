using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XeneonMonitor.Services;

/// <summary>
/// Lit les capteurs publies par LibreHardwareMonitor sur son serveur web local.
///
/// LibreHardwareMonitor reste necessaire : aucune API Windows n'expose les
/// temperatures ni les puissances sans pilote. Il doit tourner en
/// administrateur, avec « Remote Web Server » demarre sur le port 8085.
///
/// Le fichier JSON est un arbre : chaque noeud porte un « Text », une
/// « Value » sous forme de TEXTE (« 64,6 °C ») et un « Children ». On
/// repere les capteurs par leur nom, jamais par leur position.
/// </summary>
public sealed class LhmReader
{
    private const string Url = "http://127.0.0.1:8085/data.json";
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(3) };

    public bool Available { get; private set; }

    /// <summary>Motifs : (nom attendu, type exige, cle de sortie).</summary>
    private static readonly (string Pattern, string Type, string Key)[] Patterns =
    {
        // ---- processeur ----
        (@"tctl/tdie",            "Temperature", "cpu_temp"),
        (@"tdctl/tdie",           "Temperature", "cpu_temp"),
        (@"cpu package",          "Temperature", "cpu_temp"),
        (@"core average",         "Temperature", "cpu_temp"),
        (@"^cpu \(.*\)$",         "Temperature", "cpu_temp"),
        (@"^ccd\s*\d*$",          "Temperature", "cpu_ccd_temp"),
        (@"^cpu ccd",             "Temperature", "cpu_ccd_temp"),
        (@"^package$",            "Power",       "cpu_ppt"),
        (@"cpu package",          "Power",       "cpu_ppt"),
        (@"^cores$",              "Power",       "cpu_power"),

        // ---- carte graphique ----
        (@"^gpu core$",           "Temperature", "gpu_temp"),
        (@"^gpu edge$",           "Temperature", "gpu_temp"),
        (@"^gpu die$",            "Temperature", "gpu_temp"),
        (@"^gpu temperature$",    "Temperature", "gpu_temp"),
        (@"hot ?spot",            "Temperature", "gpu_hotspot"),
        (@"memory junction",      "Temperature", "gpu_mem_temp"),
        (@"^gpu memory$",         "Temperature", "gpu_mem_temp"),
        (@"^gpu package$",        "Power",       "gpu_power"),
        (@"^gpu power$",          "Power",       "gpu_power"),
        (@"^gpu board power$",    "Power",       "gpu_power"),
        (@"^gpu core$",           "Load",        "gpu_load"),
        (@"^gpu core$",           "Clock",       "gpu_clock"),

        // ---- memoire vive ----
        (@"^dimm #?\d+$",         "Temperature", "ram_temp"),
    };

    /// <summary>Interroge LHM et renvoie les capteurs reconnus.</summary>
    public Dictionary<string, double> Read()
    {
        var found = new Dictionary<string, double>();
        try
        {
            string json = _http.GetStringAsync(Url).GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(json);
            Available = true;

            var values = new List<(string zone, string name, string type, double value)>();
            Walk(doc.RootElement, "", values);

            // Une meme cle peut correspondre a plusieurs capteurs : on garde
            // le plus eleve, ce qui donne la sonde la plus representative.
            foreach (var v in values)
            {
                foreach (var (pattern, type, key) in Patterns)
                {
                    if (!string.Equals(type, v.type, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!Regex.IsMatch(v.name, pattern, RegexOptions.IgnoreCase)) continue;

                    if (!found.TryGetValue(key, out double prev) || v.value > prev)
                        found[key] = v.value;
                    break;
                }
            }
        }
        catch
        {
            Available = false;
        }
        return found;
    }

    /// <summary>
    /// Aplatit l'arbre : chaque feuille porte un nom, un type et une valeur.
    /// On retient la zone racine (CPU, GPU, Memory) pour lever les homonymies.
    /// </summary>
    private static void Walk(JsonElement node, string zone, List<(string, string, string, double)> acc)
    {
        if (node.ValueKind != JsonValueKind.Object) return;

        string text = node.TryGetProperty("Text", out var t) ? (t.GetString() ?? "") : "";
        string type = node.TryGetProperty("Type", out var ty) ? (ty.GetString() ?? "") : "";

        string z = zone;
        if (text is "CPU" or "GPU" or "Motherboard" or "Storage" or "Memory" or "SuperIO")
            z = text;

        bool hasChildren = node.TryGetProperty("Children", out var children)
                           && children.ValueKind == JsonValueKind.Array
                           && children.GetArrayLength() > 0;

        if (!hasChildren)
        {
            string raw = node.TryGetProperty("Value", out var v) ? (v.GetString() ?? "") : "";
            double? val = Parse(raw);
            if (!string.IsNullOrWhiteSpace(text) && val.HasValue)
                acc.Add((z, text, type, val.Value));
            return;
        }

        foreach (var child in children.EnumerateArray())
            Walk(child, z, acc);
    }

    /// <summary>« 64,6 °C » -> 64.6 ;  « 1 234,5 MHz » -> 1234.5</summary>
    private static double? Parse(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string clean = raw.Replace("\u00a0", "").Replace(" ", "");
        var m = Regex.Match(clean, @"-?\d+(?:[.,]\d+)?");
        if (!m.Success) return null;
        return double.TryParse(m.Value.Replace(',', '.'),
                               NumberStyles.Float, CultureInfo.InvariantCulture, out double d)
               ? d : null;
    }

    // ------------------------------------------------------------ lecture GPU
    /// <summary>
    /// Lit la carte graphique par nvidia-smi si elle est presente. C'est la
    /// seule source fiable pour la puissance et la VRAM ; sur AMD ou Intel
    /// cette methode renvoie une liste vide et LHM prend le relais.
    /// </summary>
    public Dictionary<string, double> NvidiaSmi()
    {
        var result = new Dictionary<string, double>();
        try
        {
            const string query = "name,utilization.gpu,temperature.gpu,memory.used,memory.total,power.draw,power.limit,clocks.current.graphics,temperature.memory";
            var psi = new System.Diagnostics.ProcessStartInfo("nvidia-smi",
                $"--query-gpu={query} --format=csv,noheader,nounits")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = System.Diagnostics.Process.Start(psi);
            if (p is null) return result;
            string line = p.StandardOutput.ReadLine() ?? "";
            p.WaitForExit(3000);

            var parts = line.Split(',').Select(x => x.Trim()).ToArray();
            if (parts.Length < 9) return result;

            result["name_num"] = 0;
            result["gpu_name"] = 0;   // le nom est traite a part
            Try(parts, 1, result, "gpu_load");
            Try(parts, 2, result, "gpu_temp");
            Try(parts, 3, result, "vram_used_mb");
            Try(parts, 4, result, "vram_total_mb");
            Try(parts, 5, result, "gpu_watt");
            Try(parts, 6, result, "gpu_watt_limit");
            Try(parts, 7, result, "gpu_clock_mhz");
            Try(parts, 8, result, "gpu_mem_temp");
            result["_gpu_name"] = 0;
            result.Remove("_gpu_name");
        }
        catch { }
        return result;
    }

    private static void Try(string[] parts, int index, Dictionary<string, double> target, string key)
    {
        if (index >= parts.Length) return;
        if (double.TryParse(parts[index], NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
            target[key] = v;
    }

    /// <summary>Le nom de la carte, tel que nvidia-smi le renvoie.</summary>
    public string NvidiaName()
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("nvidia-smi",
                "--query-gpu=name --format=csv,noheader")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = System.Diagnostics.Process.Start(psi);
            if (p is null) return "";
            string line = p.StandardOutput.ReadLine() ?? "";
            p.WaitForExit(3000);
            return line.Trim().Replace("NVIDIA ", "");
        }
        catch { return ""; }
    }
}
