using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace v2rayN.Base;

// SaeidN S26: category section collapse that sticks. The group header
// Expander binds IsExpanded two-way to the first sub's
// CategoryExpanded (filled from the category's persisted Collapsed
// flag), so a section he closed is still closed next time the menu
// opens and after an app restart. Toggling updates every sub in the
// group (so a view refresh cannot resurrect the old state from a
// different first row) and persists by category name.
public static class SubCategoryExpander
{
    public static void OnExpanded(object sender, RoutedEventArgs e) => OnToggled(sender, expanded: true);

    public static void OnCollapsed(object sender, RoutedEventArgs e) => OnToggled(sender, expanded: false);

    private static void OnToggled(object sender, bool expanded)
    {
        if (sender is not Expander { DataContext: CollectionViewGroup group }
            || group.Name is not string name
            || name.IsNullOrEmpty())
        {
            return;
        }
        foreach (var sub in group.Items.OfType<SubItem>())
        {
            sub.CategoryCollapsed = !expanded;
        }
        _ = PersistAsync(name, !expanded);
    }

    private static async Task PersistAsync(string name, bool collapsed)
    {
        try
        {
            await ConfigDbHandler.SetSubCategoryCollapsedByName(name, collapsed);
        }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(SubCategoryExpander), ex);
        }
    }
}
