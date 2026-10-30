using System.Reflection;
using StoneText.App.Speech;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.ViewModels;
using StoneText.App.Workflow;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>
/// The one conversion start gate: the viewmodel's Start command and the workflow's start read the
/// same verdict, so a disabled button and a refused run name the same reason. The gate owns the
/// book facts, the caller's import flag, and the speech provider count; no caller re-lists them.
/// </summary>
public sealed class ConversionGateTests
{
    private const string ImportReason = "Nothing to convert: import an EPUB first.";
    private const string AnalysisReason = "Nothing to convert: analyze the included chapters first.";
    private const string ProviderReason = "No speech provider is wired into the workflow for synthesis.";
    private const string UnfinishedNotice =
        "An unfinished conversion exists. Resume it or discard its working data before starting another book; the book and its cast stay frozen.";

    private static void MarshalInline(Action action) => action();

    private static ScriptedProvider Provider() => new(
        ReadyWorkflow.Catalog(),
        (_, _, _) => throw new NotSupportedException("The start gate never synthesizes."));

    private static (BookWorkflow Workflow, MainWindowViewModel Model, ScriptedProvider Provider) ReadyModel(
        string caseDirectory, bool assignVoices = true)
    {
        ScriptedProvider provider = Provider();
        ReadyWorkflow ready = ReadyWorkflow.Create(caseDirectory, provider, assignVoices: assignVoices);
        var model = new MainWindowViewModel(ready.Workflow, new TtsProviderRegistry(provider), MarshalInline);
        return (ready.Workflow, model, provider);
    }

    /// <summary>
    /// A complete cast needs a voice catalog, and only a provider publishes one, so a ready book
    /// with no provider cannot be wired from outside. The test swaps the workflow's registry to
    /// reach the state where the provider term is the only refusal.
    /// </summary>
    private static void ReplaceProviders(BookWorkflow workflow, TtsProviderRegistry providers) =>
        typeof(BookWorkflow)
            .GetField("_providers", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(workflow, providers);

    [Fact]
    public void A_fresh_workflow_is_refused_and_names_the_missing_import()
    {
        var workflow = new BookWorkflow(
            WorkPaths.NewCaseDirectory("conversion-gate-fresh"), new TtsProviderRegistry(Provider()));

        ConversionStart gate = workflow.StartGate(importing: false);

        Assert.False(gate.Allowed);
        Assert.Equal(ImportReason, gate.Problems[0]);
        Assert.Equal(AnalysisReason, gate.Problems[1]);
        Assert.StartsWith("The cast is not ready to convert: ", gate.Problems[2]);
        Assert.Equal(string.Join(" ", gate.Problems), gate.Message);
    }

    [Fact]
    public void A_ready_book_with_a_provider_is_allowed_and_enables_the_command()
    {
        (BookWorkflow workflow, MainWindowViewModel model, _) =
            ReadyModel(WorkPaths.NewCaseDirectory("conversion-gate-ready"));

        ConversionStart gate = workflow.StartGate(importing: false);

        Assert.True(gate.Allowed);
        Assert.Empty(gate.Problems);
        Assert.Equal("", gate.Message);
        Assert.True(model.StartConversionCommand.CanExecute(null));
    }

    [Fact]
    public async Task No_speech_provider_is_refused_and_disables_the_command()
    {
        (BookWorkflow workflow, MainWindowViewModel model, ScriptedProvider provider) =
            ReadyModel(WorkPaths.NewCaseDirectory("conversion-gate-no-provider"));
        ReplaceProviders(workflow, TtsProviderRegistry.Empty);

        ConversionStart gate = workflow.StartGate(importing: false);

        Assert.False(gate.Allowed);
        Assert.Equal([ProviderReason], gate.Problems);
        Assert.Equal(ProviderReason, gate.Message);
        Assert.False(model.StartConversionCommand.CanExecute(null));
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => workflow.StartConversionAsync(CancellationToken.None));
        Assert.Equal(ProviderReason, error.Message);
        Assert.Empty(provider.Requests);
    }

    [Fact]
    public void An_analysis_in_flight_refuses_the_start()
    {
        (BookWorkflow workflow, MainWindowViewModel model, _) =
            ReadyModel(WorkPaths.NewCaseDirectory("conversion-gate-analyzing"));

        using (workflow.BeginAnalysisRun())
        {
            ConversionStart gate = workflow.StartGate(importing: false);

            Assert.False(gate.Allowed);
            Assert.Equal(["An analysis is running; wait for it before starting a conversion."], gate.Problems);
            Assert.False(model.StartConversionCommand.CanExecute(null));
        }
    }

    [Fact]
    public void An_import_in_flight_refuses_a_ready_book()
    {
        (BookWorkflow workflow, _, _) =
            ReadyModel(WorkPaths.NewCaseDirectory("conversion-gate-importing"));

        ConversionStart gate = workflow.StartGate(importing: true);

        Assert.False(gate.Allowed);
        Assert.Equal(["An import is running; wait for it before starting a conversion."], gate.Problems);
    }

    [Fact]
    public void A_cast_that_is_not_ready_refuses_the_start_and_names_its_problems()
    {
        (BookWorkflow workflow, MainWindowViewModel model, _) =
            ReadyModel(WorkPaths.NewCaseDirectory("conversion-gate-not-ready"), assignVoices: false);

        ConversionStart gate = workflow.StartGate(importing: false);

        Assert.False(gate.Allowed);
        string refusal = Assert.Single(gate.Problems);
        Assert.StartsWith("The cast is not ready to convert: ", refusal);
        Assert.Contains("Narrator has no voice chosen yet.", refusal);
        Assert.Equal(refusal, gate.Message);
        Assert.False(model.StartConversionCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_locked_book_refuses_the_start_with_the_lock_notice()
    {
        ReadyWorkflow ready = await ReadyWorkflow.InterruptAfterCommitsAsync(
            WorkPaths.NewCaseDirectory("conversion-gate-locked"), commits: 1);
        var model = new MainWindowViewModel(
            ready.Workflow, new TtsProviderRegistry(Provider()), MarshalInline);

        ConversionStart gate = ready.Workflow.StartGate(importing: false);

        Assert.False(gate.Allowed);
        Assert.Equal([UnfinishedNotice], gate.Problems);
        Assert.False(model.StartConversionCommand.CanExecute(null));
    }

    [Fact]
    public void A_refusal_lists_the_problems_in_gate_order()
    {
        var workflow = new BookWorkflow(WorkPaths.NewCaseDirectory("conversion-gate-order"));

        ConversionStart gate = workflow.StartGate(importing: true);

        Assert.False(gate.Allowed);
        Assert.Equal(
            [
                "An import is running; wait for it before starting a conversion.",
                ImportReason,
                AnalysisReason,
            ],
            gate.Problems.Take(3).ToArray());
        Assert.StartsWith("The cast is not ready to convert: ", gate.Problems[3]);
        Assert.Equal(ProviderReason, gate.Problems[^1]);
        Assert.Equal(string.Join(" ", gate.Problems), gate.Message);
    }
}
