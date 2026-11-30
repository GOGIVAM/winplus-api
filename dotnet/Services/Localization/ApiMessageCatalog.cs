using System.Text.RegularExpressions;

namespace Backend.Services.Localization;

/// <summary>Un message renvoyé au client : code stable, texte français, texte anglais.</summary>
public sealed record ApiMessage(string Code, string Fr, string En)
{
    public string For(string lang) => lang == "en" ? En : Fr;
}

/// <summary>
/// Catalogue des messages que l'API renvoie au client (30/11/2026).
///
/// Les contrôleurs et les services rédigent leurs refus en dur, en français pour la plupart (682 messages distincts
/// relevés), en anglais pour d'autres (156), presque jamais avec un code. Un visiteur anglophone lisait donc du
/// français, et les clients ne pouvaient reconnaître une erreur que par son texte.
///
/// Ce catalogue associe chaque texte connu à un code stable et à ses deux rédactions. Le filtre
/// <see cref="ErrorMessageLocalizationFilter"/> s'en sert à la sortie de toute réponse d'erreur : il ajoute
/// <c>code</c> quand il manque et rédige <c>error</c> / <c>message</c> dans la langue de la requête, sans que les
/// contrôleurs changent. Un message absent du catalogue sort tel quel : rien ne casse, il reste simplement à
/// l'ajouter (le test ApiMessageCatalogTests liste les messages des domaines convertis qui manqueraient).
///
/// Les entrées sont réparties par domaine dans les fichiers ApiMessageCatalog.*.cs.
/// </summary>
public static partial class ApiMessageCatalog
{
    private sealed record Pattern(string Code, Regex Fr, Regex? En, string FrTemplate, string EnTemplate);

    private static readonly Dictionary<string, ApiMessage> ByText = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, ApiMessage> ByCode = new(StringComparer.Ordinal);
    private static readonly List<Pattern> Patterns = new();

    static ApiMessageCatalog()
    {
        RegisterCommon();
        RegisterAuth();
        RegisterPayments();
        RegisterTutoring();
        RegisterCourses();
        RegisterClasses();
        RegisterLearning();
        RegisterCommunity();
        RegisterAdmin();
    }

    /// <summary>Texte ramené à sa forme de comparaison : casse, espaces et point final ignorés.</summary>
    public static string Normalize(string text)
    {
        var t = Regex.Replace(text.Trim(), @"\s+", " ").ToLowerInvariant();
        return t.EndsWith('.') ? t[..^1].TrimEnd() : t;
    }

    /// <summary>
    /// Déclare un message. <paramref name="aliases"/> : autres rédactions du même refus (variante de ponctuation,
    /// tutoiement, ou version dans l'autre langue écrite ailleurs dans le code), reconnues comme ce message.
    /// </summary>
    private static void Add(string code, string fr, string en, params string[] aliases)
    {
        var message = new ApiMessage(code, fr, en);
        ByCode.TryAdd(code, message);
        foreach (var text in aliases.Append(fr).Append(en))
            ByText.TryAdd(Normalize(text), message);
    }

    /// <summary>
    /// Autre rédaction française du même refus, qui doit RESTER telle quelle en français : le tutoiement des écrans de
    /// l'élève et du professeur est voulu, le catalogue ne le transforme pas en vouvoiement. Même code, même anglais.
    /// </summary>
    private static void AddVariant(string code, string fr, string en) => ByText.TryAdd(Normalize(fr), new ApiMessage(code, fr, en));

    /// <summary>
    /// Déclare un message à valeur insérée. Dans les gabarits, <c>{0}</c>, <c>{1}</c>… désignent les valeurs ; le
    /// motif de reconnaissance en est déduit (chaque valeur est capturée telle quelle et recopiée).
    /// </summary>
    private static void AddPattern(string code, string frTemplate, string enTemplate, string? sourceTemplate = null)
    {
        static Regex ToRegex(string template)
        {
            var escaped = Regex.Escape(Normalize(template));
            // Regex.Escape transforme « {0} » en « \{0} » : chaque valeur devient un groupe nommé.
            var body = Regex.Replace(escaped, @"\\\{(\d+)}", m => $"(?<v{m.Groups[1].Value}>.+?)");
            return new Regex("^" + body + "$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(50));
        }
        var source = sourceTemplate ?? frTemplate;
        Patterns.Add(new Pattern(code, ToRegex(source), sourceTemplate == null ? ToRegex(enTemplate) : null, frTemplate, enTemplate));
        ByCode.TryAdd(code, new ApiMessage(code, frTemplate, enTemplate));
    }

    /// <summary>Message du catalogue correspondant à ce texte, valeurs insérées reportées dans les deux langues.</summary>
    public static ApiMessage? Find(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var key = Normalize(text);
        if (ByText.TryGetValue(key, out var exact)) return exact;
        // Les valeurs sont relues dans le texte d'origine (casse conservée), dont on retire seulement le point final.
        var original = Regex.Replace(text.Trim(), @"\s+", " ");
        if (original.EndsWith('.')) original = original[..^1].TrimEnd();
        foreach (var p in Patterns)
        {
            try
            {
                var m = p.Fr.Match(original);
                if (!m.Success && p.En != null) m = p.En.Match(original);
                if (!m.Success) continue;
                string Fill(string template) => Regex.Replace(template, @"\{(\d+)}", g => m.Groups["v" + g.Groups[1].Value].Value);
                return new ApiMessage(p.Code, Fill(p.FrTemplate), Fill(p.EnTemplate));
            }
            catch (RegexMatchTimeoutException) { /* texte pathologique : laissé tel quel */ }
        }
        return null;
    }

    /// <summary>Message d'un code (pour les contrôleurs qui passeront au code directement).</summary>
    public static ApiMessage? ByCodeOrNull(string code) => ByCode.GetValueOrDefault(code);

    /// <summary>Nombre de messages et de motifs déclarés (tests).</summary>
    public static (int Messages, int Patterns) Count => (ByCode.Count, Patterns.Count);
}
