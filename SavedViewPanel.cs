using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using static ToDoCal.Ui;

using static ToDoCal.Localization;

namespace ToDoCal;

internal static class SavedViewPanel
{
    public static FrameworkElement Create(Window owner, AppState state)
    {
        var error = Wrap("", 11, Danger);
        error.Visibility = Visibility.Collapsed;
        error.Margin = new(5, 4, 5, 0);
        var add = Button("+", () => NameView(owner, Translate("SaveView"), "", state.SaveView), SidebarFill, Ink,
            Translate("SaveCurrentView"), height: 25, padding: new(0), stroke: Line);
        add.Width = 26;
        var header = Columns(Fill, GridLength.Auto);
        var heading = Text(Translate("SavedViews"), 12, Ink, true);
        heading.Margin = new(5, 0, 0, 0);
        Put(header, heading, 0);
        Put(header, add, 1);
        var panel = Stack(header);
        panel.Margin = new(0, 0, 0, 10);

        foreach (var view in state.SavedViews)
        {
            var selected = state.Preferences.ActiveSavedViewId == view.Id;
            var row = Columns(Fill, GridLength.Auto);
            row.Margin = new(0, 3, 0, 0);
            var choose = Button(view.Name, () => Report(state.UseView(view)), selected ? Soft : SidebarFill,
                selected ? Accent : Ink, hint: view.Name, height: 28, padding: new(6, 0, 6, 0), size: 12);
            choose.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            AutomationProperties.SetItemStatus(choose, selected ? Translate("ActiveView") : "");
            if (selected)
            {
                var label = Columns(Fill, GridLength.Auto);
                Put(label, Text(view.Name, 12, Accent, true), 0);
                Put(label, Text("✓", 12, Accent, true), 1);
                choose.Content = label;
            }
            var options = Button("⋯", () => OpenOptions(row, view), SidebarFill, Muted, Translate("ViewOptions", view.Name),
                height: 28, padding: new(0));
            options.Width = 26;
            Put(row, choose, 0);
            Put(row, options, 1);
            panel.Children.Add(row);
        }
        panel.Children.Add(error);
        return panel;

        void Report(string? problem)
        {
            error.Text = problem ?? "";
            error.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        }

        void OpenOptions(FrameworkElement anchor, SavedView view)
        {
            var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
            var theme = state.Preferences.UsesDarkControls ? "Dark" : "Light";
            menu.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.{theme}.xaml")
            });
            Add(Translate("UpdateViewFilters"), () => Report(state.UpdateView(view)));
            Add(Translate("Rename"), () => NameView(owner, Translate("RenameView"), view.Name, name => state.RenameView(view, name)));
            Add(Translate("RemoveView"), () => Report(state.RemoveView(view)));
            menu.IsOpen = true;

            void Add(string label, Action run)
            {
                var item = new MenuItem { Header = label };
                item.Click += (_, _) => owner.Dispatcher.BeginInvoke(run);
                menu.Items.Add(item);
            }
        }
    }

    private static void NameView(Window owner, string title, string name, Func<string, string?> save)
    {
        var input = new TextBox
        {
            Text = name, Padding = new(7, 5, 7, 5), Margin = new(0, 4, 0, 0),
            Foreground = Brush(Ink), Background = Brush(Surface), CaretBrush = Brush(Ink), BorderBrush = Brush(Line)
        };
        AutomationProperties.SetName(input, Translate("ViewName"));
        var error = Wrap("", 12, Danger);
        error.Margin = new(0, 7, 0, 0);
        error.Visibility = Visibility.Collapsed;
        var dialog = new Window
        {
            Owner = owner, Title = title, ShowInTaskbar = false, Width = 380,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, Background = Brush(Backdrop), FontFamily = owner.FontFamily
        };
        StyleWindow(dialog);
        var confirm = Button(Translate("Save"), Save, AccentFill, OnAccent);
        confirm.IsDefault = true;
        var cancel = Button(Translate("Cancel"), dialog.Close, Surface, stroke: Line);
        cancel.IsCancel = true;
        cancel.Margin = new(6, 0, 0, 0);
        var actions = Row(confirm, cancel);
        actions.Margin = new(0, 14, 0, 0);
        dialog.Content = Box(Stack(Text(Translate("ViewName"), 13, Ink, true), input, error, actions), Backdrop, padding: new(18));
        dialog.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        dialog.ShowDialog();

        void Save()
        {
            if (save(input.Text) is not { } problem) { dialog.DialogResult = true; return; }
            error.Text = problem;
            error.Visibility = Visibility.Visible;
            input.Focus();
        }
    }
}
