using Microsoft.AspNetCore.Mvc.ModelBinding;
using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using CalendarIT.Application;
using calendarITCore.Extensions;
using Microsoft.AspNetCore.Mvc.ModelBinding.Metadata;

namespace CalendarIT.Tests;

/// <summary>The server's language files (Locales/*.json), and how a text is picked from them.</summary>
public sealed partial class TextsTests
{
    /// <summary>Held to every text. Another language may lack some: those show in English.</summary>
    private static readonly string[] Finished = ["de"];

    [Fact]
    public void EveryLanguage_HasOnlyKnownTexts_WithTheirPlaceholders()
    {
        var english = Texts.Of("en");
        foreach (var language in Texts.Languages)
        {
            foreach (var (key, text) in Texts.Of(language).Where(t => t.Value.Length > 0))
            {
                Assert.True(english.ContainsKey(key), $"{language}: {key} is no text of the server");
                Assert.True(PlaceholdersOf(english[key]).SetEquals(PlaceholdersOf(text)), $"{language}: {key} has other placeholders than English");
            }
        }
        Assert.All(Finished, language =>
            Assert.Empty(english.Keys.Where(key => string.IsNullOrWhiteSpace(Texts.Of(language).GetValueOrDefault(key)))));
    }

    [Fact]
    public void EveryKeyInTheCode_HasAText_AndEveryTextIsUsed()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "calendarITCore.slnx")))
        {
            root = Path.GetDirectoryName(root)!;
        }
        var separator = Path.DirectorySeparatorChar;
        var code = string.Join('\n', new[] { "CalendarIT.Application", "CalendarIT.Infrastructure", "CalendarIT.CalDav", "calendarITCore" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
            .Where(file => !file.Contains($"{separator}obj{separator}") && !file.Contains($"{separator}bin{separator}"))
            .Select(File.ReadAllText));
        var keys = Texts.Of("en").Keys;

        Assert.Empty(KeyInCode().Matches(code).Select(m => m.Groups[1].Value).Where(key => !keys.Contains(key)).Distinct());
        // "invitation.acceptedText" is put together from "invitation.accepted".
        Assert.Empty(keys.Where(key => !code.Contains($"\"{key}\"") && !(key.EndsWith("Text") && code.Contains($"\"{key[..^4]}\""))));
    }

    [Theory]
    [InlineData("de", "de")]
    [InlineData("de-AT,de;q=0.9,en;q=0.8", "de")]
    [InlineData("en-US,en;q=0.9,de;q=0.8", "en")]
    [InlineData("en;q=0.5, DE;q=0.7", "de")]
    [InlineData("fr, de;q=0.5", "de")]
    [InlineData("de;q=0", null)]
    [InlineData("fr", null)]
    [InlineData("*", null)]
    [InlineData(";;,,q=", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Match_TakesTheBestLanguageThereIs(string? header, string? expected) => Assert.Equal(expected, Texts.Match(header));

    [Fact]
    public async Task ALanguage_HoldsForItsScopeOnly_AcrossAwaits()
    {
        Assert.Equal("Work", Texts.Get("starter.work"));
        using (Texts.In("de"))
        {
            await Task.Yield();
            Assert.Equal("Arbeit", Texts.Get("starter.work"));
            using (Texts.In(null))
            {
                Assert.Equal("Work", Texts.Get("starter.work"));
            }
            Assert.Equal("Arbeit", Texts.Get("starter.work"));
        }
        Assert.Equal("Work", Texts.Get("starter.work"));
    }

    [Fact]
    public void Arguments_AreNotReadAsPlaceholders_AndNumbersFollowTheLanguage()
    {
        Assert.Equal("\"{{when}}\" starts at noon.", Texts.Get("reminder.mailTimed", ("title", "{{when}}"), ("when", "noon")));
        Assert.Contains(" 20,000 events", Texts.Get("quota.events", ("count", 20000)));
        using var german = Texts.In("de");
        Assert.Contains(" 20.000 Termine", Texts.Get("quota.events", ("count", 20000)));
    }

    [Fact]
    public void ValidationMessages_FollowTheLanguage()
    {
        var attribute = new MinLengthAttribute(8);
        var context = new ValidationMetadataProviderContext(
            ModelMetadataIdentity.ForType(typeof(string)), ModelAttributes.GetAttributesForType(typeof(string)));
        context.ValidationMetadata.ValidatorMetadata.Add(attribute);
        new TranslatedValidation().CreateValidationMetadata(context);

        Assert.Equal("The field Password is too short: the minimum is 8.", attribute.FormatErrorMessage("Password"));
        using var german = Texts.In("de");
        Assert.Equal("Das Feld „Password“ ist zu kurz: Das Minimum ist 8.", attribute.FormatErrorMessage("Password"));
    }

    private static HashSet<string> PlaceholdersOf(string text) => [.. Placeholder().Matches(text).Select(m => m.Value)];

    [GeneratedRegex(@"\{\{\w+\}\}|\{\d\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex("""Texts\.Get\(\s*"([^"]+)"[,)]""")]
    private static partial Regex KeyInCode();
}
