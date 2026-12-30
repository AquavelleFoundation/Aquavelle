// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Domain.Enums;
using Aquavelle.Presentation.Preferences;
using Aquavelle.UI.Recovery;

namespace Aquavelle.UI.Tests.Recovery;

public sealed class RawFormSnapshotsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n ")]
    [InlineData(" e\u0301 ")]
    [InlineData("\uD800")]
    public void LocalNameRetainsNullWhitespaceUnicodeAndIncompleteText(string? raw)
    {
        var form = new LocalProfileRawForm(raw, Currency.EUR);
        Assert.Same(raw, form.DisplayName);
        Assert.Equal(Currency.EUR, form.PreferredCurrency);
    }

    [Fact]
    public void LocalNameBeyondSaveValidationAndUnknownCurrencyAreNotSilentlyRepaired()
    {
        var raw = " " + new string('n', 101) + " ";
        var form = new LocalProfileRawForm(raw, (Currency)923);
        Assert.Equal(raw, form.DisplayName);
        Assert.Equal((Currency)923, form.PreferredCurrency);
    }

    [Fact]
    public void WorkspaceKeepsDistinctOriginalEditingIdsAndAllRawFields()
    {
        var current = Guid.NewGuid();
        var project = Guid.NewGuid();
        var entry = Guid.NewGuid();
        var form = new LocalWorkspaceRawForm(current, project, entry,
            "  project  ", "\r\n description\t", "  task ", "line1\r\nline2\uD800", WorkspaceEntryKind.Task, true);
        Assert.Equal(current, form.CurrentProjectId);
        Assert.Equal(project, form.EditingProjectId);
        Assert.Equal(entry, form.EditingEntryId);
        Assert.Equal("  project  ", form.ProjectTitle);
        Assert.Equal("\r\n description\t", form.ProjectDescription);
        Assert.Equal("  task ", form.EntryTitle);
        Assert.Equal("line1\r\nline2\uD800", form.EntryBody);
        Assert.Equal(WorkspaceEntryKind.Task, form.EntryKind);
        Assert.True(form.IsCompleted);
    }

    [Theory]
    [InlineData(WorkspaceEntryKind.Note)]
    [InlineData((WorkspaceEntryKind)999)]
    public void WorkspaceDoesNotRunKindSetterOrClearAnOriginalCompletionFlag(WorkspaceEntryKind rawKind)
    {
        var form = new LocalWorkspaceRawForm(null, Guid.Empty, null, null, "", null, "", rawKind, true);
        Assert.Null(form.CurrentProjectId);
        Assert.Equal(Guid.Empty, form.EditingProjectId);
        Assert.Null(form.EditingEntryId);
        Assert.Null(form.ProjectTitle);
        Assert.Null(form.EntryTitle);
        Assert.Equal("", form.ProjectDescription);
        Assert.Equal("", form.EntryBody);
        Assert.Equal(rawKind, form.EntryKind);
        Assert.True(form.IsCompleted);
    }

    [Fact]
    public void ConnectionRetainsUncommittedInvalidUrlsInsteadOfAppliedOptions()
    {
        var context = Context("https://applied.example/", "https://original-form.example/");
        var form = new ConnectionRawForm("  not a URI /", " malformed issuer ", "client\t", null, context);
        Assert.Equal("  not a URI /", form.Gateway);
        Assert.Equal(" malformed issuer ", form.Issuer);
        Assert.Equal("client\t", form.ClientId);
        Assert.Null(form.RedirectUri);
        Assert.Same(context, form.Context);
        Assert.NotEqual(form.Gateway, form.Context!.ConfiguredGateway);
    }

    [Fact]
    public void ProfileCreationRetainsAllSixFieldsBeforeCountryOrLocaleNormalization()
    {
        var context = Context("https://configured.example/", "https://draft-origin.example/");
        var form = new ProfileCreationRawForm("unknown kind", "  name  ", "bio\r\n\uD800", "in", "EN-in ", true, context);
        Assert.Equal("unknown kind", form.Kind);
        Assert.Equal("  name  ", form.Name);
        Assert.Equal("bio\r\n\uD800", form.Bio);
        Assert.Equal("in", form.Country);
        Assert.Equal("EN-in ", form.Locale);
        Assert.True(form.IsPublic);
        Assert.Same(context, form.Context);
    }

    [Fact]
    public void SubmittedRawCopyAndLaterEditsRemainSeparateValues()
    {
        string? name = " original ";
        string? body = "unfinished\uD800";
        var kind = WorkspaceEntryKind.Task;
        var original = new LocalWorkspaceRawForm(null, null, null, name, null, name, body, kind, false);
        name = "newer edit";
        body = null;
        kind = WorkspaceEntryKind.Plan;
        var newer = new LocalWorkspaceRawForm(null, null, null, name, null, name, body, kind, true);
        Assert.Equal(" original ", original.ProjectTitle);
        Assert.Equal(" original ", original.EntryTitle);
        Assert.Equal("unfinished\uD800", original.EntryBody);
        Assert.Equal(WorkspaceEntryKind.Task, original.EntryKind);
        Assert.False(original.IsCompleted);
        Assert.Equal("newer edit", newer.EntryTitle);
        Assert.Null(newer.EntryBody);
        Assert.Equal(WorkspaceEntryKind.Plan, newer.EntryKind);
        Assert.True(newer.IsCompleted);
    }

    [Fact]
    public void MissingContextIsDistinctFromSuppliedAnonymousContextFacts()
    {
        var missing = new ConnectionRawForm(null, null, null, null);
        var anonymousFacts = new ConnectedFormContextFacts(null, null, null, 0, 0, 0, null, "", 0);
        var supplied = new ConnectionRawForm(null, null, null, null, anonymousFacts);
        Assert.Null(missing.Context);
        Assert.Same(anonymousFacts, supplied.Context);
        Assert.Null(supplied.Context!.ConfiguredGateway);
        Assert.Equal("", supplied.Context.ProfileFormGateway);
    }

    [Fact]
    public void OriginalAccountAndFormOwnerFactsAreNotReplacedByANewerContext()
    {
        var account = Guid.NewGuid();
        var profile = Guid.NewGuid();
        var formOwner = Guid.NewGuid();
        var facts = new ConnectedFormContextFacts(account, profile, " original gateway ",
            31, 42, 53, formOwner, " form gateway ", 64);
        var original = new ProfileCreationRawForm(null, "raw", null, null, null, false, facts);
        var newer = new ProfileCreationRawForm(null, "later", null, null, null, false,
            new ConnectedFormContextFacts(Guid.NewGuid(), Guid.NewGuid(), null, 32, 43, 54, null, null, 65));
        Assert.Equal(account, original.Context!.AccountId);
        Assert.Equal(profile, original.Context.CurrentProfileId);
        Assert.Equal(formOwner, original.Context.ProfileFormAccountId);
        Assert.Equal(" original gateway ", original.Context.ConfiguredGateway);
        Assert.Equal(" form gateway ", original.Context.ProfileFormGateway);
        Assert.Equal(31, original.Context.ContextVersion);
        Assert.Equal(42, original.Context.SessionGeneration);
        Assert.Equal(53, original.Context.AuthorityPublicationVersion);
        Assert.Equal(64, original.Context.ProfileFormRevision);
        Assert.NotEqual(newer.Context!.AccountId, original.Context.AccountId);
        Assert.Equal("raw", original.Name);
    }

    [Fact]
    public void OpaqueCounterFactsArePreservedWithoutBecomingVerifiedGenerations()
    {
        var facts = new ConnectedFormContextFacts(Guid.Empty, Guid.Empty, null,
            long.MinValue, long.MaxValue, -1, Guid.Empty, null, -2);
        Assert.Equal(long.MinValue, facts.ContextVersion);
        Assert.Equal(long.MaxValue, facts.SessionGeneration);
        Assert.Equal(-1, facts.AuthorityPublicationVersion);
        Assert.Equal(-2, facts.ProfileFormRevision);
    }

    [Theory]
    [InlineData(AppearanceMode.Dark, MaterialMode.Glass, true, false)]
    [InlineData((AppearanceMode)88, (MaterialMode)99, false, true)]
    public void AppearanceRetainsOriginalSelectionsWithoutResolvingEffectiveOrSavedState(
        AppearanceMode appearance, MaterialMode material, bool reduceMotion, bool showCompanion)
    {
        var form = new AppearanceRawForm(appearance, material, reduceMotion, showCompanion);
        Assert.Equal(appearance, form.Appearance);
        Assert.Equal(material, form.Material);
        Assert.Equal(reduceMotion, form.ReduceMotion);
        Assert.Equal(showCompanion, form.ShowCompanion);
    }

    [Fact]
    public void EachProductFieldSetHasItsOwnVersionOneSchemaName()
    {
        Assert.Equal("aquavelle.raw.local-profile/1", LocalProfileRawForm.Schema);
        Assert.Equal("aquavelle.raw.local-workspace/1", LocalWorkspaceRawForm.Schema);
        Assert.Equal("aquavelle.raw.connection/1", ConnectionRawForm.Schema);
        Assert.Equal("aquavelle.raw.profile-creation/1", ProfileCreationRawForm.Schema);
        Assert.Equal("aquavelle.raw.appearance/1", AppearanceRawForm.Schema);
    }

    [Theory]
    [InlineData("local-profile")]
    [InlineData("workspace")]
    [InlineData("connection")]
    [InlineData("profile-creation")]
    [InlineData("context")]
    public void EveryTextParticipantRetainsTheExactFieldBoundaryAndRefusesTheNextUnit(string participant)
    {
        var acceptedRaw = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits);
        Assert.NotNull(SnapshotWithText(participant, acceptedRaw));
        var overLimitRaw = acceptedRaw + "x";
        var error = Assert.Throws<ArgumentException>(() => SnapshotWithText(participant, overLimitRaw));
        Assert.Equal(RawFormSnapshotLimits.MaximumFieldCodeUnits + 1, overLimitRaw.Length);
        Assert.DoesNotContain(overLimitRaw, error.Message);
    }

    [Fact]
    public void AggregateBoundaryAcceptsTheCompleteUntrimmedWorkspaceInput()
    {
        var half = new string(' ', RawFormSnapshotLimits.MaximumFieldCodeUnits);
        var form = new LocalWorkspaceRawForm(null, null, null, half, "", "", half, WorkspaceEntryKind.Note, false);
        Assert.Same(half, form.ProjectTitle);
        Assert.Same(half, form.EntryBody);
        Assert.Equal(RawFormSnapshotLimits.MaximumSnapshotCodeUnits,
            form.ProjectTitle!.Length + form.EntryBody!.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AggregateBoundIncludesOriginalContextAndRefusesWithoutTruncatingRawInput(bool creation)
    {
        var half = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits);
        var context = Context(half, half);
        var originalRaw = " ";
        if (creation)
            Assert.Throws<ArgumentException>(() => new ProfileCreationRawForm(null, originalRaw, null, null, null, false, context));
        else
            Assert.Throws<ArgumentException>(() => new ConnectionRawForm(originalRaw, null, null, null, context));
        Assert.Equal(" ", originalRaw);
        Assert.Same(half, context.ConfiguredGateway);
        Assert.Same(half, context.ProfileFormGateway);
    }

    [Fact]
    public void NullAndEmptyProfileCreationFieldsAreNotFilledWithDefaultBusinessValues()
    {
        var nulls = new ProfileCreationRawForm(null, null, null, null, null, false);
        var empty = new ProfileCreationRawForm("", "", "", "", "", false);
        Assert.Null(nulls.Kind);
        Assert.Null(nulls.Name);
        Assert.Null(nulls.Bio);
        Assert.Null(nulls.Country);
        Assert.Null(nulls.Locale);
        Assert.Equal("", empty.Kind);
        Assert.Equal("", empty.Name);
        Assert.Equal("", empty.Bio);
        Assert.Equal("", empty.Country);
        Assert.Equal("", empty.Locale);
        Assert.False(nulls.IsPublic);
        Assert.False(empty.IsPublic);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n ")]
    [InlineData(" e\u0301 ")]
    [InlineData("\uD800")]
    public void LanguageRetainsAllSevenExactNullableRawStringsBeforeValidation(string? raw)
    {
        var form = new LanguageRawForm(raw, raw, raw, raw, raw, raw, raw);
        Assert.Same(raw, form.UiLanguage); Assert.Same(raw, form.ContentLanguage);
        Assert.Same(raw, form.FormattingCulture); Assert.Same(raw, form.CountryCode);
        Assert.Same(raw, form.Currency); Assert.Same(raw, form.TimeZone); Assert.Same(raw, form.UnitSystem);
        Assert.Equal("aquavelle.raw.language/1", LanguageRawForm.Schema);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    [InlineData(4)] [InlineData(5)] [InlineData(6)]
    public void EveryLanguageFieldRetainsItsExactBoundaryAndRefusesWithoutTruncation(int field)
    {
        var fields = new string?[7];
        fields[field] = new string(' ', RawFormSnapshotLimits.MaximumFieldCodeUnits);
        var form = LanguageCopy(fields);
        Assert.Same(fields[field], LanguageFields(form)[field]);
        fields[field] += "x";
        Assert.Throws<ArgumentException>(() => LanguageCopy(fields));
        Assert.Equal(RawFormSnapshotLimits.MaximumFieldCodeUnits + 1, fields[field]!.Length);
    }

    [Fact]
    public void LanguageAggregateBoundaryIncludesAllSevenFieldsWithoutNormalization()
    {
        var half = new string('x', RawFormSnapshotLimits.MaximumFieldCodeUnits);
        var form = new LanguageRawForm(half, null, "", half, null, "", null);
        Assert.Same(half, form.UiLanguage); Assert.Same(half, form.CountryCode);
        Assert.Throws<ArgumentException>(() => new LanguageRawForm(half, null, "", half, null, "", " "));
        Assert.Null(form.UnitSystem); Assert.Equal("", form.TimeZone);
    }

    [Fact]
    public void LanguageSubmittedCopyDoesNotBecomeLaterSelectionsOrNormalizedRequest()
    {
        var first = new LanguageRawForm(" fr ", "\uD800", null, "fr", "eur", "invalid/time", "unfinished");
        var later = new LanguageRawForm("fr", "en", "en-IN", "FR", "EUR", "UTC", "metric");
        Assert.NotSame(first, later); Assert.Equal(" fr ", first.UiLanguage);
        Assert.Equal("\uD800", first.ContentLanguage); Assert.Null(first.FormattingCulture);
        Assert.Equal("fr", first.CountryCode); Assert.Equal("eur", first.Currency);
        Assert.Equal("invalid/time", first.TimeZone); Assert.Equal("unfinished", first.UnitSystem);
    }

    private static LanguageRawForm LanguageCopy(string?[] fields) =>
        new(fields[0], fields[1], fields[2], fields[3], fields[4], fields[5], fields[6]);
    private static string?[] LanguageFields(LanguageRawForm form) =>
        [form.UiLanguage, form.ContentLanguage, form.FormattingCulture, form.CountryCode,
            form.Currency, form.TimeZone, form.UnitSystem];

    private static ConnectedFormContextFacts Context(string? gateway, string? formGateway) =>
        new(Guid.NewGuid(), Guid.NewGuid(), gateway, 1, 2, 3, Guid.NewGuid(), formGateway, 4);

    private static object SnapshotWithText(string participant, string raw) => participant switch
    {
        "local-profile" => new LocalProfileRawForm(raw, Currency.INR),
        "workspace" => new LocalWorkspaceRawForm(null, null, null, null, null, null, raw, WorkspaceEntryKind.Note, false),
        "connection" => new ConnectionRawForm(raw, null, null, null),
        "profile-creation" => new ProfileCreationRawForm(null, null, raw, null, null, false),
        "context" => Context(raw, null),
        _ => throw new ArgumentException("Unknown synthetic participant.", nameof(participant))
    };
}
