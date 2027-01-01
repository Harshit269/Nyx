using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace PhoneBridge;

/// <summary>
/// "Stop pop-ups from": the person or group, and the whole app, each for an hour, eight hours or
/// always. The same few lines on a pop-up (its bell) and on a notification's card.
/// </summary>
public static class QuietChooser
{
    static readonly (string Label, string Say, TimeSpan? Span)[] Spans =
    {
        ("1 h", "for an hour", TimeSpan.FromHours(1)), ("8 h", "for 8 hours", TimeSpan.FromHours(8)), ("Always", "from now on", null)
    };

    /// <param name="choose">Whole app or just the chat, and for how long (null: always).</param>
    /// <param name="wake">Pop-ups again, for the quiet one with this key.</param>
    public static FrameworkElement Build(PopSource from, QuietList list, Action<bool, TimeSpan?> choose, Action<string> wake)
    {
        var panel = new StackPanel();
        var head = Text("Stop pop-ups from", "Ink2", 12.5);
        head.Margin = new Thickness(0, 0, 0, 6);
        panel.Children.Add(head);
        if (from.Chat.Length > 0) panel.Children.Add(Row(from.Chat, from.ChatKey, false));
        panel.Children.Add(Row(from.AppName, from.AppKey, true));
        var foot = Text("They still show in " + (from.Pkg == PopSource.Texts ? "Messages" : "Notifications") + ".", "Ink3", 12);
        foot.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(foot);
        return panel;

        FrameworkElement Row(string name, string key, bool app)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2), LastChildFill = true, MinHeight = 30 };
            var picks = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(picks, Dock.Right);
            row.Children.Add(picks);
            if (list.Find(key, DateTime.UtcNow) is { } quiet)
            {
                string say = QuietList.Say(quiet.Until, DateTime.Now);
                var till = Text(char.ToUpper(say[0]) + say[1..], "Ink3", 12);
                till.Margin = new Thickness(0, 0, 6, 0);
                till.VerticalAlignment = VerticalAlignment.Center;
                picks.Children.Add(till);
                picks.Children.Add(Pick("Show again", "Show pop-ups from " + name + " again", () => wake(key)));
            }
            else
                foreach (var (label, say, span) in Spans)
                    picks.Children.Add(Pick(label, "Quiet " + name + " " + say, () => choose(app, span)));
            var who = Text(name, "Ink", 13.5);
            who.FontWeight = FontWeights.SemiBold;
            who.VerticalAlignment = VerticalAlignment.Center;
            who.Margin = new Thickness(0, 0, 8, 0);
            who.ToolTip = name;
            row.Children.Add(who);
            return row;
        }
    }

    /// <summary>"Quiet for an hour", for the line that confirms it.</summary>
    public static string Say(string name, TimeSpan? span) =>
        name + " is quiet " + (Spans.FirstOrDefault(s => s.Span == span).Say ?? "for a while") + ".";

    static Button Pick(string label, string say, Action run)
    {
        var b = new Button
        {
            Style = Theme.StyleOf("BtnQuiet"), Content = label, Height = 28, Padding = new Thickness(9, 0, 9, 0), FontSize = 12.5, Cursor = Cursors.Hand, Tag = "14",
            ToolTip = say
        };
        AutomationProperties.SetName(b, say);
        b.Click += (_, e) => { e.Handled = true; run(); };
        return b;
    }

    static TextBlock Text(string text, string ink, double size)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis };
        t.SetResourceReference(TextBlock.ForegroundProperty, ink);
        return t;
    }
}
