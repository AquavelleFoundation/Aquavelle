// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;
using Avalonia.VisualTree;
using Aquavelle.UI.Shell;
using Aquavelle.UI.Views;
using Innvt.Framework.Core.Layout;
using Innvt.Framework.Avalonia.Presentation;
namespace Aquavelle.UI.Features.Welcome;
public partial class WelcomeView : UserControl
{
    static WelcomeView() => Aquavelle.Presentation.Controls.WorkspaceShell.EnsureExpanderContentRealization();

    public WelcomeView()
    {
        InitializeComponent();
        // View-local observation only; no external source/host subscriptions or new layout policy.
        LayoutUpdated += (_, _) => UpdateIntroAlignment();
        DataContextChanged += (_, _) => UpdateIntroAlignment();
    }

    private void UpdateIntroAlignment()
    {
        var source = DataContext as WelcomeViewModel;
        var main = this.FindAncestorOfType<MainView>()?.DataContext as MainViewModel;
        var width = WelcomeIntro.Bounds.Width;
        // This is an intro alignment choice using the actual arranged inner width.
        // Existing heading/art font scaling and every compact-width default remain unchanged.
        var wide = source is not null && main is not null && ReferenceEquals(main.Welcome, source)
            && double.IsFinite(width) && width > 0
            && AdaptiveLayoutPolicy.GetContentLayout(width, main.LayoutBreakpoints) != ContentLayout.Compact;
        if (WelcomeIntro.Classes.Contains("welcome-wide") != wide)
            WelcomeIntro.Classes.Set("welcome-wide", wide);
        var compactTouch = !wide;
        if (WelcomeIntro.Classes.Contains("compact-touch") != compactTouch)
            WelcomeIntro.Classes.Set("compact-touch", compactTouch);
    }

    internal static void BuildOwned(PresentationTemplatePublication<WelcomeViewModel> publication)
    {
        var view = new WelcomeView();
        if (!publication.OwnView(view)) return;
        view.ApplyTemplate(); view.Presenter?.UpdateChild();
        ViewLocator.MaterializeVisualChain(view, view.RetryInitialization);
        if (!publication.BindButton(view.RetryInitialization,
            original => original.Profile.InitializeCommand, _ => null)) return;
        view.ActionsBar.ApplyTemplate();
        view.ActionsBar.Presenter?.UpdateChild();
        ViewLocator.MaterializeVisualChain(view, view.ActionsBar.MemberButton);
        if (!publication.BindButton(view.ActionsBar.MemberButton,
            original => original.SelectMemberModeCommand, _ => null)) return;
        ViewLocator.MaterializeVisualChain(view, view.ActionsBar.VendorButton);
        if (!publication.BindButton(view.ActionsBar.VendorButton,
            original => original.SelectVendorModeCommand, _ => null)) return;
        ViewLocator.MaterializeVisualChain(view, view.ActionsBar.EnterButton);
        if (!publication.BindButton(view.ActionsBar.EnterButton,
            original => original.EnterStreamCommand, _ => null)) return;
        publication.PublishDataContext();
    }
}
