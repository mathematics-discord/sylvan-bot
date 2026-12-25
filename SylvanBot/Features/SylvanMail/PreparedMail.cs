using SylvanBot.Application.Features.SylvanMail;

namespace SylvanBot.Features.SylvanMail;

internal sealed class PreparedMail(string text, ImmutableArray<PreparedFile> files, string prefix)
{
    public ImmutableArray<string> Chunks { get; } = SylvanMailContent.SplitContent(text, 2000 - prefix.Length);
    public string Prefix { get; } = prefix;
    public ImmutableArray<PreparedFile> Files { get; } = files;
}