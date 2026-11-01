using System.Windows;

namespace StoneText.App;

/// <summary>
/// Code-behind for the shared casting resources. The picker's rules live in the view model and its
/// command gates, so the dictionary carries no handlers; the class exists because x:Class requires
/// one beside the markup.
/// </summary>
public partial class CastingStyles : ResourceDictionary
{
}
