using System.Windows.Controls;

namespace v2rayN.Base;

// SaeidN S25: builds the "Set category" submenu shared by the group
// selector, pinned chips and the subscription settings list. Items are
// rebuilt on every menu opening so categories created/renamed elsewhere
// show at once, with a check on the subscription's current category.
public static class SubCategoryMenu
{
    public static async Task FillAsync(
        MenuItem parent,
        SubItem? current,
        Func<string?, Task> assignAsync,
        Func<string, Task<string?>> createAndAssignAsync,
        Func<Task>? manageAsync = null)
    {
        parent.Items.Clear();
        var categories = await ConfigDbQuery.SubCategories();
        foreach (var category in categories)
        {
            var item = new MenuItem
            {
                Header = category.Name,
                IsCheckable = true,
                IsChecked = current?.CategoryId == category.Id,
            };
            var id = category.Id;
            item.Click += async (_, _) => await assignAsync(id);
            parent.Items.Add(item);
        }
        if (categories.Count > 0)
        {
            parent.Items.Add(new Separator());
        }
        var none = new MenuItem
        {
            Header = "No category",
            IsCheckable = true,
            IsChecked = current?.CategoryId.IsNullOrEmpty() == true,
        };
        none.Click += async (_, _) => await assignAsync(null);
        parent.Items.Add(none);

        var create = new MenuItem { Header = "New category…" };
        create.Click += async (_, _) =>
        {
            var name = PromptCategoryName();
            if (name.IsNullOrEmpty())
            {
                return;
            }
            var error = await createAndAssignAsync(name);
            if (error.IsNotEmpty())
            {
                MessageBox.Show(error, "Category", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        parent.Items.Add(create);

        if (manageAsync != null)
        {
            var manage = new MenuItem { Header = "Manage categories…" };
            manage.Click += async (_, _) => await manageAsync();
            parent.Items.Add(manage);
        }
    }

    // Small modal name prompt (no existing text-input dialog in the app).
    public static string? PromptCategoryName()
    {
        var textBox = new TextBox { MinWidth = 260, Margin = new Thickness(12, 12, 12, 4) };
        var ok = new Button
        {
            Content = "OK",
            MinWidth = 90,
            Margin = new Thickness(4),
            IsDefault = true,
        };
        var cancel = new Button
        {
            Content = "Cancel",
            MinWidth = 90,
            Margin = new Thickness(4),
            IsCancel = true,
        };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(8),
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = "Category name:",
            Margin = new Thickness(12, 12, 12, 0),
        });
        panel.Children.Add(textBox);
        panel.Children.Add(buttons);

        var window = new Window
        {
            Title = "New category",
            Content = panel,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Application.Current?.MainWindow,
            ShowInTaskbar = false,
        };
        ok.Click += (_, _) => window.DialogResult = true;
        window.Loaded += (_, _) => textBox.Focus();
        return window.ShowDialog() == true
            ? SubCategoryLogic.NormalizeName(textBox.Text)
            : null;
    }
}
