using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace StoneText.App.Controls;

/// <summary>
/// A <see cref="Border"/> that answers UI Automation. A plain border has no automation peer, so
/// an AutomationId set on it never reaches the UIA tree. This border presents itself as a group
/// and keeps its children in the tree, so a surface that only draws chrome can carry the id a
/// client reads without gaining any visual element.
/// </summary>
public sealed class AutomationBorder : Border
{
    protected override AutomationPeer OnCreateAutomationPeer() => new AutomationBorderPeer(this);
}

/// <summary>
/// The peer for <see cref="AutomationBorder"/>: a structural group, not a control the user
/// operates, whose child elements stay reachable through the automation tree.
/// </summary>
internal sealed class AutomationBorderPeer(AutomationBorder owner) : FrameworkElementAutomationPeer(owner)
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

    protected override bool IsControlElementCore() => true;
}
