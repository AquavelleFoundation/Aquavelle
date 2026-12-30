// SPDX-License-Identifier: MPL-2.0
// Copyright Aquavelle contributors
// Innvt canonical inputs SHA-256 820f67f2bddb7fa82b1e25662a42d40d4b7603242c63e1ea2745a1d8b04384ad; Framework icons f7f7b199e8156e63bad61b2efb6ddc9b2f523ab867f1fe47cd3de5096ed78d10; product aliases 0d761cb4ecef020e9b5ac8f0236e090d19f35f83d2dc4e710e476ff633c3cbaa; engine 9654c51fda2bd3f89df834e0b171b62755c5445006b830c116ec46c030b45c79
#nullable enable
using System.Collections.ObjectModel;
namespace Aquavelle.Presentation.Design;

public static class IconGeometry
{
    public const double Width = global::Innvt.Framework.Design.IconGeometry.Width;
    public const double Height = global::Innvt.Framework.Design.IconGeometry.Height;
    public const double StrokeWidth = global::Innvt.Framework.Design.IconGeometry.StrokeWidth;
    public static IReadOnlyDictionary<string, string> Data => global::Innvt.Framework.Design.IconGeometry.Data;
    public static IReadOnlyDictionary<string, string> Aliases { get; } = CreateAliases();
    private static IReadOnlyDictionary<string, string> CreateAliases()
    {
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in global::Innvt.Framework.Design.IconGeometry.Aliases) aliases.Add(item.Key, item.Value);
        aliases.Add("project", "folder");
        aliases.Add("assistant-fallback", "help");
        aliases.Add("local-help", "help");
        aliases.Add("assistant", "help");
        aliases.Add("features", "sparkles");
        aliases.Add("resources", "book");
        aliases.Add("roadmap", "route");
        aliases.Add("news", "newspaper");
        aliases.Add("about", "info");
        aliases.Add("contact", "mail");
        aliases.Add("privacy", "shield");
        aliases.Add("terms", "document");
        aliases.Add("water", "droplet");
        aliases.Add("guide", "book");
        aliases.Add("map", "route");
        aliases.Add("arrow", "arrow-right");
        aliases.Add("updates", "newspaper");
        aliases.Add("availability", "check-circle");
        return new ReadOnlyDictionary<string, string>(aliases);
    }

    public static string Get(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return global::Innvt.Framework.Design.IconGeometry.Get(Aliases.TryGetValue(id, out var canonical) ? canonical : id);
    }

    public static bool TryGet(string? id,
        [global::System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? data)
    {
        return global::Innvt.Framework.Design.IconGeometry.TryGet(id is not null && Aliases.TryGetValue(id, out var canonical) ? canonical : id, out data);
    }
}
