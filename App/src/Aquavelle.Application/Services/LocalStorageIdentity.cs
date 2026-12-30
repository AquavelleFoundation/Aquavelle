// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Application.Services;

/// <summary>Aquavelle-owned storage and credential identities. Selecting an identity never moves existing data.</summary>
public sealed record LocalStorageIdentity
{
    private const string LegacyCredentialService = "com.innvt.aquavelle.cloud-session";
    private const string DevelopmentArgument = "--development-profile";

    private LocalStorageIdentity(string channel, string profile, string directory, string credentialService)
    {
        Channel = channel;
        Profile = profile;
        DataDirectory = directory;
        CredentialService = credentialService;
    }

    public string Channel { get; }
    public string Profile { get; }
    public string DataDirectory { get; }
    public string DatabasePath => Path.Combine(DataDirectory, "aquavelle.db");
    public string LanguagePreferencesPath => Path.Combine(DataDirectory, "language.json");
    public string CloudConfigurationPath => Path.Combine(DataDirectory, "gateway.json");
    public string ConnectedDraftsDirectory => Path.Combine(DataDirectory, "connected-drafts");
    public string PresentationPreferencesPath => Path.Combine(DataDirectory, "presentation.json");
    public string CloudCredentialsDirectory => Path.Combine(DataDirectory, "cloud-credentials");
    public string MediaPlayerDirectory => Path.Combine(DataDirectory, "MediaPlayer", "WebView2");
    public string CredentialService { get; }

    // Installed previews and existing releases retain the original workspace and credential service.
    public static LocalStorageIdentity Default => DefaultAtRoot(LegacyDirectory());

    public static LocalStorageIdentity ForDevelopment(string profile) =>
        ForDevelopmentAtRoot(LegacyDirectory(), profile);

    internal static LocalStorageIdentity DefaultAtRoot(string rootDirectory)
    {
        ValidateRootDirectory(rootDirectory);
        return new("default", "default", rootDirectory, LegacyCredentialService);
    }

    internal static LocalStorageIdentity ForDevelopmentAtRoot(string rootDirectory, string profile)
    {
        ValidateRootDirectory(rootDirectory);
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.Length is < 1 or > 48 || !IsLetterOrDigit(profile[0]) || !IsLetterOrDigit(profile[^1])
            || profile.Any(character => !IsLetterOrDigit(character) && character != '-'))
            throw new ArgumentException("Use a development profile of 1–48 ASCII letters, digits or hyphens, starting and ending with a letter or digit.", nameof(profile));
        var canonical = profile.ToLowerInvariant();
        if (canonical is "con" or "prn" or "aux" or "nul"
            || canonical.Length == 4 && canonical[3] is >= '1' and <= '9'
                && (canonical.StartsWith("com", StringComparison.Ordinal) || canonical.StartsWith("lpt", StringComparison.Ordinal)))
            throw new ArgumentException("Choose a development profile that is also an ordinary directory name on Windows.", nameof(profile));
        return new("development", canonical, Path.Combine(rootDirectory, "development", canonical),
            LegacyCredentialService + ".development." + canonical);
    }

    private static void ValidateRootDirectory(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        if (!Path.IsPathFullyQualified(rootDirectory))
            throw new ArgumentException("A fully qualified root directory is required.", nameof(rootDirectory));
    }

    /// <summary>Desktop-only opt-in. All other arguments remain available to Avalonia.</summary>
    public static DesktopStorageSelection ResolveDesktopArguments(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        LocalStorageIdentity? selected = null;
        var forwarded = new List<string>(arguments.Count);
        for (var index = 0; index < arguments.Count; index++)
        {
            var argument = arguments[index];
            if (argument is null)
                throw new ArgumentException("Desktop arguments cannot contain a null value.", nameof(arguments));
            string? profile = null;
            if (argument == DevelopmentArgument)
            {
                if (++index >= arguments.Count)
                    throw new ArgumentException("Supply a name after --development-profile.", nameof(arguments));
                profile = arguments[index] ?? throw new ArgumentException("Supply a development profile name.", nameof(arguments));
            }
            else if (argument.StartsWith(DevelopmentArgument + "=", StringComparison.Ordinal))
                profile = argument[(DevelopmentArgument.Length + 1)..];
            else
                forwarded.Add(argument);

            if (profile is null) continue;
            if (selected is not null)
                throw new ArgumentException("Select only one development profile.", nameof(arguments));
            selected = ForDevelopment(profile);
        }
        return new(selected ?? Default, forwarded.ToArray());
    }

    private static string LegacyDirectory()
    {
        var baseDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            baseDirectory = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.DoNotVerify);
        }

        return Path.Combine(baseDirectory, "Aquavelle");
    }
    private static bool IsLetterOrDigit(char value) => value is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9';
}

public sealed record DesktopStorageSelection(LocalStorageIdentity Identity, string[] ForwardedArguments);
