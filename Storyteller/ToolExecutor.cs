using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace CityStoryMod.Storyteller
{
    // Executes the file/dir tools the agent calls. All paths are resolved against
    // the city dir; absolute paths, .. traversal, Windows path tricks and any
    // resolved path that escapes the city root are rejected. State is per-run —
    // instantiate one per AgentLoop invocation.
    public class ToolExecutor
    {
        readonly string _cityDirFull;

        public int FilesWritten { get; private set; }

        // Quickstart founding result, stashed by a wizard_done tool call and
        // drained by PromptUISystem on the next OnUpdate into the wizardDone
        // value binding. Static because the executor is per-run and the UI
        // system holds no reference to it — this carries the payload across the
        // run boundary the same way _pendingMessages carries chat turns. The
        // dispatcher gates runs to one at a time, so a single slot is enough.
        static string _pendingWizardDone;

        // Pops the pending wizard_done payload (or null if none). Thread-safe:
        // the tool fires on the run's worker thread, the drain runs on the main
        // thread in OnUpdate.
        public static string TakePendingWizardDone()
            => System.Threading.Interlocked.Exchange(ref _pendingWizardDone, null);

        public ToolExecutor(string cityDir)
        {
            _cityDirFull = Path.GetFullPath(cityDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        // Returns the tool's textual result. Throws on bad input — the AgentLoop
        // catches and surfaces those as tool_result with is_error=true so the
        // model can recover instead of the whole run failing.
        public string Execute(string toolName, JObject input)
        {
            switch (toolName)
            {
                case "read_file":
                {
                    string p = ResolveSafePath((string)input["path"]);
                    if (!File.Exists(p)) return $"File not found: {(string)input["path"]}";
                    return File.ReadAllText(p);
                }
                case "write_file":
                {
                    string p = ResolveSafePath((string)input["path"]);
                    string content = RequireString(input, "content");
                    Directory.CreateDirectory(Path.GetDirectoryName(p));
                    File.WriteAllText(p, content);
                    FilesWritten++;
                    return $"Wrote {(string)input["path"]}";
                }
                case "append_file":
                {
                    string p = ResolveSafePath((string)input["path"]);
                    string content = RequireString(input, "content");
                    Directory.CreateDirectory(Path.GetDirectoryName(p));
                    File.AppendAllText(p, content);
                    FilesWritten++;
                    return $"Appended {content.Length} characters to {(string)input["path"]}";
                }
                case "edit_file":
                {
                    string rel = (string)input["path"];
                    string p = ResolveSafePath(rel);
                    string oldText = RequireString(input, "old_string");
                    string newText = RequireString(input, "new_string");
                    if (oldText.Length == 0) throw new Exception("old_string is empty.");
                    if (oldText == newText) throw new Exception("old_string and new_string are identical; nothing to change.");
                    if (!File.Exists(p)) throw new Exception($"File not found: {rel}");

                    string text = File.ReadAllText(p);
                    // The model sees and writes "\n"; scaffolded template files
                    // on Windows can carry "\r\n". Match in the file's own
                    // convention so a multi-line old_string still lands.
                    if (text.Contains("\r\n") && !oldText.Contains("\r"))
                    {
                        oldText = oldText.Replace("\n", "\r\n");
                        newText = newText.Replace("\r\n", "\n").Replace("\n", "\r\n");
                    }

                    int first = text.IndexOf(oldText, StringComparison.Ordinal);
                    if (first < 0)
                        throw new Exception($"old_string was not found in {rel}. Read the file and copy the text exactly, including whitespace.");
                    if (text.IndexOf(oldText, first + oldText.Length, StringComparison.Ordinal) >= 0)
                        throw new Exception($"old_string matches more than one place in {rel}. Include more surrounding text so it is unique.");

                    File.WriteAllText(p, text.Substring(0, first) + newText + text.Substring(first + oldText.Length));
                    FilesWritten++;
                    return $"Edited {rel}";
                }
                case "list_dir":
                {
                    string p = ResolveSafePath((string)input["path"]);
                    if (!Directory.Exists(p)) return $"Directory not found: {(string)input["path"]}";
                    StringBuilder sb = new StringBuilder();
                    foreach (string d in Directory.GetDirectories(p))
                        sb.Append("dir:  ").AppendLine(Path.GetFileName(d));
                    foreach (string f in Directory.GetFiles(p))
                        sb.Append("file: ").AppendLine(Path.GetFileName(f));
                    return sb.Length == 0 ? "(empty)" : sb.ToString();
                }
                case "glob":
                    return Glob(RequireString(input, "pattern"));
                case "wizard_done":
                {
                    string payload = QuickstartConfig.NormalizeWizardDone(input);
                    System.Threading.Interlocked.Exchange(ref _pendingWizardDone, payload);
                    return "Founding summary recorded; the player's result card will show it.";
                }
                default:
                    throw new Exception($"Unknown tool: {toolName}");
            }
        }

        // A missing string argument used to fall through as null — for
        // write_file that meant silently saving an empty file. Fail instead so
        // the model sees the mistake.
        static string RequireString(JObject input, string name)
        {
            JToken token = input?[name];
            if (token == null || token.Type != JTokenType.String)
                throw new Exception($"Missing required string argument '{name}'.");
            return (string)token;
        }

        // The pattern can't go through GetFullPath (wildcards are illegal
        // there), so its directory part is guarded like any path and only the
        // last segment is left to the file system to match.
        string Glob(string pattern)
        {
            if (IsUncOrDevice(pattern)) throw new Exception("Pattern must be relative to the city dir.");
            pattern = pattern.Replace('\\', '/').TrimStart('/');
            SearchOption opt = pattern.Contains("**") ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            pattern = pattern.Replace("**/", "").Replace("**", "*");

            int slash = pattern.LastIndexOf('/');
            string dir = slash < 0 ? "" : pattern.Substring(0, slash);
            string name = pattern.Substring(slash + 1);
            if (name.Length == 0)
                throw new Exception("Pattern must end in a file name or wildcard, e.g. 'canon/*.md'.");
            if (dir.IndexOfAny(new[] { '*', '?' }) >= 0)
                throw new Exception("Wildcards are only supported in the last part of a pattern, or as '**/'. E.g. 'sessions/**/*.md'.");
            if (name.IndexOf(':') >= 0 || HasIllegalChar(name, allowWildcards: true))
                throw new Exception("Pattern contains a character that isn't allowed in a file name.");
            CheckSegment(name);

            string root = dir.Length == 0 ? _cityDirFull : ResolveSafePath(dir);
            if (!Directory.Exists(root)) return "(no matches)";

            StringBuilder sb = new StringBuilder();
            foreach (string f in Directory.GetFiles(root, name, opt))
            {
                string rel = f.Substring(_cityDirFull.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                sb.AppendLine(rel.Replace(Path.DirectorySeparatorChar, '/'));
            }
            return sb.Length == 0 ? "(no matches)" : sb.ToString();
        }

        // This is the boundary that keeps the model inside the city dir. It
        // rejects anything Windows might read as another place than the text
        // says, then checks where the path resolved to.
        //
        // One leading '/' or '\' is tolerated: small local models like
        // llama3.1:8b tend to write paths POSIX-style as if the city dir were
        // root, e.g. "/sessions/foo.md" instead of "sessions/foo.md".
        string ResolveSafePath(string relative)
        {
            if (string.IsNullOrEmpty(relative)) throw new Exception("Path is empty.");
            if (IsUncOrDevice(relative)) throw new Exception("Path must be relative to the city dir.");
            relative = relative.TrimStart('/', '\\');
            if (string.IsNullOrEmpty(relative)) throw new Exception("Path is empty.");
            // ':' covers drive letters, drive-relative "C:foo" and NTFS
            // alternate data streams; no file name can contain it.
            if (relative.IndexOf(':') >= 0)
                throw new Exception("Path must be relative to the city dir and may not contain ':'.");
            if (HasIllegalChar(relative, allowWildcards: false))
                throw new Exception("Path contains a character that isn't allowed in a file name.");
            foreach (string segment in relative.Split('/', '\\'))
                CheckSegment(segment);

            string full = Path.GetFullPath(Path.Combine(_cityDirFull, relative));
            if (!IsInside(_cityDirFull, full)) throw new Exception("Path escapes the city dir.");
            return full;
        }

        // Compares whole path components, so a sibling such as "<city>-old"
        // doesn't count as inside "<city>".
        public static bool IsInside(string root, string full)
            => string.Equals(full, root, StringComparison.Ordinal)
                || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal);

        // Two leading separators: a UNC share, or a \\?\ or \\.\ device path.
        static bool IsUncOrDevice(string path)
            => path.Length > 1 && (path[0] == '/' || path[0] == '\\') && (path[1] == '/' || path[1] == '\\');

        static bool HasIllegalChar(string path, bool allowWildcards)
        {
            foreach (char c in path)
            {
                if (c < ' ' || c == '<' || c == '>' || c == '"' || c == '|') return true;
                if (!allowWildcards && (c == '*' || c == '?')) return true;
            }
            return false;
        }

        static void CheckSegment(string segment)
        {
            if (segment.Length == 0 || segment == ".") return;
            if (segment == "..") throw new Exception("Path may not contain '..' segments.");
            // Windows drops trailing dots and spaces, so ".. " or "..." can
            // name a different place than they appear to.
            char last = segment[segment.Length - 1];
            if (last == '.' || last == ' ')
                throw new Exception("Path segments may not end in a dot or a space.");
            // Device names stay devices with an extension on some Windows
            // versions; reading "CON.md" would hang the run.
            string stem = segment.Split('.')[0].TrimEnd(' ');
            if (DeviceName.IsMatch(stem))
                throw new Exception($"'{segment}' is a reserved Windows device name; use another name.");
        }

        static readonly Regex DeviceName = new Regex(
            @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(COM|LPT)[0-9\u00B9\u00B2\u00B3])$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
