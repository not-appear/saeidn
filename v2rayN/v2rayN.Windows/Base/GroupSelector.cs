using System.Collections;
using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace v2rayN.Base;

// SaeidN: type-to-filter behaviour for the subscription-group dropdown that
// replaced the chip wall (which filled half the window at 157 subscriptions).
//
// The previous version could hang the whole app on picking a group. Three
// feedback paths fed each other on the UI thread:
//  1. Attach() ran on every WhenActivated with no disposal, so handlers and
//     CollectionViewSources accumulated; every stale selector still reacted
//     to text/focus changes and rewrote the combo's Text/SelectedItem, which
//     re-triggered the other selectors (each guard only suppressed itself).
//  2. The combo's ItemsSource is an ICollectionView, so WPF synchronized
//     selection with the view's currency by default: Refresh() after a
//     filter change moved the currency, which moved SelectedItem, which set
//     the text, which re-filtered and refreshed again.
//  3. Any text change filtered — including the text the combo itself sets
//     when a selection is picked — so picking a group refreshed the view,
//     invalidating the very selection just made.
//
// This version breaks all three by construction:
//  - Attach is idempotent per ComboBox (one selector, one view, one set of
//    handlers) and Dispose removes everything; views DisposeWith their
//    activation disposables.
//  - IsSynchronizedWithCurrentItem is off: view currency can never move the
//    selection, and selection can never move the currency.
//  - Filtering happens only for text the user actually typed (a preview
//    input/key event immediately before the text change). Selection-driven
//    or programmatic text changes never filter, never refresh, never open
//    the dropdown.
//  - One reentrancy guard covers every handler, and restore only writes
//    SelectedItem/Text when they actually differ.
public sealed class GroupSelector : IDisposable
{
    private static readonly ConditionalWeakTable<ComboBox, GroupSelector> Attached = new();

    private readonly ComboBox _combo;
    private readonly CollectionViewSource _view;
    private Func<SubItem?> _getSelected;
    // SaeidN S26: main-window top selector only — subs of a hidden
    // category are filtered out (selected group excepted, see
    // SubCategoryLogic.IsVisibleInTopSelector). The profile-select
    // picker keeps showing everything.
    private readonly bool _hideHiddenCategories;
    private string _filter = string.Empty;
    private bool _inHandler;
    private long _userEditTick;
    private bool _disposed;

