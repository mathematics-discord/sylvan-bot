using System.Runtime.CompilerServices;

namespace Sylvan.Shared;

public readonly record struct Some<T>(T Value)
{
    internal bool IsInitialized { get; } = true;
}

[Union]
public readonly struct Option<T> : Option<T>.IUnionMembers
{
    private readonly Some<T> _some;

    private Option(Some<T> some) => _some = some;

    public interface IUnionMembers : IUnion
    {
        bool HasValue { get; }
        static Option<T> Create(Some<T> some) => new Option<T>(some);

        bool TryGetValue(out Some<T> some);
    }

    object? IUnion.Value => _some.IsInitialized ? _some : null;

    bool IUnionMembers.HasValue => _some.IsInitialized;

    bool IUnionMembers.TryGetValue(out Some<T> some)
    {
        some = _some;
        return _some.IsInitialized;
    }
}