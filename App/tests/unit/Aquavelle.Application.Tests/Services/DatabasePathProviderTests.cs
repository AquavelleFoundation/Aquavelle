// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Application.Services;

namespace Aquavelle.Application.Tests.Services;

public class DatabasePathProviderTests
{
    [Fact]
    public void GetDefaultDatabasePath_ReturnsAquavelleDatabaseFile()
    {
        var path = DatabasePathProvider.GetDefaultDatabasePath();

        Assert.EndsWith("aquavelle.db", path);
        Assert.Contains("Aquavelle", path);
    }

    [Fact]
    public void DefaultDesktopSelectionPreservesTheExistingWorkspaceAndCredentialIdentity()
    {
        var arguments = new[] { "--rendering-mode=software", "document.txt" };
        var selection = LocalStorageIdentity.ResolveDesktopArguments(arguments);
        var expectedDirectory = Path.Combine(ResolveLocalApplicationData(), "Aquavelle");

        Assert.Equal(Path.Combine(expectedDirectory, "aquavelle.db"), selection.Identity.DatabasePath);
        Assert.Equal("com.innvt.aquavelle.cloud-session", selection.Identity.CredentialService);
        Assert.Equal("default", selection.Identity.Channel);
        Assert.Equal("default", selection.Identity.Profile);
        Assert.Equal(arguments, selection.ForwardedArguments);
        Assert.Equal(DatabasePathProvider.GetDefaultDatabasePath(), selection.Identity.DatabasePath);
        Assert.Equal(Path.Combine(expectedDirectory, "MediaPlayer", "WebView2"), selection.Identity.MediaPlayerDirectory);
    }

    private static string ResolveLocalApplicationData()
    {
        var path = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(path))
        {
            return path;
        }

        return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
    }

    [Fact]
    public void ExplicitDevelopmentSelectionPartitionsAllLocalFilesAndCredentialsWithoutChangingOtherArguments()
    {
        var selection = LocalStorageIdentity.ResolveDesktopArguments(["--rendering-mode=software", "--development-profile", "Pond-Lab", "document.txt"]);
        var alternate = LocalStorageIdentity.ForDevelopment("another-lab");
        var expectedDirectory = Path.Combine(ResolveLocalApplicationData(), "Aquavelle", "development", "pond-lab");

        Assert.Equal(expectedDirectory, selection.Identity.DataDirectory);
        Assert.Equal(Path.Combine(expectedDirectory, "aquavelle.db"), selection.Identity.DatabasePath);
        Assert.Equal("com.innvt.aquavelle.cloud-session.development.pond-lab", selection.Identity.CredentialService);
        Assert.Equal("development", selection.Identity.Channel);
        Assert.Equal("pond-lab", selection.Identity.Profile);
        Assert.Equal(new[] { "--rendering-mode=software", "document.txt" }, selection.ForwardedArguments);
        Assert.Equal(selection.Identity, LocalStorageIdentity.ResolveDesktopArguments(["--development-profile=POND-LAB"]).Identity);
        Assert.NotEqual(LocalStorageIdentity.Default.DatabasePath, selection.Identity.DatabasePath);
        Assert.NotEqual(alternate.DatabasePath, selection.Identity.DatabasePath);
        Assert.NotEqual(alternate.CredentialService, selection.Identity.CredentialService);
        Assert.Equal(Path.Combine(expectedDirectory, "MediaPlayer", "WebView2"), selection.Identity.MediaPlayerDirectory);
        Assert.NotEqual(LocalStorageIdentity.Default.MediaPlayerDirectory, selection.Identity.MediaPlayerDirectory);
        Assert.NotEqual(alternate.MediaPlayerDirectory, selection.Identity.MediaPlayerDirectory);
    }

    [Fact]
    public void SettingsDraftsAndWindowsCredentialFilesShareOnlyTheirSelectedProfileDirectory()
    {
        var established = LocalStorageIdentity.Default;
        var selected = LocalStorageIdentity.ForDevelopment("pond-lab");
        var other = LocalStorageIdentity.ForDevelopment("forest-lab");
        var selectedPaths = new[] { selected.DatabasePath, selected.LanguagePreferencesPath, selected.CloudConfigurationPath,
            selected.ConnectedDraftsDirectory, selected.PresentationPreferencesPath, selected.CloudCredentialsDirectory };
        var establishedPaths = new[] { established.DatabasePath, established.LanguagePreferencesPath, established.CloudConfigurationPath,
            established.ConnectedDraftsDirectory, established.PresentationPreferencesPath, established.CloudCredentialsDirectory };
        var otherPaths = new[] { other.DatabasePath, other.LanguagePreferencesPath, other.CloudConfigurationPath,
            other.ConnectedDraftsDirectory, other.PresentationPreferencesPath, other.CloudCredentialsDirectory };
        var names = new[] { "aquavelle.db", "language.json", "gateway.json", "connected-drafts", "presentation.json", "cloud-credentials" };

        for (var index = 0; index < names.Length; index++)
        {
            Assert.Equal(Path.Combine(established.DataDirectory, names[index]), establishedPaths[index]);
            Assert.Equal(Path.Combine(established.DataDirectory, "development", "pond-lab", names[index]), selectedPaths[index]);
            Assert.Equal(Path.Combine(established.DataDirectory, "development", "forest-lab", names[index]), otherPaths[index]);
            Assert.NotEqual(establishedPaths[index], selectedPaths[index]);
            Assert.NotEqual(otherPaths[index], selectedPaths[index]);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("../existing")]
    [InlineData("/tmp/existing")]
    [InlineData("dev/profile")]
    [InlineData("dev\\profile")]
    [InlineData("a.b")]
    [InlineData("a b")]
    [InlineData("a_1")]
    [InlineData("-dev")]
    [InlineData("dev-")]
    [InlineData("தமிழ்")]
    [InlineData("CON")]
    [InlineData("com1")]
    [InlineData("LPT9")]
    public void DevelopmentNamesCannotSelectExistingOrForeignDirectories(string profile) =>
        Assert.Throws<ArgumentException>(() => LocalStorageIdentity.ForDevelopment(profile));

    [Fact]
    public void AmbiguousMissingAndOversizedDevelopmentArgumentsAreRefusedBeforeBootstrap()
    {
        Assert.Throws<ArgumentException>(() => LocalStorageIdentity.ResolveDesktopArguments(["--development-profile"]));
        Assert.Throws<ArgumentException>(() => LocalStorageIdentity.ResolveDesktopArguments(["--development-profile=one", "--development-profile", "two"]));
        Assert.Throws<ArgumentException>(() => LocalStorageIdentity.ResolveDesktopArguments([null!]));
        Assert.Throws<ArgumentException>(() => LocalStorageIdentity.ResolveDesktopArguments(["--development-profile", null!]));
        Assert.Throws<ArgumentException>(() => LocalStorageIdentity.ForDevelopment(new string('a', 49)));
        Assert.Equal(new string('a', 48), LocalStorageIdentity.ForDevelopment(new string('A', 48)).Profile);
    }
}
