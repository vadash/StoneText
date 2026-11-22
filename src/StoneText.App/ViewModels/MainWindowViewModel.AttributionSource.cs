using System.Windows.Input;
using StoneText.App.Bootstrap;
using StoneText.App.Persistence;

namespace StoneText.App.ViewModels;

/// <summary>The analysis Review can take: offline BookNLP or online analysis.</summary>
internal enum AttributionSource
{
    BookNlp,
    Online,
}

/// <summary>
/// The Book screen's attribution source beside the Analyze action: offline BookNLP, the default
/// with no settings, or online analysis with a QA toggle defaulting off and a streaming toggle
/// defaulting off. Both toggles persist through the configuration the same way the chain toggles
/// do. While the counted entries are zero the online option stays unselectable with the reason
/// naming the missing entries, so the gate reads before any run starts.
/// </summary>
internal sealed partial class MainWindowViewModel : System.ComponentModel.INotifyPropertyChanged
{
    private readonly ConfigDocument _document;
    private readonly int _llmEntryCount;
    private AttributionSource _selectedAttributionSource = AttributionSource.BookNlp;
    private bool _onlineQaEnabled;
    private bool _onlineStreamingEnabled;

    /// <summary>The chosen source; a request for online without entries keeps BookNLP.</summary>
    public AttributionSource SelectedAttributionSource
    {
        get => _selectedAttributionSource;
        set
        {
            if (value == AttributionSource.Online && !CanSelectOnline)
                value = AttributionSource.BookNlp;
            if (_selectedAttributionSource == value)
                return;
            _selectedAttributionSource = value;
            Raise(nameof(SelectedAttributionSource));
            Raise(nameof(IsBookNlpSelected));
            Raise(nameof(IsOnlineSelected));
        }
    }

    /// <summary>True while the offline BookNLP source is chosen.</summary>
    public bool IsBookNlpSelected => _selectedAttributionSource == AttributionSource.BookNlp;

    /// <summary>True while the online analysis source is chosen.</summary>
    public bool IsOnlineSelected => _selectedAttributionSource == AttributionSource.Online;

    /// <summary>Chooses offline BookNLP.</summary>
    public ICommand SelectBookNlpCommand { get; }

    /// <summary>Chooses online analysis; enabled only while entries exist.</summary>
    public ICommand SelectOnlineCommand { get; }

    /// <summary>The counted LLM entries beside the executable; null or missing reads as zero.</summary>
    public int LlmEntryCount => _llmEntryCount;

    /// <summary>Whether the online source may be chosen: at least one entry exists.</summary>
    public bool CanSelectOnline => _llmEntryCount > 0;

    /// <summary>
    /// Why the online source is unavailable; empty while entries exist.
    /// </summary>
    public string OnlineUnavailableReason => CanSelectOnline
        ? ""
        : "Online analysis is unavailable: no LLM entries beside the executable. Add entries to the .env file.";

    /// <summary>Whether the unavailable reason shows.</summary>
    public bool HasOnlineUnavailableReason => !CanSelectOnline;

    /// <summary>The online QA pass toggle; persists through the configuration on change.</summary>
    public bool OnlineQaEnabled
    {
        get => _onlineQaEnabled;
        set
        {
            if (_onlineQaEnabled == value)
                return;
            _onlineQaEnabled = value;
            Raise(nameof(OnlineQaEnabled));
            PersistAttributionToggles();
        }
    }

    /// <summary>The online streaming toggle; persists through the configuration on change.</summary>
    public bool OnlineStreamingEnabled
    {
        get => _onlineStreamingEnabled;
        set
        {
            if (_onlineStreamingEnabled == value)
                return;
            _onlineStreamingEnabled = value;
            Raise(nameof(OnlineStreamingEnabled));
            PersistAttributionToggles();
        }
    }

    /// <summary>
    /// Writes both toggles as one record. A refused write restores the toggles from the running
    /// document and reports on the Book failure line, so the display never disagrees with the file.
    /// </summary>
    private void PersistAttributionToggles()
    {
        try
        {
            _document.Save(_document.Current with
            {
                OnlineQaEnabled = _onlineQaEnabled,
                OnlineStreamingEnabled = _onlineStreamingEnabled,
            });
        }
        catch (BootstrapFailedException failure)
        {
            _onlineQaEnabled = _document.Current.OnlineQaEnabled;
            _onlineStreamingEnabled = _document.Current.OnlineStreamingEnabled;
            Raise(nameof(OnlineQaEnabled));
            Raise(nameof(OnlineStreamingEnabled));
            BookFailureText = failure.Message;
        }
    }
}
