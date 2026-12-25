using System.Windows.Controls;

namespace StandardCsvAnonymize.App;

public sealed class ManagementTable : DataGrid
{
    // Restore a filtered selection in one change notification, even after
    // declining a selection change or committing several thousand edits.
    internal void SelectRows(IReadOnlyList<object> rows)
    {
        if (rows.Count == 0) UnselectAll();
        else if (rows.Count == 1 && SelectedItems.Count <= 1) SelectedItem = rows[0];
        else if (rows.Count == Items.Count) SelectAll();
        else
        {
            BeginUpdateSelectedItems();
            try
            {
                SelectedItems.Clear();
                foreach (var row in rows) SelectedItems.Add(row);
            }
            finally { EndUpdateSelectedItems(); }
        }
        if (rows.Count != 0) ScrollIntoView(rows[0]);
    }
}
