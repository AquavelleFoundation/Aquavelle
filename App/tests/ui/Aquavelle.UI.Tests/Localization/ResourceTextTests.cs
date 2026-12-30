// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using Aquavelle.UI.Features.Profile;
using Aquavelle.Presentation.Controls;
using Aquavelle.Presentation.Localization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;

namespace Aquavelle.UI.Tests.Localization;

public sealed class ResourceTextTests
{
    [Theory]
    [InlineData("{0,2147483647}")]
    [InlineData("{0:F999999999}")]
    [InlineData("{99}")]
    [InlineData("Unclosed {0")]
    public void UnsafeImportedFormattingFallsBackToTheOriginalTemplate(string imported)
    {
        Assert.Equal("Saved 42.", SafeTextFormatter.Format(imported, "Saved {0}.", ["42"]));
        Assert.Equal("{{42}}", SafeTextFormatter.Format("{{{{{0}}}}}", "Saved {0}.", ["42"]));
    }

    [Fact]
    public void ArgumentsRemainLiteralAndFormattingUsesTheSelectedCulture()
    {
        var value = SafeTextFormatter.Value(1234.5m, CultureInfo.GetCultureInfo("de-DE"), "N1");
        Assert.Equal("1.234,5", value);
        Assert.Equal("{999,2147483647}: 1.234,5", SafeTextFormatter.Format("{0}: {1}", "{0}: {1}", ["{999,2147483647}", value]));
        Assert.Equal("Original", SafeTextFormatter.Format(new string('x', 20000), "Original", []));
    }

    [Fact]
    public void AboutIncludesOriginalDependencyLicencesFromTheAppPackage()
    {
        var about = new AboutViewModel();
        var required = new[]
        {
            ("Inter-OFL-1.1.txt", "SIL OPEN FONT LICENSE"),
            ("SQLCipher-4.5.2-BSD-3-Clause.txt", "ZETETIC LLC"),
            ("ANGLE-2.1.25547.20250602-BSD.txt", "The ANGLE Project Authors"),
            ("CommunityToolkit-8.4.0-MIT.txt", ".NET Foundation and Contributors"),
            ("MicroCom-0.11-MIT.txt", "Nikita Tsukanov"),
            ("Tmds-0.21.3-MIT.txt", "Alp Toker")
        };
        foreach (var (file, originalAttribution) in required)
        {
            using var stream = typeof(AboutViewModel).Assembly.GetManifestResourceStream("Aquavelle.UI.Notices.ThirdParty." + file);
            Assert.NotNull(stream);
            using var reader = new StreamReader(stream!);
            var originalText = reader.ReadToEnd();
            Assert.Contains(originalAttribution, originalText, StringComparison.Ordinal);
            Assert.Contains(originalText, about.Notices, StringComparison.Ordinal);
        }
    }

    [AvaloniaFact]
    public void VisibleChoiceLabelsFollowResourceChangesWithoutChangingTheStoredValue()
    {
        var label = new ResourceTextBlock { Value = "limited", ResourcePrefix = "choice.", Template = "Unsupported: {0}", OriginalTemplate = "Unsupported: {0}" };
        var window = new Window { Content = label };
        try
        {
            window.Resources["Text.choice.limited"] = "Limited availability"; window.Show();
            Assert.Equal("Limited availability", label.Text);
            window.Resources["Text.choice.limited"] = "Disponibilité limitée";
            Assert.Equal("Disponibilité limitée", label.Text); Assert.Equal("limited", label.Value);
            label.Value = "legacy"; Assert.Equal("Unsupported: legacy", label.Text);
            label.Value = null; Assert.Equal("", label.Text);
        }
        finally { window.Close(); }
    }
}
