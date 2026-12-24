using System;
using System.Text;

namespace CityStoryMod
{
    // Pure-C# string/text helpers shared by ExportSystem and reachable by the
    // test project. Anything in this file MUST stay free of Unity / Game.dll /
    // Colossal.* references so `CityStoryMod.Tests` can `<Compile Link>` it
    // without dragging the modding toolchain into the test build.
    public static class TextUtils
    {
        // Lowercases name, replaces runs of non-alphanumeric characters with a
        // single dash, trims trailing dashes. Returns null for null/whitespace
        // input or input that produces an empty result after stripping. Used for
        // per-city directory names and any other filesystem-safe identifier.
        public static string Slugify(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            var sb = new StringBuilder(name.Length);
            bool lastDash = true;
            foreach (char c in name)
            {
                if (char.IsLetterOrDigit(c))
                {
                    sb.Append(char.ToLowerInvariant(c));
                    lastDash = false;
                }
                else if (!lastDash)
                {
                    sb.Append('-');
                    lastDash = true;
                }
            }
            string result = sb.ToString().TrimEnd('-');
            return result.Length > 0 ? result : null;
        }

        // True if the markdown frontmatter block in `content` contains a
        // non-empty `ended_real_date:` key. Used by ExportSystem to decide
        // whether a session file is still open (no `ended_real_date:` → open)
        // before auto-creating a new session stub.
        public static bool FrontmatterHasEndedRealDate(string content)
        {
            string val = GetFrontmatterField(content, "ended_real_date");
            return !string.IsNullOrEmpty(val);
        }

        // Returns the value of `<key>:` from the leading YAML frontmatter
        // block of `content`, or null if the key is missing / empty / the
        // content has no frontmatter. The block is the text between a `---`
        // line that opens the file (blank lines before it are allowed) and the
        // next line that is exactly `---`, so a horizontal rule further down,
        // or a value that contains dashes, is never taken for a fence.
        //
        // Lightweight scan rather than a full YAML parser — only reads
        // `key: value` shapes (no nested objects, lists, or multi-line
        // strings). Sufficient for the kinds of frontmatter our template
        // and session files use. Surrounding quotes and trailing ` # comment`s
        // are dropped (see ScalarValue).
        public static string GetFrontmatterField(string content, string key)
        {
            if (content == null || string.IsNullOrEmpty(key)) return null;
            string[] lines = content.TrimStart('\uFEFF').Split('\n');

            int open = 0;
            while (open < lines.Length && string.IsNullOrWhiteSpace(lines[open])) open++;
            if (open >= lines.Length || !IsFence(lines[open])) return null;
            int close = open + 1;
            while (close < lines.Length && !IsFence(lines[close])) close++;
            if (close >= lines.Length) return null;

            // A top-level key wins over an indented one, which may belong to a
            // nested list; an indented key still counts when it is the only one.
            string prefix = key + ":";
            string indented = null;
            for (int i = open + 1; i < close; i++)
            {
                string trimmed = lines[i].TrimStart();
                if (!trimmed.StartsWith(prefix, StringComparison.Ordinal)) continue;
                string value = ScalarValue(trimmed.Substring(prefix.Length).Trim());
                if (trimmed.Length == lines[i].Length) return value.Length > 0 ? value : null;
                indented = indented ?? value;
            }
            return string.IsNullOrEmpty(indented) ? null : indented;
        }

        static bool IsFence(string line) =>
            string.Equals(line.TrimEnd(), "---", StringComparison.Ordinal);

        // Unwraps a one-line YAML scalar: `"open"` and `'open'` lose their
        // quotes, and a trailing ` # comment` is dropped. Stricter than YAML on
        // one point: `#` must also be followed by whitespace, because titles
        // like `Route #9 closes` are routinely written without quotes.
        static string ScalarValue(string raw)
        {
            if (raw.Length > 1 && (raw[0] == '"' || raw[0] == '\''))
            {
                char quote = raw[0];
                int end = raw.IndexOf(quote, 1);
                while (end > 0 && quote == '"' && raw[end - 1] == '\\')
                    end = raw.IndexOf(quote, end + 1);
                // Only when the quotes wrap the whole value: `"A" and "B"` stays.
                if (end > 0 && StripComment(raw.Substring(end + 1)).Length == 0)
                {
                    string inner = raw.Substring(1, end - 1);
                    return (quote == '"' ? inner.Replace("\\\"", "\"") : inner).Trim();
                }
            }
            return StripComment(raw);
        }

        static string StripComment(string raw)
        {
            for (int i = 0; i < raw.Length; i++)
            {
                if (raw[i] != '#') continue;
                bool opens = i == 0 || char.IsWhiteSpace(raw[i - 1]);
                bool closes = i == raw.Length - 1 || char.IsWhiteSpace(raw[i + 1]);
                if (opens && closes) return raw.Substring(0, i).TrimEnd();
            }
            return raw.TrimEnd();
        }
    }
}
