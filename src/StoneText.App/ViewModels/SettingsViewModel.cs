using System.ComponentModel;
using System.Globalization;
using StoneText.App.Bootstrap;
using StoneText.App.Persistence;
using StoneText.App.ProcessControl;

namespace StoneText.App.ViewModels;

/// <summary>
/// The Settings screen: the five tunable config values edited as text, the automatic CPU budget
/// resolved through the same launch plan the app uses, and a commit that writes the validated
/// document through <see cref="ConfigStore"/>. The view commits on lost focus, on Enter, and at
/// once when the automatic CPU toggle changes. The store owns every range rule, so a rejected value
/// surfaces the store's own message; this screen only refuses text that is not a whole number and a
/// manual CPU budget above the automatic maximum, which the file itself cannot express.
/// Every refusal keeps the edits and leaves the file untouched. A commit that matches the running
/// document writes nothing and clears the line, so a mere focus change leaves no trace. The screen
/// never claims a live change: a write reports the restart requirement only. A failed write also
/// reaches the window's bottom line through <see cref="FailureRecorded"/>.
/// </summary>
internal sealed class SettingsViewModel : INotifyPropertyChanged
{
    /// <summary>The one success wording: the file is written, the running app still uses the old values.</summary>
    internal const string RestartRequirement = "Saved. Restart StoneText to apply the new values.";

    private AppConfig _config;
    private readonly string _appDirectory;
    private readonly ProcessorTopology _topology;
    private readonly int _automaticThreads;

    private string _edgeSockets;
    private string _cpuThreads;
    private string _phononGpuRequests;
    private string _omniVoiceGpuRequests;
    private string _exportConcurrency;
    private bool _isCpuAuto;
    private string _statusText = "";

    /// <summary>
    /// <paramref name="config"/> is the already-loaded record and <paramref name="topology"/> the
    /// startup layout both the app and this screen resolve plans from. The file is never re-read.
    /// </summary>
    public SettingsViewModel(AppConfig config, string appDirectory, ProcessorTopology topology)
    {
        _config = config;
        _appDirectory = appDirectory;
        _topology = topology;
        _automaticThreads = PlanThreadsForBudget(ChildLaunchPlan.AutomaticThreadBudget);
        _isCpuAuto = config.PhononCpuThreads == ChildLaunchPlan.AutomaticThreadBudget;
        _edgeSockets = Text(config.EdgeConcurrency);
        _cpuThreads = Text(_isCpuAuto ? _automaticThreads : config.PhononCpuThreads);
        _phononGpuRequests = Text(config.PhononGpuRequests);
        _omniVoiceGpuRequests = Text(config.OmniVoiceGpuRequests);
        _exportConcurrency = Text(config.ExportConcurrency);
    }

    public string EdgeSockets
    {
        get => _edgeSockets;
        set => Set(ref _edgeSockets, value);
    }

    /// <summary>
    /// True while the disk value is automatic; the text then only shows the resolved count. The
    /// toggle commits at once, because it is the one control whose change is already a whole value.
    /// </summary>
    public bool IsCpuAuto
    {
        get => _isCpuAuto;
        set
        {
            if (!Set(ref _isCpuAuto, value))
                return;
            Raise(nameof(IsCpuManual));
            Raise(nameof(CpuPlanThreads));
            Raise(nameof(CpuPlanText));
            Commit();
        }
    }

    public bool IsCpuManual => !_isCpuAuto;

    /// <summary>
    /// The automatic budget the machine resolves to: every sibling of every host core. It is also
    /// the ceiling for a manual budget, so a manual value never plans more threads than automatic.
    /// </summary>
    public int CpuResolvedThreads => _automaticThreads;

    public string CpuThreads
    {
        get => _cpuThreads;
        set
        {
            if (Set(ref _cpuThreads, value))
            {
                Raise(nameof(CpuPlanThreads));
                Raise(nameof(CpuPlanText));
            }
        }
    }

