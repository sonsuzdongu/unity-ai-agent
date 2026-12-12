using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Sonsuzdongu.AIAgent.UI
{
    /// <summary>Turns the bits of Markdown models use most (headings, bullets, bold, code) into UI Toolkit rich text.</summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public static class MarkdownLite
    {
        static readonly Regex Heading = new Regex(@"^\s{0,3}#{1,6}\s+(.*)$");
        static readonly Regex Bullet = new Regex(@"^(\s*)[-*+]\s+(.*)$");
        static readonly Regex Bold = new Regex(@"\*\*(.+?)\*\*");
        static readonly Regex InlineCode = new Regex(@"`([^`]+)`");

        /// <summary>Splits text into prose and ``` code blocks, so code can be drawn in its own box.</summary>
        public static List<(bool code, string text)> Segments(string markdown)
        {
            var result = new List<(bool, string)>();
            if (string.IsNullOrEmpty(markdown)) return result;
            var current = new StringBuilder();
            bool inCode = false;
            foreach (var line in markdown.Replace("\r\n", "\n").Split('\n'))
            {
                if (line.TrimStart().StartsWith("```"))
                {
                    var text = current.ToString().Trim('\n');
                    if (text.Trim().Length > 0) result.Add((inCode, text));
                    current.Clear();
                    inCode = !inCode;
                    continue;
                }
                current.Append(line).Append('\n');
            }
            var rest = current.ToString().Trim('\n');
            if (rest.Trim().Length > 0) result.Add((inCode, rest));
            return result;
        }

        public static string ToRichText(string markdown, string codeColor)
        {
            if (string.IsNullOrEmpty(markdown)) return "";
            var sb = new StringBuilder();
            bool inCode = false;
            var lines = markdown.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.TrimStart().StartsWith("```"))
                {
                    inCode = !inCode;
                    continue;
                }
                if (inCode)
                {
                    sb.Append("<color=").Append(codeColor).Append('>').Append(Escape(line)).Append("</color>");
                }
                else
                {
                    var heading = Heading.Match(line);
                    var bullet = Bullet.Match(line);
                    if (heading.Success) sb.Append("<b>").Append(Inline(heading.Groups[1].Value, codeColor)).Append("</b>");
                    else if (bullet.Success) sb.Append(bullet.Groups[1].Value).Append("•  ").Append(Inline(bullet.Groups[2].Value, codeColor));
                    else sb.Append(Inline(line, codeColor));
                }
                if (i < lines.Length - 1) sb.Append('\n');
            }
            return sb.ToString();
        }

        static string Inline(string text, string codeColor)
        {
            text = Escape(text);
            text = InlineCode.Replace(text, m => $"<color={codeColor}>{m.Groups[1].Value}</color>");
            text = Bold.Replace(text, m => $"<b>{m.Groups[1].Value}</b>");
            return text;
        }

        /// <summary>A zero-width space after '&lt;' keeps text like List&lt;int&gt; from being read as a tag.</summary>
        public static string Escape(string text) => string.IsNullOrEmpty(text) ? "" : text.Replace("<", "<​");
    }
}
