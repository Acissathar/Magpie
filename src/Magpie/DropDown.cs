using System.ComponentModel;

namespace Magpie;

/// <summary>A drop-down list in the app's colors that hands the mouse wheel to its parent while closed, so scrolling the panel past it never changes its choice.</summary>
sealed class DropDown : ComboBox
{
    // ====================
    // Properties
    // ====================
    /// <summary>When set, a choice only highlighted in the open list and left with Esc or a click away is put back to the last pick once the list closes.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsPickOnly { get; init; }
    /// <summary>The choice the user last picked, or the one SetChoice last showed.</summary>
    public int PickedIndex { get; private set; } = -1;

    // ====================
    // Constructor
    // ====================
    public DropDown()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        FlatStyle = FlatStyle.Flat;
        BackColor = Palette.Panel2;
        ForeColor = Palette.Text;
    }

    // ====================
    // ComboBox Overrides
    // ====================
    // A window that does not use the wheel passes it up to its own parent, so it reaches the scrolling panel
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == FormParts.MouseWheelMessage && !DroppedDown && Parent != null)
            FormParts.ForwardWheel(Parent, m.WParam, m.LParam);
        else
            base.WndProc(ref m);
    }

    // Only a pick by the user raises this; showing a choice in code does not
    protected override void OnSelectionChangeCommitted(EventArgs e)
    {
        PickedIndex = SelectedIndex;
        base.OnSelectionChangeCommitted(e);
    }

    // A pick arrives with the close, before any posted call runs, so the restore never undoes a real pick
    protected override void OnDropDownClosed(EventArgs e)
    {
        base.OnDropDownClosed(e);
        if (IsPickOnly)
            BeginInvoke(() =>
            {
                if (SelectedIndex != PickedIndex)
                    SelectedIndex = PickedIndex;
            });
    }

    // ====================
    // Public Methods
    // ====================
    /// <summary>Shows the choice as the picked one.</summary>
    public void SetChoice(int index)
    {
        PickedIndex = index;
        SelectedIndex = index;
    }
}
