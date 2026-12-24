using Xunit;

namespace Panopticon.Tests.Content.Importing.Ron;

/// <summary>
/// Serializes every test that reads or mutates the RON_PATH environment variable, so the
/// locator definition tests and the later installed Rise of Nations tests cannot race each
/// other's environment mutation.
/// </summary>
[CollectionDefinition("Ron install", DisableParallelization = true)]
public sealed class RonTestCollection
{
}
