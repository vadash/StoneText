using System.Text.Json.Nodes;
using StoneText.App.BookProcessing;
using StoneText.App.Conversion;
using StoneText.App.Edge;
using StoneText.App.Tests.Fixtures;
using StoneText.App.Tests.Infrastructure;
using StoneText.App.Workflow;
using StoneText.App.Workspace;
using Xunit;

namespace StoneText.App.Tests.Conversion;

/// <summary>The idle provider the recovery tests share.</summary>
internal static class RecoveryTestSupport
{
    /// <summary>A provider that writes two native frames per request and never fails.</summary>
    internal static ScriptedProvider IdleProvider() => new(
        ReadyWorkflow.Catalog(), ScriptedProvider.Writing(ConversionTestSupport.NativeFrames(2), 2));
}
