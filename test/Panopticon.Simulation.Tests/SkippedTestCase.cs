#nullable enable

using System;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Panopticon.Tests;

/// <summary>
/// A test case that a discoverer reports as skipped, with a reason, because the host cannot run it.
/// A skip reason set on the attribute itself takes precedence.
/// </summary>
public sealed class SkippedTestCase : XunitTestCase
{
    private string _hostSkipReason = "";

    [Obsolete("Called by the xUnit deserializer only.")]
    public SkippedTestCase()
    {
    }

    public SkippedTestCase(
        IMessageSink diagnosticMessageSink,
        TestMethodDisplay defaultMethodDisplay,
        TestMethodDisplayOptions defaultMethodDisplayOptions,
        ITestMethod testMethod,
        string hostSkipReason)
        : base(diagnosticMessageSink, defaultMethodDisplay, defaultMethodDisplayOptions, testMethod)
    {
        _hostSkipReason = hostSkipReason;
    }

    public override void Serialize(IXunitSerializationInfo data)
    {
        base.Serialize(data);
        data.AddValue(nameof(_hostSkipReason), _hostSkipReason);
    }

    public override void Deserialize(IXunitSerializationInfo data)
    {
        // The base class can compute the skip reason while it deserializes.
        _hostSkipReason = data.GetValue<string>(nameof(_hostSkipReason));
        base.Deserialize(data);
    }

    protected override string GetSkipReason(IAttributeInfo factAttribute) =>
        base.GetSkipReason(factAttribute) ?? _hostSkipReason;
}