    private GroupSelector(ComboBox combo, IEnumerable items, Func<SubItem?> getSelected,
        bool hideHiddenCategories = false)
    {
        _combo = combo;
        _getSelected = getSelected;
        _hideHiddenCategories = hideHiddenCategories;
        _view = new CollectionViewSource { Source = items };
        // SaeidN S25: group the dropdown by subscription category.
        // Sorting is view-only (the underlying collection keeps its
        // Sort order): "All" first (empty section name, header hidden),
        // then categories in their order, uncategorized last; inside a
        // category the subscriptions keep their own Sort order. The
        // collapsible headers + counts are the ComboBox GroupStyle.
        _view.SortDescriptions.Add(new SortDescription(nameof(SubItem.CategorySort), ListSortDirection.Ascending));
        _view.SortDescriptions.Add(new SortDescription(nameof(SubItem.CategoryName), ListSortDirection.Ascending));
        _view.SortDescriptions.Add(new SortDescription(nameof(SubItem.Sort), ListSortDirection.Ascending));
        _view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SubItem.CategoryName)));
        _view.Filter += OnViewFilter;
        // SaeidN: see header — currency must not drive selection.
        _combo.IsSynchronizedWithCurrentItem = false;
        _combo.ItemsSource = _view.View;
        _combo.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(OnTextChanged));
        _combo.AddHandler(UIElement.PreviewTextInputEvent, new TextCompositionEventHandler(OnPreviewTextInput), true);
        _combo.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnPreviewKeyDown), true);
        _combo.DropDownClosed += OnDropDownClosed;
        _combo.LostKeyboardFocus += OnLostKeyboardFocus;
        _combo.SelectionChanged += OnSelectionChanged;
    }

    public static GroupSelector Attach(ComboBox combo, IEnumerable items, Func<SubItem?> getSelected,
        bool hideHiddenCategories = false)
    {
        if (Attached.TryGetValue(combo, out var existing) && !existing._disposed)
        {
            // SaeidN: re-activation must not stack another selector on the
            // same combo; just point the live one at the current view model.
            existing._getSelected = getSelected;
            if (!ReferenceEquals(existing._view.Source, items))
            {
                existing.RunGuarded(() => existing._view.Source = items);
            }
            return existing;
        }
        var selector = new GroupSelector(combo, items, getSelected, hideHiddenCategories);
        Attached.AddOrUpdate(combo, selector);
        return selector;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _combo.RemoveHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(OnTextChanged));
        _combo.RemoveHandler(UIElement.PreviewTextInputEvent, new TextCompositionEventHandler(OnPreviewTextInput));
        _combo.RemoveHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnPreviewKeyDown));
        _combo.DropDownClosed -= OnDropDownClosed;
        _combo.LostKeyboardFocus -= OnLostKeyboardFocus;
        _combo.SelectionChanged -= OnSelectionChanged;
        _view.Filter -= OnViewFilter;
        Attached.Remove(_combo);
        if (ReferenceEquals(_combo.ItemsSource, _view.View))
        {
            _combo.ItemsSource = null;
        }
    }

    private void OnViewFilter(object sender, FilterEventArgs e)
    {
        // SaeidN S25: search across categories — name or category name
        // (typing a category shows its whole section).
        // SaeidN S26: hidden categories stay out of the top selector
        // even when searched; the selected group is always accepted.
        e.Accepted = e.Item is SubItem item
                     && (!_hideHiddenCategories
                         || SubCategoryLogic.IsVisibleInTopSelector(item, _getSelected()?.Id))
                     && (_filter.IsNullOrEmpty() || SubCategoryLogic.MatchesFilter(item, _filter));
    }

    private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        _userEditTick = Environment.TickCount64;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Keys that edit the text without a text-input event.
        if (e.Key is Key.Back or Key.Delete
            || ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key is Key.V or Key.X))
        {
            _userEditTick = Environment.TickCount64;
        }
    }

    private bool ConsumeUserEdit()
    {
        var tick = _userEditTick;
        _userEditTick = 0;
        // The text change caused by typing follows its input event in the
        // same input processing; anything later is not the user's typing.
        return tick != 0 && Environment.TickCount64 - tick < 500;
    }

    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_inHandler || _disposed)
        {
            return;
        }
        if (!ConsumeUserEdit())
        {
            // SaeidN: selection-driven or programmatic text change. Never
            // filter/refresh/open here — that was the hang's feedback loop.
            return;
        }
        var text = (_combo.Text ?? string.Empty).Trim();
        var selected = _getSelected();
        var filter = selected != null && text == selected.Remarks ? string.Empty : text;
        if (filter == _filter)
        {
            return;
        }
        RunGuarded(() =>
        {
            var stopwatch = Stopwatch.StartNew();
            _filter = filter;
            _view.View.Refresh();
            if (stopwatch.ElapsedMilliseconds > 200)
            {
                Logging.SaveLog($"GroupSelector filterRefresh ms={stopwatch.ElapsedMilliseconds} filterLen={_filter.Length}");
            }
            if (_filter.IsNotEmpty() && _combo.IsKeyboardFocusWithin && !_combo.IsDropDownOpen)
            {
                _combo.IsDropDownOpen = true;
            }
        });
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // A pick is not typing; drop any pending user-edit mark so the text
        // the combo sets for the pick cannot be mistaken for a search.
        _userEditTick = 0;
        if (e.AddedItems.Count > 0 && e.AddedItems[0] is SubItem picked)
        {
            Logging.SaveLog($"GroupSelector selectionChanged id={picked.Id} remarks={picked.Remarks}");
        }
    }

    private void OnDropDownClosed(object? sender, EventArgs e)
    {
        _userEditTick = 0;
        RestoreSelection();
    }

    private void OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_combo.IsKeyboardFocusWithin || _combo.IsDropDownOpen)
        {
            return;
        }
        _userEditTick = 0;
        RestoreSelection();
    }

    private void RestoreSelection()
    {
        if (_inHandler || _disposed)
        {
            return;
        }
        var selected = _getSelected();
        if (selected == null)
        {
            return;
        }
        if (_filter.IsNullOrEmpty()
            && ReferenceEquals(_combo.SelectedItem, selected)
            && _combo.Text == selected.Remarks)
        {
            return;
        }
        RunGuarded(() =>
        {
            var stopwatch = Stopwatch.StartNew();
            if (_filter.IsNotEmpty())
            {
                _filter = string.Empty;
                _view.View.Refresh();
            }
            if (!ReferenceEquals(_combo.SelectedItem, selected))
            {
                _combo.SelectedItem = selected;
            }
            if (_combo.Text != selected.Remarks)
            {
                _combo.Text = selected.Remarks;
            }
            if (stopwatch.ElapsedMilliseconds > 200)
            {
                Logging.SaveLog($"GroupSelector restore ms={stopwatch.ElapsedMilliseconds}");
            }
        });
    }

    private void RunGuarded(Action action)
    {
        if (_inHandler)
        {
            return;
        }
        _inHandler = true;
        try
        {
            action();
        }
        finally
        {
            _inHandler = false;
        }
    }
}
