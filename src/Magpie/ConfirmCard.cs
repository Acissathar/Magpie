namespace Magpie;

/// <summary>The dialog card that asks a question answered with a confirm button or Cancel; Cancel, Esc and closing change nothing, and the keyboard starts on Cancel.</summary>
sealed class ConfirmCard : DialogCard
{
    // ====================
    // Properties
    // ====================
    internal FlatButton CancelButton => dismissButton;

    // ====================
    // Fields
    // ====================
    internal readonly Label message;
    internal readonly FlatButton confirmButton = new("") { IsPrimary = true };
    readonly DialogHost host;
    Action? onConfirmed;

    // ====================
    // Constructor
    // ====================
    /// <param name="host">The overlay the card is shown on.</param>
    public ConfirmCard(DialogHost host) : base(false, "Cancel", (_, _) => { }, _ => { })
    {
        this.host = host;
        message = CreateHint(Face.Body, "");
        message.ForeColor = Palette.Text;
        SetButtons([], [dismissButton, confirmButton]);
        SetSections(message);
        confirmButton.Click += HandleConfirmClicked;
    }

    // ====================
    // Event Handlers
    // ====================
    // The card closes first, so the keyboard is back where it was when the action runs
    void HandleConfirmClicked(object? sender, EventArgs e)
    {
        var action = onConfirmed;
        RequestClose();
        action?.Invoke();
    }

    // ====================
    // Public Methods
    // ====================
    /// <summary>Shows the question over the window with the keyboard on Cancel; pressing the button reading confirmText closes the card and runs the action.</summary>
    public void Ask(string question, string confirmText, Action onConfirmed)
    {
        message.Text = question;
        confirmButton.Text = confirmText;
        this.onConfirmed = onConfirmed;
        host.Show(this);
        dismissButton.Focus();
    }

    /// <summary>Sets the padding, spacing and fonts for the current screen scale.</summary>
    public override void ApplyScale()
    {
        base.ApplyScale();
        // A question needs no title, so its strip takes no room
        titleLabel.Height = 0;
    }

    /// <summary>Called after the host has hidden the card; the action is dropped, so a card closed any other way changes nothing.</summary>
    public override void HandleClosed() => onConfirmed = null;
}
