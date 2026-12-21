using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Diagnostics.Runtime;

namespace OsuMapAnalyzer.Memory;

/// <summary>
/// Thrown when a lazer type no longer has a field this reader relies on. The message lists the fields the type
/// does have, which is normally enough to spot a rename after a lazer update.
/// </summary>
public sealed class FieldPathException : Exception
{
    public string TypeName { get; }
    public IReadOnlyList<string> Wanted { get; }
    public IReadOnlyList<string> Available { get; }

    private FieldPathException(string typeName, IReadOnlyList<string> wanted, IReadOnlyList<string> available)
        : base($"{typeName} has none of [{string.Join(", ", wanted)}]; it has [{string.Join(", ", available)}]")
    {
        TypeName = typeName;
        Wanted = wanted;
        Available = available;
    }

    internal static FieldPathException For(ClrType type, IReadOnlyList<string> wanted) =>
        new FieldPathException(type.Name ?? "(unnamed type)", wanted, type.Fields.Select(f => f.Name ?? "?").ToArray());
}
