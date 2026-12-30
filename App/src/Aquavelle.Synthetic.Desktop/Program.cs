// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Innvt.Framework.Avalonia.Desktop;

namespace Aquavelle.Synthetic.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // This head is always synthetic. It has no production fallback or storage identity.
        if (args.Length != 0) throw new ArgumentException("This memory-only preview accepts no production/storage arguments.");
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        InnvtDesktopBootstrap.Build<SyntheticApplication>(
            SyntheticApplication.DefaultIdentity,
            options: new InnvtDesktopBootstrapOptions(EnableTraceLogging: true));
}
