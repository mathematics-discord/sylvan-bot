using System.Text.Json;
using System.Text.Json.Serialization;

namespace SylvanBot.Application.Features.Crabs;

public sealed record CrabPublication(
    CrabPublication.Post[] Active,
    CrabPublication.Post[] Retiring,
    CrabPublication.Attempt? Sending,
    GazetteIssue? Reserved)
{
    public enum Slot
    {
        Register,
        Office,
        Navy,
        Gazette,
    }

    [JsonIgnore]
    public GazetteIssue? Current => Find(Slot.Gazette)?.Identity.Issue;

    public static CrabPublication Read(string? json) => json is null
        ? new CrabPublication([], [], null, null)
        : JsonSerializer.Deserialize<CrabPublication>(json) ?? throw new InvalidDataException("Invalid publication checkpoint.");

    public string Write() => JsonSerializer.Serialize(this);

    public Post? Find(Slot slot) => Array.Find(Active, post => post.Identity.Slot == slot);

    public Optional<GazetteIssue> Next(CrabSettings settings, DateTimeOffset now)
    {
        if (Sending is not null || settings.CommissionedAtUtc is not { } first || settings.ClosedThrough is not { } closed)
            return default;

        if (Reserved is not null)
            return Reserved;

        return GazetteIssue.Due(now, GazetteIssue.Day(first), closed, Current);
    }

    public bool Complete(ulong destination)
    {
        ulong previous = 0;
        foreach (Slot slot in Enum.GetValues<Slot>())
        {
            Post? post = Find(slot);
            if (post is null)
                return slot == Slot.Gazette && Reserved is null;

            if (!post.Follows(destination, previous))
                return false;

            previous = post.Id;
        }

        return Reserved is null;
    }

    public CrabPublication Begin(Attempt attempt)
    {
        if (Sending is not null || (attempt.Slot == Slot.Gazette) != (attempt.Issue is not null))
            throw new InvalidOperationException("Conflicting publication attempt.");

        return this with { Sending = attempt };
    }

    public CrabPublication Reject() => this with { Sending = null };

    public CrabPublication Cleaned(ulong id)
    {
        Post[] remaining = Retiring
            .Where(post => post.Id != id)
            .ToArray();
        return this with { Retiring = remaining };
    }

    public bool Candidate(ulong channel, ulong id, int component)
    {
        return Sending is { } attempt && attempt.Channel == channel && id > attempt.After && component == attempt.Component
            && !Array.Exists(Active, post => post.Id == id)
            && !Array.Exists(Retiring, post => post.Id == id);
    }

    public CrabPublication Confirm(ulong destination, ulong id, ulong? attachment, bool complete)
    {
        Attempt attempt = Sending ?? throw new InvalidOperationException("No outstanding publication.");
        if (!Candidate(attempt.Channel, id, attempt.Component))
            throw new InvalidOperationException("A replacement must follow the confirmed prefix.");

        Post post = new Post(attempt, id, attachment);
        var newIssue = attempt.Issue is not null && attempt.Issue != Current;
        if (destination != attempt.Channel || !complete || attempt.Proof.HasFile != attachment.HasValue)
        {
            // A displaced or partial issue still owns its number, but cannot advance coverage.
            return this with
            {
                Sending = null,
                Retiring = [.. Retiring, post],
                Reserved = newIssue ? attempt.Issue : Reserved,
            };
        }

        Post? previous = Find(attempt.Slot);
        var remaining = Active
            .Where(p => p.Identity.Slot != attempt.Slot);
        return this with
        {
            Sending = null,
            Reserved = newIssue ? null : Reserved,
            Active = [.. remaining, post],
            Retiring = previous is null ? Retiring : [.. Retiring, previous],
        };
    }

    public CrabPublication Updated(Post existing, Proof proof, ulong? attachment)
    {
        Post updated = existing with { Identity = existing.Identity with { Proof = proof }, Attachment = attachment };
        Post[] active = Active
            .Select(post => post == existing ? updated : post)
            .ToArray();
        return this with { Active = active };
    }

    public union Update(CrabPublication, Receipt, Rejection);

    public sealed record Receipt(ulong Id, ulong? Attachment, bool Complete);

    public sealed record Rejection;

    public sealed record Proof(string TextHash, int Bytes, string? FileHash)
    {
        [JsonIgnore]
        public bool HasFile => FileHash is not null;
    }

    public sealed record Attempt(ulong Channel, Slot Slot, int Component, ulong After, GazetteIssue? Issue, Proof Proof)
    {
        public bool CanReserve(ulong? destination, GazetteIssue? current, Optional<GazetteIssue> due) =>
            Channel == destination && (Issue is null || Issue == current || Issue == due.ValueOrDefault);
    }

    public sealed record Post(Attempt Identity, ulong Id, ulong? Attachment)
    {
        public bool Follows(ulong channel, ulong previous) => Identity.Channel == channel && Id > previous;
    }
}
