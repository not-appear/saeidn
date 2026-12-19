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
        _filter = selected != null && text == selected.Remarks ? string.Empty : text.Trim();
        _view.View.Refresh();
        if (_filter.IsNotEmpty() && _combo.IsKeyboardFocusWithin)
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
        _suppress = true;
        try
        {
            _filter = string.Empty;
            _view.View.Refresh();
            _combo.SelectedItem = selected;
            _combo.Text = selected.Remarks;
        }
        finally
        {
            _suppress = false;
        }
    }
}
