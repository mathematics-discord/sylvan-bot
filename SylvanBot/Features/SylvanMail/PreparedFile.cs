namespace SylvanBot.Features.SylvanMail;

internal readonly record struct PreparedFile(string Name, bool Spoiler, byte[] Bytes);