// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Themes.Fluent;

[assembly: AvaloniaTestApplication(typeof(Aquavelle.UI.Tests.Presentation.LayoutTestApplication))]
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Aquavelle.UI.Tests.Presentation;

public sealed class LayoutTestApplication : Avalonia.Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude(new Uri("avares://Aquavelle.UI.Tests/"))
        {
            Source = new Uri("avares://Aquavelle.Presentation/Themes/AquavelleTheme.axaml")
        });
#if !INNVT_FRAMEWORK_OPENSOURCE
        Styles.Add(new StyleInclude(new Uri("avares://Aquavelle.UI.Tests/"))
        {
            Source = new Uri("avares://Innvt.Framework.Avalonia/Themes/DisclosureAndNotice.axaml")
        });
#endif
        DataTemplates.Add(new ViewLocator());
        // Populate the same packaged text resources used by compiled production views.
        _ = new Aquavelle.UI.Localization.AppLocaleService("unused-layout-test-language.json");
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<LayoutTestApplication>()
        .WithInterFont().UseSkia().UseHarfBuzz()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
