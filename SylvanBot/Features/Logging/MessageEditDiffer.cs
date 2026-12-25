using System.Text;
using DiffPlex;
using DiffPlex.Chunkers;
using DiffPlex.Model;

namespace SylvanBot.Features.Logging;

internal static class MessageEditDiffer
{
    private const double SimilarTokenThreshold = 0.5;
    private const string Red = "\e[1;31m";
    private const string Green = "\e[1;32m";
    private const string Reset = "\e[0m";

    private static readonly CustomFunctionChunker TokenChunker = new CustomFunctionChunker(s => ChunkTokens(s).ToList());

    public static (string Before, string After) BuildDiff(string before, string after)
    {
        DiffResult diff = Differ.Instance.CreateDiffs(
            before,
            after,
            ignoreWhiteSpace: false,
            ignoreCase: false,
            TokenChunker);

        StringBuilder beforeBuilder = new StringBuilder();
        StringBuilder afterBuilder = new StringBuilder();
        AppendDiff(diff, beforeBuilder, afterBuilder, refineTokens: true);

        return (beforeBuilder.ToString(), afterBuilder.ToString());
    }

    private static void AppendDiff(DiffResult diff, StringBuilder before, StringBuilder after, bool refineTokens)
    {
        int beforePosition = 0;

        foreach (DiffBlock? block in diff.DiffBlocks)
        {
            AppendUnchanged(diff.PiecesOld, beforePosition, block.DeleteStartA, before, after);
            DiffResult? characterDiff = refineTokens ? GetCharacterRefinement(diff, block) : null;

            if (characterDiff is null)
            {
                AppendChanged(before, diff.PiecesOld, block.DeleteStartA, block.DeleteCountA, Red);
                AppendChanged(after, diff.PiecesNew, block.InsertStartB, block.InsertCountB, Green);
            }
            else

                AppendDiff(characterDiff, before, after, refineTokens: false);


            beforePosition = block.DeleteStartA + block.DeleteCountA;
        }

        AppendUnchanged(diff.PiecesOld, beforePosition, diff.PiecesOld.Count, before, after);
    }

    private static DiffResult? GetCharacterRefinement(DiffResult tokenDiff, DiffBlock block)
    {
        bool isSingleTokenReplacement = block is { DeleteCountA: 1, InsertCountB: 1 };

        if (!isSingleTokenReplacement)
            return null;

        string beforeToken = tokenDiff.PiecesOld[block.DeleteStartA];
        string afterToken = tokenDiff.PiecesNew[block.InsertStartB];

        DiffResult characterDiff = Differ.Instance.CreateDiffs(
            beforeToken,
            afterToken,
            ignoreWhiteSpace: false,
            ignoreCase: false,
            CharacterChunker.Instance
        );

        int removedCharacters = characterDiff.DiffBlocks.Sum(change => change.DeleteCountA);

        int addedCharacters = characterDiff.DiffBlocks.Sum(change => change.InsertCountB);

        int commonCharacters = Math.Max(beforeToken.Length - removedCharacters, afterToken.Length - addedCharacters);
        int longestTokenLength = Math.Max(beforeToken.Length, afterToken.Length);

        bool tokensAreSimilar = longestTokenLength > 0 && (double)commonCharacters / longestTokenLength >= SimilarTokenThreshold;

        return tokensAreSimilar ? characterDiff : null;
    }

    private static void AppendUnchanged(IReadOnlyList<string> pieces, int start, int end, StringBuilder before, StringBuilder after)
    {
        for (int index = start; index < end; index++)
        {
            before.Append(pieces[index]);
            after.Append(pieces[index]);
        }
    }

    private static void AppendChanged(StringBuilder output, IReadOnlyList<string> pieces, int start, int count, string color)
    {
        if (count == 0)
            return;

        output.Append(color);

        for (int index = start; index < start + count; index++)
            output.Append(pieces[index]);

        output.Append(Reset);
    }

    private static Queue<string> ChunkTokens(string text)
    {
        Queue<string> chunks = [];
        int position = 0;

        while (position < text.Length)
        {
            int start = position;

            while (position < text.Length && char.IsLetterOrDigit(text[position]))
                position++;

            while (position < text.Length && !char.IsLetterOrDigit(text[position]))
                position++;

            chunks.Enqueue(text[start..position]);
        }

        return chunks;
    }
}