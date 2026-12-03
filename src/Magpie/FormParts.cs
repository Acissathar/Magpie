using System.Runtime.InteropServices;

namespace Magpie;

/// <summary>Builders and helpers the viewer panel and the dialogs share: section titles, check boxes, one-row grids, plain text boxes and their suggestions, the dark scroll bar, wheel forwarding and run-and-toast.</summary>
static class FormParts
{
    // ====================
    // Constants
    // ====================
    internal const int MouseWheelMessage = 0x020A;
    const int HitTestMessage = 0x0084;
    const int HitTransparent = -1;

    // ====================
    // Event Handlers
    // ====================
    static void HandleScrollHostCreated(object? sender, EventArgs e)
    {
        if (sender is Control control)
            SetWindowTheme(control.Handle, "DarkMode_Explorer", null);
    }

    // ====================
    // Public Methods
    // ====================
    /// <summary>A section title above its field, in capitals; ScaleSectionTitles gives it its font and margins.</summary>
    public static Label SectionTitle(string text) => new() { Text = text.ToUpperInvariant(), AutoSize = true, UseMnemonic = false, ForeColor = Palette.Dim };

    /// <summary>Sets the font and the margins of section titles for the owner's screen scale.</summary>
    public static void ScaleSectionTitles(Control owner, params Label[] titles)
    {
        var font = Faces.Get(Face.SmallButton, owner);
        var margin = new Padding(Palette.Scale(14, owner), Palette.Scale(6, owner), Palette.Scale(14, owner), Palette.Scale(5, owner));
        foreach (var title in titles)
        {
            title.Font = font;
            title.Margin = margin;
        }
    }

    /// <summary>A check box in the app's colors, for a panel-colored background.</summary>
    public static CheckBox CheckBox(string text) => new() { Text = text, AutoSize = true, UseMnemonic = false, ForeColor = Palette.Text, BackColor = Palette.Panel };

    /// <summary>A one-row grid whose cell at fillColumn takes the width the others leave; the other cells keep their size.</summary>
    public static TableLayoutPanel Row(DockStyle dock, int fillColumn, params Control[] cells)
    {
        var row = new TableLayoutPanel { Dock = dock, AutoSize = true, ColumnCount = cells.Length };
        for (int i = 0; i < cells.Length; i++)
        {
            row.ColumnStyles.Add(new ColumnStyle(i == fillColumn ? SizeType.Percent : SizeType.AutoSize, 100));
            cells[i].Anchor = i == fillColumn ? AnchorStyles.Left | AnchorStyles.Right : AnchorStyles.None;
            cells[i].Margin = Padding.Empty;
            row.Controls.Add(cells[i], i, 0);
        }
        return row;
    }

    /// <summary>Gives the control's native scroll bar the dark theme once its window exists.</summary>
    public static void UseDarkScrollbar(Control control) => control.HandleCreated += HandleScrollHostCreated;

    /// <summary>A borderless text box in the app's text color on the fill.</summary>
    public static TextBox PlainTextBox(Color fill, string placeholder) => new() { BorderStyle = BorderStyle.None, BackColor = fill, ForeColor = Palette.Text, PlaceholderText = placeholder };

    /// <summary>Makes the box suggest the words as the user types; the same words again leave the box as it is, since replacing them is slow.</summary>
    public static void SetSuggestions(TextBox box, IEnumerable<string> words)
    {
        var list = words.ToArray();
        if (box.AutoCompleteSource == AutoCompleteSource.CustomSource && box.AutoCompleteCustomSource.Cast<string>().SequenceEqual(list))
            return;
        var source = new AutoCompleteStringCollection();
        source.AddRange(list);
        box.AutoCompleteMode = AutoCompleteMode.Suggest;
        box.AutoCompleteSource = AutoCompleteSource.CustomSource;
        box.AutoCompleteCustomSource = source;
    }

    /// <summary>Runs the action; a file, access or system failure shows its message as an error toast and returns false.</summary>
    public static bool TryOrToast(Action<string, bool> toast, Action action)
    {
        try
        {
            action();
            return true;
        }
        // Cancel in the Windows error dialog of a Recycle Bin move throws OperationCanceledException
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException or OperationCanceledException)
        {
            toast(ex.Message, true);
            return false;
        }
    }

    /// <summary>Sends a mouse wheel message to the control's window, as if the wheel turned over it.</summary>
    public static void ForwardWheel(Control target, nint wParam, nint lParam) => SendMessage(target.Handle, MouseWheelMessage, wParam, lParam);

    /// <summary>Answers a hit test as see-through, so mouse input goes to the window under the control; true when the message was one, false for any other, which the caller passes on.</summary>
    public static bool PassHitTest(ref Message m)
    {
        if (m.Msg != HitTestMessage)
            return false;
        m.Result = HitTransparent;
        return true;
    }

    // ====================
    // Internal Helpers
    // ====================
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    static extern int SetWindowTheme(nint window, string subAppName, string? subIdList);

    [DllImport("user32.dll")]
    static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);
}
