using QuestPDF.Drawing;

namespace Backend.Services;

/// <summary>
/// Identité WinPlus des documents PDF (08/12/2026) : couleurs du site (frontend/src/styles/global.css), police
/// Archivo et logo, embarqués dans Assets/ pour un rendu identique en local et en production (conteneur Linux).
/// Si la police manque, QuestPDF retombe sur Arial ; si le logo manque, l'en-tête s'en passe.
/// </summary>
public static class WinPlusPdfBrand
{
    public const string Ink = "#0F2A35";
    public const string Turquoise = "#33BBAF";
    public const string Blue = "#3E7CAF";
    public const string Cream = "#F4F6F7";
    public const string Muted = "#5B6B73";
    public const string Line = "#D9E1E4";
    public const string FontFamily = "Archivo";
    public const string Slogan = "Ta réussite, notre mission.";
    public const string SloganEn = "Your success, our mission.";

    private static readonly object Gate = new();
    private static bool _fontsLoaded;
    private static byte[]? _logo;
    private static bool _logoLoaded;

    private static string AssetPath(params string[] parts) =>
        Path.Combine(new[] { AppContext.BaseDirectory, "Assets" }.Concat(parts).ToArray());

    /// <summary>Enregistre Archivo auprès de QuestPDF (une seule fois).</summary>
    public static void EnsureFonts()
    {
        if (_fontsLoaded) return;
        lock (Gate)
        {
            if (_fontsLoaded) return;
            foreach (var style in new[] { "Regular", "Bold", "Italic", "BoldItalic" })
            {
                var path = AssetPath("Fonts", $"Archivo-{style}.ttf");
                if (!File.Exists(path)) continue;
                using var stream = File.OpenRead(path);
                FontManager.RegisterFont(stream);
            }
            _fontsLoaded = true;
        }
    }

    /// <summary>Logo WinPlus (PNG), ou null s'il n'est pas déployé.</summary>
    public static byte[]? Logo
    {
        get
        {
            if (_logoLoaded) return _logo;
            lock (Gate)
            {
                if (!_logoLoaded)
                {
                    var path = AssetPath("winplus-logo.png");
                    _logo = File.Exists(path) ? File.ReadAllBytes(path) : null;
                    _logoLoaded = true;
                }
            }
            return _logo;
        }
    }
}
