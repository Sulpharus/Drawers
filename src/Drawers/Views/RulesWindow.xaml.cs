using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Drawers.Core;
using Drawers.Services;
using Microsoft.Win32;

namespace Drawers.Views;

/// <summary>Edit glob rules that file new Desktop/Downloads/… files into drawers.</summary>
public partial class RulesWindow : Window
{
    readonly DrawerManager _manager;
    ConfigService Config => App.Current.Config;
    List<SortRule> Rules => Config.Config.Rules;

    public RulesWindow(DrawerManager manager)
    {
        _manager = manager;
        InitializeComponent();
        Glass.Apply(this);
        Render();
    }

    void Changed()
    {
        Config.Changed();
        App.Current.Rules.Restart();
    }

    void Render()
    {
        RuleList.Children.Clear();
        if (Rules.Count == 0)
            RuleList.Children.Add(new TextBlock { Text = "No rules yet. Example: *.pdf; *.docx from Desktop → Documents.", Foreground = (Brush)FindResource("FgDim"), FontSize = 12.5, Margin = new Thickness(2, 8, 0, 0) });
        foreach (var rule in Rules) RuleList.Children.Add(Row(rule));
    }

    static string SourceLabel(string folder) => folder is "Desktop" or "Downloads" ? folder : Path.GetFileName(folder.TrimEnd('\\')) is { Length: > 0 } n ? n : folder;

    UIElement Row(SortRule rule)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition());

        var enabled = new CheckBox { IsChecked = rule.Enabled, Style = (Style)FindResource("Toggle"), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Enabled" };
        enabled.Click += (_, _) => { rule.Enabled = enabled.IsChecked == true; Changed(); };

        var patterns = new TextBox { Text = rule.Patterns, Style = (Style)FindResource("Field"), Margin = new Thickness(10, 0, 8, 0), ToolTip = "File patterns, e.g. *.pdf; *.docx" };
        patterns.LostFocus += (_, _) =>
        {
            var p = patterns.Text.Trim();
            if (p.Length == 0) { patterns.Text = rule.Patterns; return; }
            if (p != rule.Patterns) { rule.Patterns = p; Changed(); }
        };

        var delete = new Button { Style = (Style)FindResource("CloseButton"), ToolTip = "Delete rule" };
        delete.Click += (_, _) => { Rules.Remove(rule); Changed(); Render(); };

        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(36, 8, 0, 0) };
        line.Children.Add(Text("from"));
        var source = Picker(SourceLabel(rule.SourceFolder));
        source.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = source };
            foreach (var preset in new[] { "Desktop", "Downloads" })
                menu.Items.Add(Item(preset, rule.SourceFolder == preset, () => { rule.SourceFolder = preset; Changed(); Render(); }));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Choose folder…", false, () =>
            {
                var dlg = new OpenFolderDialog { Title = "Watch folder" };
                if (dlg.ShowDialog(this) == true) { rule.SourceFolder = dlg.FolderName; Changed(); Render(); }
            }));
            menu.IsOpen = true;
        };
        line.Children.Add(source);
        line.Children.Add(Text("into"));
        var target = Picker(_manager.Drawers.FirstOrDefault(d => d.Model.Id == rule.TargetDrawerId)?.Title ?? "Choose drawer");
        target.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = target };
            foreach (var d in _manager.Drawers)
                menu.Items.Add(Item(d.Title, d.Model.Id == rule.TargetDrawerId, () => { rule.TargetDrawerId = d.Model.Id; Changed(); Render(); }));
            menu.IsOpen = true;
        };
        line.Children.Add(target);
        line.Children.Add(Text(rule.SourceFolder == "Desktop" || FileNaming.SameDirectory(RulesEngine.Resolve(rule.SourceFolder), AppPaths.UserDesktop) ? "· moves files" : "· links files"));

        Grid.SetColumn(patterns, 1);
        Grid.SetColumn(delete, 2);
        Grid.SetRow(line, 1);
        Grid.SetColumnSpan(line, 3);
        grid.Children.Add(enabled);
        grid.Children.Add(patterns);
        grid.Children.Add(delete);
        grid.Children.Add(line);
        return new Border { Child = grid, Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF)) };
    }

    TextBlock Text(string s) => new() { Text = s, Foreground = (Brush)FindResource("FgDim"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };

    Button Picker(string label) => new()
    {
        Content = label + "  ▾", Style = (Style)FindResource("GhostButton"), Height = 28, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 0),
    };

    static MenuItem Item(string header, bool check, Action click)
    {
        var mi = new MenuItem { Header = header, IsChecked = check };
        mi.Click += (_, _) => click();
        return mi;
    }

    void OnAddRule(object sender, RoutedEventArgs e)
    {
        var first = _manager.Drawers.FirstOrDefault();
        Rules.Add(new SortRule { Patterns = "*.pdf; *.docx", SourceFolder = "Desktop", TargetDrawerId = first?.Model.Id ?? Guid.Empty });
        Changed();
        Render();
    }

    void OnApplyNow(object sender, RoutedEventArgs e)
    {
        System.Windows.Input.Keyboard.ClearFocus(); // commit a pattern being edited
        int n = App.Current.Rules.ApplyNow();
        Status.Text = n == 1 ? "Filed 1 item" : $"Filed {n} items";
    }

    void OnClose(object sender, RoutedEventArgs e) => Close();
}
