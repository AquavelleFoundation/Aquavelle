// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Domain.Enums;
using Aquavelle.Presentation.Preferences;

namespace Aquavelle.UI.Recovery;

/// <summary>
/// Bounds in UTF-16 code units, independent of business validation or a serialized format.
/// Raw text is neither trimmed, normalized, parsed nor encoded, including incomplete UTF-16.
/// Refusal retains the caller's input; there is no truncation or alternate empty snapshot.
/// These limits do not certify a Framework payload, persistent draft or recovery admission.
/// </summary>
public static class RawFormSnapshotLimits
{
    // Allow invalid edits beyond the ordinary name/body limits while retaining finite references.
    public const int MaximumFieldCodeUnits = 1_048_576;
    public const int MaximumSnapshotCodeUnits = 2_097_152;

    internal static void Check(params string?[] fields)
    {
        var remaining = MaximumSnapshotCodeUnits;
        foreach (var field in fields)
        {
            var length = field?.Length ?? 0;
            if (length > MaximumFieldCodeUnits || length > remaining)
                throw new ArgumentException("Raw form input exceeds the snapshot size limit.");
            remaining -= length;
        }
    }
}

/// <summary>
/// Caller-supplied copies of the original CloudSessionViewModel context facts.
/// IDs and counters are descriptive values, never verified account, request, generation or lease authority.
/// No account/profile receiver, credential, client, capability, cancellation token or Task is retained.
/// A future adapter must capture and validate its original owner and actual task separately.
/// </summary>
public sealed class ConnectedFormContextFacts
{
    public ConnectedFormContextFacts(Guid? accountId, Guid? currentProfileId, string? configuredGateway,
        long contextVersion, long sessionGeneration, long authorityPublicationVersion,
        Guid? profileFormAccountId, string? profileFormGateway, long profileFormRevision)
    {
        RawFormSnapshotLimits.Check(configuredGateway, profileFormGateway);
        AccountId = accountId;
        CurrentProfileId = currentProfileId;
        ConfiguredGateway = configuredGateway;
        ContextVersion = contextVersion;
        SessionGeneration = sessionGeneration;
        AuthorityPublicationVersion = authorityPublicationVersion;
        ProfileFormAccountId = profileFormAccountId;
        ProfileFormGateway = profileFormGateway;
        ProfileFormRevision = profileFormRevision;
    }

    public Guid? AccountId { get; }
    public Guid? CurrentProfileId { get; }
    public string? ConfiguredGateway { get; }
    public long ContextVersion { get; }
    public long SessionGeneration { get; }
    public long AuthorityPublicationVersion { get; }
    public Guid? ProfileFormAccountId { get; }
    public string? ProfileFormGateway { get; }
    public long ProfileFormRevision { get; }
}

/// <summary>
/// Immutable copies of local profile editor values, not an AppProfileDto or save request.
/// Null/empty text and undefined enum values remain distinct for the original owner to resolve.
/// No live capture, serialization, persistence, restore, action or shared-session binding is performed.
/// </summary>
public sealed class LocalProfileRawForm
{
    public const string Schema = "aquavelle.raw.local-profile/1";

    public LocalProfileRawForm(string? displayName, Currency preferredCurrency)
    {
        RawFormSnapshotLimits.Check(displayName);
        DisplayName = displayName;
        PreferredCurrency = preferredCurrency;
    }

    public string? DisplayName { get; }
    public Currency PreferredCurrency { get; }
}

/// <summary>
/// Original workspace editing IDs and the complete project/entry raw input, independently of parsed records.
/// CurrentProjectId, EditingProjectId and EditingEntryId are separate copies, not record existence proofs.
/// Even a non-task completion flag or unknown kind is retained without invoking the ViewModel setters.
/// </summary>
public sealed class LocalWorkspaceRawForm
{
    public const string Schema = "aquavelle.raw.local-workspace/1";

    public LocalWorkspaceRawForm(Guid? currentProjectId, Guid? editingProjectId, Guid? editingEntryId,
        string? projectTitle, string? projectDescription, string? entryTitle, string? entryBody,
        WorkspaceEntryKind entryKind, bool isCompleted)
    {
        RawFormSnapshotLimits.Check(projectTitle, projectDescription, entryTitle, entryBody);
        CurrentProjectId = currentProjectId;
        EditingProjectId = editingProjectId;
        EditingEntryId = editingEntryId;
        ProjectTitle = projectTitle;
        ProjectDescription = projectDescription;
        EntryTitle = entryTitle;
        EntryBody = entryBody;
        EntryKind = entryKind;
        IsCompleted = isCompleted;
    }

