using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Benson.Core.State;
using Benson.Core.Updates;

namespace Benson.Linux.UI;

/// <summary>
/// Asks someone who already finished setup, once, whether Benson may update itself. It never takes the keyboard from
/// the app in front, and closing it is a no. New users find the same question in the Setup page.
/// </summary>
internal sealed class UpdateQuestionWindow : Window
{
    public UpdateQuestionWindow(AppState state)
    {
        Title = "Benson Updates";
        Width = 400;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowActivated = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = UiKit.PanelBg;
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        Content = new StackPanel
        {
            Margin = new Thickness(18, 16),
            Spacing = 8,
            Children =
            {
                UiKit.Text(UpdateText.Question, 15, UiKit.White, FontWeight.SemiBold, wrap: true),
                Answers(yes =>
                {
                    state.UpdatesAutomatically = yes;
                    Close();
                })
            }
        };
    }

    /// <summary>The detail line and the two buttons.</summary>
    public static Control Answers(Action<bool> onAnswer)
    {
        var yes = UiKit.Button(UpdateText.Yes, () => onAnswer(true), primary: true);
        yes.Name = "UpdatesYes";
        var no = UiKit.Button(UpdateText.No, () => onAnswer(false));
        no.Name = "UpdatesNo";
        return new StackPanel
        {
            Spacing = 12,
            Children =
            {
                UiKit.Text(UpdateText.QuestionDetail, 12, UiKit.Muted, wrap: true),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { yes, no } }
            }
        };
    }
}
