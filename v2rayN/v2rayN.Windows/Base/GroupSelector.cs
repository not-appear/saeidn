using System.Collections;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace v2rayN.Base;

// SaeidN: type-to-filter behaviour for the subscription-group dropdown that
// replaced the chip wall (which filled half the window at 157 subscriptions).
// The dropdown edits a filtered view over the groups; picking an item sets
// the text to its name, and that exact match must not filter the list down
// to one. Searching without picking restores the real selected group.
public sealed class GroupSelector
{
    private readonly ComboBox _combo;
    private readonly CollectionViewSource _view;
    private readonly Func<SubItem?> _getSelected;
    private string _filter = string.Empty;
    private bool _suppress;

    private GroupSelector(ComboBox combo, IEnumerable items, Func<SubItem?> getSelected)
    {
        _combo = combo;
        _getSelected = getSelected;
        _view = new CollectionViewSource { Source = items };
        _view.Filter += (_, e) =>
        {
            e.Accepted = _filter.IsNullOrEmpty()
                || (e.Item is SubItem item
                    && item.Remarks?.Contains(_filter, StringComparison.CurrentCultureIgnoreCase) == true);
        };
        _combo.ItemsSource = _view.View;
        _combo.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(OnTextChanged));
        _combo.DropDownClosed += (_, _) => RestoreSelection();
        _combo.LostKeyboardFocus += (_, _) => RestoreSelection();
    }

    public static GroupSelector Attach(ComboBox combo, IEnumerable items, Func<SubItem?> getSelected)
        => new(combo, items, getSelected);

    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppress)
        {
            return;
        }
        var text = _combo.Text ?? string.Empty;
        var selected = _getSelected();
        var filter = selected != null && text == selected.Remarks ? string.Empty : text.Trim();
        // SaeidN: only refresh the view when the filter really changed.
        // Refreshing on every text change (including the ones selection
        // itself causes) invalidated the combo selection, which set the
        // text again — a UI-thread spin that hung the app on selection.
        if (filter == _filter)
        {
            return;
        }
        _filter = filter;
        _suppress = true;
        try
        {
            _view.View.Refresh();
        }
        finally
        {
            _suppress = false;
        }
        if (_filter.IsNotEmpty() && _combo.IsKeyboardFocusWithin && !_combo.IsDropDownOpen)
        {
            _combo.IsDropDownOpen = true;
        }
    }

    private void RestoreSelection()
    {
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
        _suppress = true;
        try
        {
            _filter = string.Empty;
            _view.View.Refresh();
            if (!ReferenceEquals(_combo.SelectedItem, selected))
            {
                _combo.SelectedItem = selected;
            }
            if (_combo.Text != selected.Remarks)
            {
                _combo.Text = selected.Remarks;
            }
        }
        finally
        {
            _suppress = false;
        }
    }
}
