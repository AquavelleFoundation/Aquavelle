// SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using System.Text.Json.Nodes;

namespace Aquavelle.UI.Features.Profile;

public sealed class AboutViewModel
{
    public string Version { get; } = typeof(AboutViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.4.4";
    public string CorrespondingSource { get; }
    public string Notices { get; }
    public AboutViewModel()
    {
        string Read(string name)
        {
            using var stream = typeof(AboutViewModel).Assembly.GetManifestResourceStream("Aquavelle.UI.Notices." + name)
                ?? throw new InvalidOperationException(Aquavelle.UI.Localization.AppText.Get("ui.the.packaged.licence.notice.is.unavailable"));
            using var reader = new StreamReader(stream); return reader.ReadToEnd();
        }
        var release = JsonNode.Parse(Read("readiness.json")) as JsonObject;
        var repository = release?["sourceRepository"]?.GetValue<string>(); var archive = release?["sourceArchive"]?.GetValue<string>();
        CorrespondingSource = string.IsNullOrWhiteSpace(repository) && string.IsNullOrWhiteSpace(archive)
            ? Aquavelle.UI.Localization.AppText.Get("ui.review.build.matching.local.source.is.supplied.with.this.workspace.a.published.corresponding")
            : Aquavelle.UI.Localization.AppText.Get("ui.corresponding.source") + (archive ?? repository);
        Notices = string.Join("\n\n", new[] { "LICENSE", "NOTICE", "THIRD_PARTY_NOTICES.md", "Shared-LICENSE" }
            .Concat(typeof(AboutViewModel).Assembly.GetManifestResourceNames()
                .Where(name => name.StartsWith("Aquavelle.UI.Notices.ThirdParty.", StringComparison.Ordinal)
                    || name.StartsWith("Aquavelle.UI.Notices.Framework.", StringComparison.Ordinal))
                .Select(name => name["Aquavelle.UI.Notices.".Length..]).OrderBy(name => name, StringComparer.Ordinal))
            .Select(name => name + "\n" + Read(name)));
    }
}
