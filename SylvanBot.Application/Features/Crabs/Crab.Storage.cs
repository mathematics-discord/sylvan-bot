namespace SylvanBot.Application.Features.Crabs;

// EF needs nullable CLR scalars for SQL NULL. These accessors share the immutable record's storage.
public sealed partial record Crab
{
    internal string? StoredName
    {
        get => Name.ValueOrDefault;
        init => Name = value is null ? default : new Optional<string>(value);
    }

    internal ulong? StoredNamer
    {
        get => NamedBy.HasValue ? NamedBy.Value : null;
        init => NamedBy = value.HasValue ? new Optional<ulong>(value.Value) : default;
    }

    internal DateTimeOffset? StoredNamingTime
    {
        get => NamedAtUtc.HasValue ? NamedAtUtc.Value : null;
        init => NamedAtUtc = value.HasValue ? new Optional<DateTimeOffset>(value.Value) : default;
    }

    internal DateTimeOffset? StoredFirstSighting
    {
        get => FirstSeenUtc.HasValue ? FirstSeenUtc.Value : null;
        init => FirstSeenUtc = value.HasValue ? new Optional<DateTimeOffset>(value.Value) : default;
    }
}
