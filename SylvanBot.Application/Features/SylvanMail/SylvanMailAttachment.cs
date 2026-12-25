namespace SylvanBot.Application.Features.SylvanMail;

public sealed record SylvanMailAttachment(string Url, string Filename, int Size, bool Spoiler);