using System.Text;
using System.Text.RegularExpressions;

namespace Phuoc_AI.Core.Rag
{
    /// <summary>
    /// Splits a Markdown file into chunks by heading. Each chunk starts with its heading path
    /// (e.g. "Career > Current job") so it still makes sense on its own after retrieval.
    /// Sections longer than MaxChars are split further on paragraph boundaries.
    /// </summary>
    public static partial class MarkdownChunker
    {
        // ~4 characters per token, so this is roughly 400 tokens.
        private const int MaxChars = 1600;

        [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
        private static partial Regex HtmlComment();

        [GeneratedRegex(@"^(#{1,6})\s+(.+?)\s*#*\s*$")]
        private static partial Regex Heading();

        [GeneratedRegex(@"\n\s*\n")]
        private static partial Regex BlankLine();

        /// <summary>Removes &lt;!-- --&gt; comments (template hints) from Markdown.</summary>
        public static string StripComments(string markdown) => HtmlComment().Replace(markdown, "");

        public static List<string> Chunk(string markdown)
        {
            // Template hints in the knowledge files are HTML comments; they must never be ingested.
            var text = HtmlComment().Replace(markdown.Replace("\r\n", "\n"), "");

            var chunks = new List<string>();
            var headings = new List<(int Level, string Title)>();
            var body = new StringBuilder();

            void Flush()
            {
                var content = body.ToString().Trim();
                body.Clear();
                if (content.Length == 0) return;

                var path = string.Join(" > ", headings.Select(h => h.Title));
                foreach (var part in SplitLong(content))
                {
                    chunks.Add(path.Length > 0 ? $"{path}\n{part}" : part);
                }
            }

            foreach (var line in text.Split('\n'))
            {
                var match = Heading().Match(line);
                if (!match.Success)
                {
                    body.AppendLine(line);
                    continue;
                }

                Flush();
                var level = match.Groups[1].Value.Length;
                headings.RemoveAll(h => h.Level >= level);
                headings.Add((level, match.Groups[2].Value));
            }

            Flush();
            return chunks;
        }

        private static IEnumerable<string> SplitLong(string content)
        {
            if (content.Length <= MaxChars)
            {
                yield return content;
                yield break;
            }

            var current = new StringBuilder();
            foreach (var paragraph in BlankLine().Split(content).Select(p => p.Trim()).Where(p => p.Length > 0))
            {
                if (current.Length > 0 && current.Length + paragraph.Length + 2 > MaxChars)
                {
                    yield return current.ToString();
                    current.Clear();
                }

                if (current.Length > 0) current.Append("\n\n");
                current.Append(paragraph);
            }

            if (current.Length > 0) yield return current.ToString();
        }
    }
}
