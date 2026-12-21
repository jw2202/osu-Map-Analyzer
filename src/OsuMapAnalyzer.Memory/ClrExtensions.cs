using System;
using System.Collections.Generic;
using Microsoft.Diagnostics.Runtime;

namespace OsuMapAnalyzer.Memory;

/// <summary>
/// Field access by name. Every helper takes several candidate names so a path keeps working across lazer
/// versions that renamed a field, and fails with a <see cref="FieldPathException"/> that lists the alternatives.
/// </summary>
internal static class ClrExtensions
{
    private const int max_collection_items = 4096;

    public static bool DerivesFrom(this ClrType? type, string typeName)
    {
        for (int depth = 0; type != null && depth < 32; depth++)
        {
            if (type.Name == typeName)
                return true;

            type = type.BaseType;
        }

        return false;
    }

    /// <summary>Follows an object reference field.</summary>
    public static ClrObject Hop(this ClrObject obj, params string[] names) => obj.ReadObjectField(resolve(obj, names));

    public static string? Str(this ClrObject obj, params string[] names) => obj.ReadStringField(resolve(obj, names));

    public static T Val<T>(this ClrObject obj, params string[] names)
        where T : unmanaged
        => obj.ReadField<T>(resolve(obj, names));

    public static ClrInstanceField Field(this ClrObject obj, params string[] names) => obj.Type!.GetFieldByName(resolve(obj, names))!;

    /// <summary>The elements of an array, List&lt;T&gt;, Stack&lt;T&gt; or ReadOnlyCollection&lt;T&gt; of references.</summary>
    public static List<ClrObject> Items(this ClrObject collection)
    {
        var items = new List<ClrObject>();

        if (!collection.IsValid)
            return items;

        ClrObject storage = collection;
        int count = -1;

        if (!collection.IsArray)
        {
            ClrType type = collection.Type!;

            if (type.GetFieldByName("list") != null)
                return collection.ReadObjectField("list").Items();

            // List<T> keeps "_items", Stack<T> keeps "_array"; both track the used length in "_size".
            storage = collection.Hop("_items", "_array");
            count = collection.Val<int>("_size");

            if (!storage.IsValid || !storage.IsArray)
                return items;
        }

        ClrArray array = storage.AsArray();
        int length = array.Length;

        if (count < 0 || count > length)
            count = length;

        // A torn read can produce a nonsense length; no list we care about is anywhere near this long.
        count = Math.Min(count, max_collection_items);

        for (int i = 0; i < count; i++)
            items.Add(array.GetObjectValue(i));

        return items;
    }

    private static string resolve(ClrObject obj, string[] names)
    {
        if (!obj.IsValid)
            throw new InvalidOperationException($"Expected an object with one of [{string.Join(", ", names)}] but reached null or unreadable memory.");

        ClrType type = obj.Type!;

        foreach (string name in names)
        {
            if (type.GetFieldByName(name) != null)
                return name;
        }

        throw FieldPathException.For(type, names);
    }
}
