using System;
using Newtonsoft.Json.Linq;

namespace Sonsuzdongu.AIAgent
{
    /// <summary>
    /// The API checks an image's bytes against its media_type and rejects the whole request on a mismatch, so
    /// the type always comes from the bytes, never from a file name or a server's content type.
    /// </summary>
    public static class ImageData
    {
        /// <summary>The media type the bytes really are, or null when it is not one the API reads.</summary>
        public static string Sniff(byte[] b)
        {
            if (b == null) return null;
            if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return "image/png";
            if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
            if (b.Length >= 4 && b[0] == (byte)'G' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'8') return "image/gif";
            if (b.Length >= 12 && b[0] == (byte)'R' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'F'
                && b[8] == (byte)'W' && b[9] == (byte)'E' && b[10] == (byte)'B' && b[11] == (byte)'P') return "image/webp";
            return null;
        }

        public static string Sniff(string base64)
        {
            if (string.IsNullOrEmpty(base64) || base64.Length < 24) return null;
            try { return Sniff(Convert.FromBase64String(base64.Substring(0, 24))); }
            catch (FormatException) { return null; }
        }

        /// <summary>
        /// Fixes the media_type of every base64 image in the history (user messages and tool results) and replaces
        /// images the API cannot read with a short note. Returns how many blocks changed, so an older chat with a
        /// mislabelled image works again.
        /// </summary>
        public static int Repair(System.Collections.Generic.IEnumerable<JToken> messages)
        {
            int changed = 0;
            if (messages == null) return 0;
            foreach (var message in messages)
                if (message is JObject m && m["content"] is JArray blocks) changed += RepairBlocks(blocks);
            return changed;
        }

        static int RepairBlocks(JArray blocks)
        {
            int changed = 0;
            for (int i = 0; i < blocks.Count; i++)
            {
                if (!(blocks[i] is JObject block)) continue;
                var type = block.Value<string>("type");
                if (type == "tool_result" && block["content"] is JArray inner)
                {
                    changed += RepairBlocks(inner);
                    continue;
                }
                if (type != "image" || !(block["source"] is JObject source) || source.Value<string>("type") != "base64") continue;
                var real = Sniff(source.Value<string>("data"));
                if (real == null)
                {
                    blocks[i] = new JObject { ["type"] = "text", ["text"] = "[an image in a format the model cannot read was removed]" };
                    changed++;
                }
                else if (source.Value<string>("media_type") != real)
                {
                    source["media_type"] = real;
                    changed++;
                }
            }
            return changed;
        }
    }
}
