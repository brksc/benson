using Benson.Core.State;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;

namespace Benson.Windows.UI;

/// <summary>
/// Asks someone who already finished setup, once, whether Benson may update itself. It never takes the keyboard from
/// the app in front, and closing it is a no.
/// </summary>
public sealed class UpdateQuestionWindow : Wpf.Window
{
    public UpdateQuestionWindow(AppState state)
    {
        Title = "Benson Updates";
        Width = 432;
        SizeToContent = Wpf.SizeToContent.Height;
        WindowStartupLocation = Wpf.WindowStartupLocation.CenterScreen;
        AllowsTransparency = true;
        WindowStyle = Wpf.WindowStyle.None;
        Background = WpfHelpers.TransparentBrush;
        ResizeMode = Wpf.ResizeMode.NoResize;
        ShowInTaskbar = true;
        ShowActivated = false;
        Topmost = true;
        FontFamily = WpfHelpers.UiFont;
        Foreground = WpfHelpers.TextPrimaryBrush;
        WpfHelpers.SetStealthExcludeFromCapture(this, true);

        var close = WpfHelpers.MakeModernButton(
            content: "\u00D7",
            onClick: Close,
            cornerRadius: 12,
            padding: new Wpf.Thickness(0),
            background: WpfHelpers.TransparentBrush,
            hoverBackground: WpfHelpers.HexBrush("#1EFFFFFF"),
            foreground: WpfHelpers.TextSecondaryBrush,
            borderBrush: WpfHelpers.TransparentBrush,
            fontSize: 15,
            focusable: false);
        close.Width = 24;
        close.Height = 24;
        close.HorizontalAlignment = Wpf.HorizontalAlignment.Right;

        var stack = new WpfControls.StackPanel();
        stack.Children.Add(close);
        stack.Children.Add(OnboardingWindow.BuildUpdateQuestion(yes =>
        {
            state.UpdatesAutomatically = yes;
            Close();
        }, orbMargin: 16));

        var shell = WpfHelpers.MakeRoundedBorder(
            child: stack,
            cornerRadius: 18,
            background: OnboardingWindow.BgBrush,
            borderBrush: OnboardingWindow.CardBorderBrush,
            borderThickness: 1.0,
            padding: new Wpf.Thickness(26, 14, 26, 24),
            effect: WpfHelpers.MakeShadow(blurRadius: 24, shadowDepth: 8, opacity: 0.48));
        shell.Margin = new Wpf.Thickness(12);
        shell.MouseLeftButtonDown += (_, _) =>
        {
            try { DragMove(); } catch (InvalidOperationException) { }
        };
        Content = shell;
    }
}
