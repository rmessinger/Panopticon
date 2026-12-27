namespace Panopticon.Tests.Guards;

/// <summary>Bracket and header frames tracked by <see cref="GeneralsSourceAnalyzer"/>.</summary>
public enum GeneralsFrameKind
{
    Root,

    /// <summary>Namespace, class, struct, record, interface, or enum body. Member initializers start here.</summary>
    Type,

    /// <summary>Method, accessor, control-flow, or lambda body.</summary>
    Body,

    /// <summary>Array, object, or collection initializer body.</summary>
    Init,

    /// <summary>Switch expression or statement body.</summary>
    Switch,

    /// <summary>Collection expression or index initializer square brackets.</summary>
    Collection,

    /// <summary>Indexer access square brackets.</summary>
    Index,

    /// <summary>Call, constructor invocation, or <c>new</c> argument list.</summary>
    ParenCall,

    /// <summary>Method or constructor parameter list.</summary>
    ParenParam,

    /// <summary>Attribute argument list.</summary>
    ParenAttr,

    /// <summary>Attribute square brackets.</summary>
    BracketAttr,

    /// <summary>Argument of <c>nameof</c>, which names a symbol and carries no value.</summary>
    Excluded,
}