    /// <summary>The threads the plan will actually use: automatic as resolved, manual floored to whole cores.</summary>
    public int CpuPlanThreads => _isCpuAuto
        ? _automaticThreads
        : int.TryParse(_cpuThreads, NumberStyles.Integer, CultureInfo.InvariantCulture, out int threads)
            && threads >= 1
                ? PlanThreadsForBudget(threads)
                : 0;

    /// <summary>The two counts the CPU row shows: what automatic resolves to and what the plan uses.</summary>
    public string CpuPlanText =>
        $"Automatic resolves to {_automaticThreads} threads; the plan uses {CpuPlanThreads} threads.";

    public string PhononGpuRequests
    {
        get => _phononGpuRequests;
        set => Set(ref _phononGpuRequests, value);
    }

    public string OmniVoiceGpuRequests
    {
        get => _omniVoiceGpuRequests;
        set => Set(ref _omniVoiceGpuRequests, value);
    }

    public string ExportConcurrency
    {
        get => _exportConcurrency;
        set => Set(ref _exportConcurrency, value);
    }

    /// <summary>The one line: a write's restart requirement or a refusal's reason, never both.</summary>
    public string StatusText
    {
        get => _statusText;
        private set => Set(ref _statusText, value);
    }

    /// <summary>
    /// Raised with the same message a failed write puts on the Settings line, so the window's
    /// bottom line names Settings when the user is looking at another screen.
    /// </summary>
    public event Action<string>? FailureRecorded;

    /// <summary>
    /// Writes the five edited values as one validated document. The view calls this when a field
    /// loses focus, on Enter, and from the CPU toggle. A draft equal to the running document is not
    /// written and clears the line, so focus movement alone never touches the file. A refusal keeps
    /// every edit and leaves the file at the last value that passed.
    /// </summary>
    public void Commit()
    {
        if (!TryBuildDraft(out AppConfig draft))
            return;
        if (draft == _config)
            return;

        try
        {
            ConfigStore.Save(draft, _appDirectory);
        }
        catch (BootstrapFailedException failure)
        {
            StatusText = failure.Message;
            FailureRecorded?.Invoke(failure.Message);
            return;
        }

        _config = draft;
        StatusText = RestartRequirement;
    }

    private bool TryBuildDraft(out AppConfig draft)
    {
        draft = _config;
        StatusText = "";
        if (!TryRead(EdgeSockets, "Edge sockets", out int edge))
            return false;
        int cpuThreads;
        if (_isCpuAuto)
        {
            cpuThreads = ChildLaunchPlan.AutomaticThreadBudget;
        }
        else if (!TryRead(CpuThreads, "CPU thread budget", out cpuThreads))
        {
            return false;
        }

        if (!TryRead(PhononGpuRequests, "Phonon GPU requests", out int phononGpu)
            || !TryRead(OmniVoiceGpuRequests, "OmniVoice GPU requests", out int omniVoiceGpu)
            || !TryRead(ExportConcurrency, "Export concurrency", out int export))
        {
            return false;
        }

        if (!_isCpuAuto && cpuThreads > _automaticThreads)
        {
            StatusText =
                $"CPU thread budget must not be more than the automatic maximum of {_automaticThreads} threads. Nothing was saved.";
            return false;
        }

        draft = _config with
        {
            EdgeConcurrency = edge,
            PhononCpuThreads = cpuThreads,
            PhononGpuRequests = phononGpu,
            OmniVoiceGpuRequests = omniVoiceGpu,
            ExportConcurrency = export,
        };
        return true;
    }

    private bool TryRead(string text, string label, out int value)
    {
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return true;
        StatusText = $"{label} must be a whole number. Nothing was saved.";
        return false;
    }

    /// <summary>The sum of the plan's per-child thread counts: what the batch will actually run.</summary>
    private int PlanThreadsForBudget(int cpuThreads) =>
        ChildLaunchPlan.ForSynthesis(_topology, cpuThreads).Slots.Sum(slot => slot.ThreadCount);

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    private bool Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string property = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        Raise(property);
        return true;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise(string property) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
