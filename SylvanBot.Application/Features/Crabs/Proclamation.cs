using System.Text.Json;
using System.Text.Json.Serialization;

namespace SylvanBot.Application.Features.Crabs;

/// <summary>Permanent Order 02 receipt. The only send permission is a freshly committed attempt.</summary>
/// <param name="State">Monotone progress from conversion to verified readback.</param>
/// <param name="Channel">Gameplay destination checked at release and pinned for recovery.</param>
/// <param name="After">Exclusive history boundary observed before sending.</param>
/// <param name="Marker">Unique text component ID reserved for this attempt.</param>
/// <param name="Message">Verified Discord message ID. Deletion never reopens a receipt.</param>
public sealed record Proclamation(Proclamation.Stage State, ulong Channel = 0, ulong After = 0, int Marker = 0, ulong Message = 0)
{
    /// <summary>The established Mathematics Discord Navy.</summary>
    public const ulong Guild = 268882317391429632;

    /// <summary>Only the production application can send or verify this dispatch.</summary>
    public const ulong Sylvan = 1047638135653285929;

    /// <summary>Durable milestones, independent of board publication.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<Stage>))]
    public enum Stage
    {
        /// <summary>Awaiting an operator decision.</summary>
        Pending,

        /// <summary>Released for the checked channel, with no attempt yet.</summary>
        Released,

        /// <summary>Discord may have accepted the send. Search before doing anything else.</summary>
        Attempting,

        /// <summary>Read back from Discord and complete forever.</summary>
        Verified,
    }

    /// <summary>Created only by the original production data transaction.</summary>
    public static Proclamation Pending { get; } = new Proclamation(Stage.Pending);

    /// <summary>Reads a previously created obligation without inventing one from missing data.</summary>
    public static Proclamation Read(string json) =>
        JsonSerializer.Deserialize<Proclamation>(json) ?? throw new InvalidDataException("Invalid Order 02 receipt.");

    /// <summary>Accepts a signal once, and only for the current gameplay destination.</summary>
    public Proclamation Release(ulong signal, ulong gameplay) =>
        this == Pending && signal != 0 && signal == gameplay ? new Proclamation(Stage.Released, signal) : this;

    /// <summary>Freezes the search boundary and component ID before the sole create request.</summary>
    public Proclamation Begin(ulong after, int marker) =>
        State == Stage.Released && Channel != 0 && marker > 0
            ? this with { State = Stage.Attempting, After = after, Marker = marker }
            : throw new InvalidOperationException("No released Order 02 obligation.");

    /// <summary>Accepts a positively identified readback above the saved boundary.</summary>
    public Proclamation Confirm(ulong message) =>
        State == Stage.Attempting && message > After
            ? this with { State = Stage.Verified, Message = message }
            : throw new InvalidOperationException("Invalid Order 02 receipt.");

    /// <summary>Writes a self-contained receipt to guild settings.</summary>
    public string Write() => JsonSerializer.Serialize(this);
}
