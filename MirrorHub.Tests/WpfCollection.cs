using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// Tests that touch <c>Application.Current.Resources</c>.
///
/// WPF's Application is per-process, and more than one cannot exist in an
/// AppDomain. Any test that merges a palette into it is mutating global state,
/// so two such classes running in parallel will swap dictionaries out from
/// under each other — which surfaced as
/// "Cannot create more than one System.Windows.Application instance" and as a
/// StaticResource failing to resolve halfway through loading Theme.xaml.
///
/// xUnit runs the classes in one collection serially, which is the whole fix.
/// </summary>
[CollectionDefinition(Name)]
public sealed class WpfCollection
{
    public const string Name = "WPF application resources";
}
