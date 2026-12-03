using Avalonia.Automation.Peers;
using Avalonia.Controls;

namespace MeetingTranslator.App;

public sealed class ApiKeyTextBox : TextBox
{
    protected override Type StyleKeyOverride => typeof(TextBox);

    // Avalonia's TextBox peer exposes Text through UI Automation even when PasswordChar is set.
    protected override AutomationPeer OnCreateAutomationPeer() => new ApiKeyAutomationPeer(this);

    private sealed class ApiKeyAutomationPeer(ApiKeyTextBox owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Edit;
    }
}