    public Guid? CurrentProjectId { get; }
    public Guid? EditingProjectId { get; }
    public Guid? EditingEntryId { get; }
    public string? ProjectTitle { get; }
    public string? ProjectDescription { get; }
    public string? EntryTitle { get; }
    public string? EntryBody { get; }
    public WorkspaceEntryKind EntryKind { get; }
    public bool IsCompleted { get; }
}

/// <summary>
/// Unparsed connection editor values; these may be invalid and differ from the applied connection options.
/// Context facts are optional descriptive copies, not a permit to configure, sign in, restore or send.
/// This model contains no password, OAuth token, encryption key or provider-session field.
/// </summary>
public sealed class ConnectionRawForm
{
    public const string Schema = "aquavelle.raw.connection/1";

    public ConnectionRawForm(string? gateway, string? issuer, string? clientId, string? redirectUri,
        ConnectedFormContextFacts? context = null)
    {
        RawFormSnapshotLimits.Check(gateway, issuer, clientId, redirectUri,
            context?.ConfiguredGateway, context?.ProfileFormGateway);
        Gateway = gateway;
        Issuer = issuer;
        ClientId = clientId;
        RedirectUri = redirectUri;
        Context = context;
    }

    public string? Gateway { get; }
    public string? Issuer { get; }
    public string? ClientId { get; }
    public string? RedirectUri { get; }
    public ConnectedFormContextFacts? Context { get; }
}

/// <summary>
/// All six original profile creation fields before country normalization or ProfileInput construction.
/// Strings and supplied immutable context facts preserve the original in-memory values; later edits are separate.
/// Unknown kind/country/locale and null values are not made valid by copying them.
/// </summary>
public sealed class ProfileCreationRawForm
{
    public const string Schema = "aquavelle.raw.profile-creation/1";

    public ProfileCreationRawForm(string? kind, string? name, string? bio, string? country,
        string? locale, bool isPublic, ConnectedFormContextFacts? context = null)
    {
        RawFormSnapshotLimits.Check(kind, name, bio, country, locale,
            context?.ConfiguredGateway, context?.ProfileFormGateway);
        Kind = kind;
        Name = name;
        Bio = bio;
        Country = country;
        Locale = locale;
        IsPublic = isPublic;
        Context = context;
    }

    public string? Kind { get; }
    public string? Name { get; }
    public string? Bio { get; }
    public string? Country { get; }
    public string? Locale { get; }
    public bool IsPublic { get; }
    public ConnectedFormContextFacts? Context { get; }
}

/// <summary>
/// Copies the four original appearance selections, not the saved baseline, effective system state or session-only choice.
/// No preference write, explicit discard, shared recovery decision or lifetime transition is performed.
/// </summary>
public sealed class AppearanceRawForm
{
    public const string Schema = "aquavelle.raw.appearance/1";

    public AppearanceRawForm(AppearanceMode appearance, MaterialMode material, bool reduceMotion, bool showCompanion)
    {
        Appearance = appearance;
        Material = material;
        ReduceMotion = reduceMotion;
        ShowCompanion = showCompanion;
    }

    public AppearanceMode Appearance { get; }
    public MaterialMode Material { get; }
    public bool ReduceMotion { get; }
    public bool ShowCompanion { get; }
}

/// <summary>
/// All seven language/regional editor strings before save normalization or validation.
/// Nullable, whitespace and incomplete UTF-16 input remain exact memory-only values;
/// this is neither a LocalePreferences request nor a persistent recovery record.
/// </summary>
public sealed class LanguageRawForm
{
    public const string Schema = "aquavelle.raw.language/1";

    public LanguageRawForm(string? uiLanguage, string? contentLanguage, string? formattingCulture,
        string? countryCode, string? currency, string? timeZone, string? unitSystem)
    {
        RawFormSnapshotLimits.Check(uiLanguage, contentLanguage, formattingCulture,
            countryCode, currency, timeZone, unitSystem);
        UiLanguage = uiLanguage; ContentLanguage = contentLanguage; FormattingCulture = formattingCulture;
        CountryCode = countryCode; Currency = currency; TimeZone = timeZone; UnitSystem = unitSystem;
    }

    public string? UiLanguage { get; }
    public string? ContentLanguage { get; }
    public string? FormattingCulture { get; }
    public string? CountryCode { get; }
    public string? Currency { get; }
    public string? TimeZone { get; }
    public string? UnitSystem { get; }
}
