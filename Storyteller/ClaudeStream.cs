using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace CityStoryMod.Storyteller
{
    // Reads the JSONL events of `claude -p --output-format stream-json`, one
    // Feed per stdout line, and turns them into the same turns and tool results
    // the API providers produce. Fed by a single thread; read the properties once
    // the process has ended. Pure .NET, unit-tested.
    //
    // Recognized event types:
    //   "assistant" — model response (text + tool_use blocks)
    //   "user"      — when message.content has tool_result blocks
    //   "result"    — summary event with status and usage
    // Anything else (system/init, partial) only contributes its session id.
    public sealed class ClaudeStream
    {
        // Goes back onto a command line, so nothing but an id-shaped value passes.
        static readonly Regex s_SessionId = new Regex(@"\A[A-Za-z0-9][A-Za-z0-9_-]*\z", RegexOptions.CultureInvariant);

        readonly Action<AssistantTurn> _onTurn;
        readonly Action<IReadOnlyList<ToolResult>> _onToolResults;
        readonly Action<string> _info;
        readonly Action<string> _warn;
        readonly HashSet<string> _countedMessages = new HashSet<string>();
        TokenUsage _liveUsage;
        TokenUsage _resultUsage;
        string _resultText;

        public ClaudeStream(
            Action<AssistantTurn> onTurn, Action<IReadOnlyList<ToolResult>> onToolResults,
            Action<string> info, Action<string> warn)
        {
            _onTurn = onTurn;
            _onToolResults = onToolResults;
            _info = info;
            _warn = warn;
        }

        public string SessionId { get; private set; }

        // True once any assistant event arrived.
        public bool Answered { get; private set; }

        // Claude Code's category for a failed model request ("rate_limit", ...).
        public string ErrorKind { get; private set; }

        // is_error in the result event only reflects whether the *model*
        // returned an error; subtype reflects whether the run itself succeeded
        // ("success" vs an "error_*" variant).
        public string ResultSubtype { get; private set; }
        public string ResultErrors { get; private set; }

        // Why the run failed, as far as stdout tells, or null. A missing sign-in
        // or a used-up plan is reported there and not on stderr.
        public string FailureReason => ResultErrors ?? _resultText ?? ErrorKind;

        // The run's total. The result event is the accurate source: assistant
        // events carry the usage known when the response began, so their output
        // count is a placeholder. The live sum only stands in for a run that
        // ended without a usable result.
        public TokenUsage Usage => IsEmpty(_resultUsage) ? _liveUsage : _resultUsage;

        public void Feed(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            try
            {
                JObject obj = JObject.Parse(line);
                string session = (string)obj["session_id"];
                if (session != null && s_SessionId.IsMatch(session)) SessionId = session;

                switch ((string)obj["type"])
                {
                    case "assistant": OnAssistant(obj); break;
                    case "user": OnUser(obj); break;
                    case "result": OnResult(obj); break;
                }
            }
            catch (Exception ex)
            {
                _warn($"failed to parse line ({ex.Message}): {(line.Length <= 200 ? line : line.Substring(0, 200) + "…")}");
            }
        }

        void OnAssistant(JObject obj)
        {
            Answered = true;
            ErrorKind = (string)obj["error"] ?? ErrorKind;
            JObject message = obj["message"] as JObject;
            if (message == null) return;

            var text = new StringBuilder();
            var calls = new List<ToolCall>();
            JArray content = message["content"] as JArray;
            if (content != null)
            {
                foreach (JToken block in content)
                {
                    string btype = (string)block["type"];
                    if (btype == "text")
                    {
                        text.Append((string)block["text"]);
                    }
                    else if (btype == "tool_use")
                    {
                        calls.Add(new ToolCall
                        {
                            Id = (string)block["id"],
                            Name = (string)block["name"],
                            Input = block["input"] as JObject ?? new JObject(),
                        });
                    }
                }
            }

            TokenUsage usage = NewUsage(obj, message);
            _liveUsage += usage;
            if (calls.Count > 0) LogToolCalls(calls);
            _onTurn(new AssistantTurn
            {
                TextContent = text.ToString(),
                ToolCalls = calls,
                RequiresToolResponse = calls.Count > 0,
                Usage = usage,
            });
        }

        // The usage this event adds to the run. One model response arrives as one
        // event per content block, each repeating the whole message's usage, so
        // only the first event of a message counts. Subagent messages don't: the
        // result's usage leaves them out, and the live figure has to lead up to it.
        TokenUsage NewUsage(JObject obj, JObject message)
        {
            if (!string.IsNullOrEmpty((string)obj["parent_tool_use_id"])) return default;
            string id = (string)message["id"];
            if (id != null && !_countedMessages.Add(id)) return default;
            return ParseUsage(message["usage"] as JObject);
        }

        void OnUser(JObject obj)
        {
            JArray content = (obj["message"] as JObject)?["content"] as JArray;
            if (content == null) return;

            var results = new List<ToolResult>();
            foreach (JToken block in content)
            {
                if ((string)block["type"] != "tool_result") continue;
                results.Add(new ToolResult
                {
                    ToolUseId = (string)block["tool_use_id"],
                    Content = StringifyToolResultContent(block["content"]),
                    IsError = (bool?)block["is_error"] ?? false,
                });
            }
            if (results.Count > 0) _onToolResults(results);
        }

        void OnResult(JObject obj)
        {
            ResultSubtype = (string)obj["subtype"];
            JArray errs = obj["errors"] as JArray;
            if (errs != null && errs.Count > 0) ResultErrors = string.Join("; ", errs);
            string text = (obj["result"] as JValue)?.Value as string;
            _resultText = string.IsNullOrWhiteSpace(text) ? null : text;
            // Background work that finishes late starts another turn with a
            // result of its own, and each result covers only its own turn.
            _resultUsage += ParseUsage(obj["usage"] as JObject);
        }

        // tool_result block.content can be a plain string OR an array of
        // {type:"text",text:"..."} parts. Normalize to a single string.
        static string StringifyToolResultContent(JToken contentToken)
        {
            if (contentToken == null) return "";
            if (contentToken.Type == JTokenType.String) return (string)contentToken;
            if (contentToken is JArray arr)
            {
                var sb = new StringBuilder();
                foreach (JToken t in arr)
                {
                    if ((string)t["type"] == "text") sb.Append((string)t["text"]);
                }
                return sb.ToString();
            }
            return contentToken.ToString();
        }

        // name(field=value) per tool call, one log line per assistant turn.
        // Same shape as AgentLoop.LogToolCalls so log greps catch both paths.
        void LogToolCalls(List<ToolCall> calls)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < calls.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(calls[i].Name);
                string preview = PreviewInput(calls[i].Input);
                if (preview != null) sb.Append('(').Append(preview).Append(')');
            }
            _info($"CLI tools: {sb}");
        }

        static string PreviewInput(JObject input)
        {
            if (input == null) return null;
            foreach (var prop in input.Properties())
            {
                if (prop.Value.Type == JTokenType.String
                    || prop.Value.Type == JTokenType.Integer
                    || prop.Value.Type == JTokenType.Float
                    || prop.Value.Type == JTokenType.Boolean)
                {
                    string val = prop.Value.ToString();
                    if (val.Length > 60) val = val.Substring(0, 57) + "…";
                    return $"{prop.Name}={val}";
                }
            }
            return null;
        }

        static TokenUsage ParseUsage(JObject u)
        {
            if (u == null) return default;
            return new TokenUsage
            {
                InputTokens = u["input_tokens"]?.Value<int>() ?? 0,
                CacheReadTokens = u["cache_read_input_tokens"]?.Value<int>() ?? 0,
                CacheWriteTokens = u["cache_creation_input_tokens"]?.Value<int>() ?? 0,
                OutputTokens = u["output_tokens"]?.Value<int>() ?? 0,
            };
        }

        static bool IsEmpty(TokenUsage u) =>
            u.InputTokens == 0 && u.OutputTokens == 0 && u.CacheReadTokens == 0 && u.CacheWriteTokens == 0;
    }
}
