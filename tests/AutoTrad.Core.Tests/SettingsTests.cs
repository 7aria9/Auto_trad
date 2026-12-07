using AutoTrad.Core.Pipeline;
using AutoTrad.Core.Translation;

namespace AutoTrad.Core.Tests;

// Modifie AppSettings.UserDirectory (statique) : regroupé dans une collection pour ne pas tourner en parallèle.
[Collection("UserDirectory")]
public class SettingsTests : IDisposable
{
    private readonly string _previous = AppSettings.UserDirectory;
    private readonly string _dir = Directory.CreateTempSubdirectory("autotrad-user").FullName;

    public SettingsTests() => AppSettings.UserDirectory = _dir;
    public void Dispose() => AppSettings.UserDirectory = _previous;

    [Fact]
    public void Settings_AreSavedAndReloadedFromUserFolder()
    {
        var s = AppSettings.Load();
        s.Translator = "deepl";
        s.Translation.TargetLanguage = "ES";
        s.Translation.Glossary["Hunter"] = "Chasseur";
        s.LastFolder = "/mangas/chapitre12";
        s.Save();

        Assert.True(File.Exists(Path.Combine(_dir, AppSettings.FileName)));
        var reloaded = AppSettings.Load();
        Assert.Equal("deepl", reloaded.Translator);
        Assert.Equal("ES", reloaded.Translation.TargetLanguage);
        Assert.Equal("Chasseur", reloaded.Translation.Glossary["Hunter"]);
        Assert.Equal("/mangas/chapitre12", reloaded.LastFolder);
    }

    [Fact]
    public void Old_settings_switch_from_Tesseract_to_PaddleOcr_once()
    {
        File.WriteAllText(Path.Combine(_dir, AppSettings.FileName), """{ "OcrEngine": "tesseract" }""");
        var s = AppSettings.Load();
        Assert.Equal("paddleocr", s.OcrEngine);
        Assert.Equal(AppSettings.CurrentSettingsVersion, s.SettingsVersion);

        // Choisi ensuite à la main : Tesseract reste.
        s.OcrEngine = "tesseract";
        s.Save();
        Assert.Equal("tesseract", AppSettings.Load().OcrEngine);
        // Claude n'est jamais remplacé.
        File.WriteAllText(Path.Combine(_dir, AppSettings.FileName), """{ "OcrEngine": "claude" }""");
        Assert.Equal("claude", AppSettings.Load().OcrEngine);
    }

    [Fact]
    public void Old_default_font_is_replaced_by_Komika()
    {
        File.WriteAllText(Path.Combine(_dir, AppSettings.FileName), """{ "TextStyle": { "FontFamily": "Comic Sans MS" } }""");
        var s = AppSettings.Load();
        Assert.Equal("Komika Text", s.TextStyle.FontFamily);
        Assert.Contains("Comic Neue", s.TextStyle.FallbackFamilies);
    }

    [Fact]
    public void ApiKeys_ArePersistedOutsideTheSettingsFile()
    {
        SecretStore.Set("AUTOTRAD_TEST_KEY", "sk-secret-123");

        Assert.Equal("sk-secret-123", SecretStore.Get("AUTOTRAD_TEST_KEY"));
        Assert.DoesNotContain("sk-secret-123", File.Exists(Path.Combine(_dir, AppSettings.FileName))
            ? File.ReadAllText(Path.Combine(_dir, AppSettings.FileName)) : "");

        SecretStore.Set("AUTOTRAD_TEST_KEY", "");
        Assert.Null(SecretStore.Get("AUTOTRAD_TEST_KEY"));
    }

    [Fact]
    public void ApiKeys_FallBackToEnvironmentVariable()
    {
        Environment.SetEnvironmentVariable("AUTOTRAD_TEST_ENV", "from-env");
        try
        {
            Assert.Equal("from-env", SecretStore.Get("AUTOTRAD_TEST_ENV"));
            Assert.True(SecretStore.IsFromEnvironment("AUTOTRAD_TEST_ENV"));
            SecretStore.Set("AUTOTRAD_TEST_ENV", "stored");
            Assert.Equal("stored", SecretStore.Get("AUTOTRAD_TEST_ENV"));
        }
        finally { Environment.SetEnvironmentVariable("AUTOTRAD_TEST_ENV", null); }
    }

    [Fact]
    public void Glossary_ParsesOneEntryPerLine()
    {
        var g = TranslationOptions.ParseGlossary("Hunter = Chasseur\r\nGate=Portail\n\nmauvaise ligne\nS-Rank = Rang S");
        Assert.Equal(3, g.Count);
        Assert.Equal("Portail", g["gate"]);
        Assert.Equal("Rang S", g["S-Rank"]);
    }
}
