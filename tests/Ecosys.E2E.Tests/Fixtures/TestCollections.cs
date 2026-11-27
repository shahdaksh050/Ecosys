using Xunit;

namespace Ecosys.E2E.Tests.Fixtures;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SequentialOsBoundaryCollection
{
    public const string Name = "SequentialOsBoundary";
}
