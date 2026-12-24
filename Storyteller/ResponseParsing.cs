using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json.Linq;

namespace CityStoryMod.Storyteller
{
    // What one hosted-provider response means, separated from the HTTP and
    // history handling in the Conversation subclasses so it can be unit-tested
    // with invented responses.
    public class ParsedResponse
    {
        public string Text = "";
        public List<ToolCall> Calls = new List<ToolCall>();
        public bool AwaitsTools;
        public TurnStop Stop;
        // The provider's own reason, set when Stop is Failed.
        public string StopDetail;
        public TokenUsage Usage;
    }

    public static class AnthropicResponse
    {
        public static ParsedResponse Parse(JObject response)
        {
            ParsedResponse parsed = new ParsedResponse();
            StringBuilder text = new StringBuilder();
            foreach (JToken block in response["content"] as JArray ?? new JArray())
            {
                string type = (string)block["type"];
                if (type == "text")
                {
                    text.Append((string)block["text"]);
                }
                else if (type == "tool_use")
                {
                    parsed.Calls.Add(new ToolCall
                    {
                        Id = (string)block["id"],
                        Name = (string)block["name"],
                        Input = (JObject)block["input"],
                    });
                }
            }
            parsed.Text = text.ToString();

            string stopReason = (string)response["stop_reason"];
            parsed.Stop =
                stopReason == "max_tokens" || stopReason == "model_context_window_exceeded" ? TurnStop.MaxTokens :
                stopReason == "refusal" ? TurnStop.Refusal :
                TurnStop.Normal;

            // Whatever the stop reason says, a tool_use block in the history
            // needs a tool_result: the API rejects the next request otherwise.
            parsed.AwaitsTools = parsed.Calls.Count > 0;
            parsed.Usage = ParseUsage(response["usage"] as JObject);
            return parsed;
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
    }

    public static class OpenAiResponse
    {
        public static ParsedResponse Parse(JObject response, Action<string> warn = null)
        {
            JObject choice = (JObject)((JArray)response["choices"])[0];
            JObject message = (JObject)choice["message"];
            ParsedResponse parsed = new ParsedResponse();
            parsed.Text = (string)message["content"] ?? "";

            if (message["tool_calls"] is JArray toolCalls)
            {
                foreach (JToken tc in toolCalls)
                {
                    JObject fn = (JObject)tc["function"];
                    string name = (string)fn["name"];
                    string argsJson = (string)fn["arguments"];
                    // arguments is a STRING containing JSON; parse back into a
                    // structured JObject for ToolExecutor to consume.
                    JObject input;
                    try
                    {
                        input = string.IsNullOrEmpty(argsJson) ? new JObject() : JObject.Parse(argsJson);
                    }
                    catch (Exception ex)
                    {
                        warn?.Invoke($"Failed to parse tool arguments for {name}: {ex.Message}. Raw: {argsJson}");
                        input = new JObject();
                    }
                    parsed.Calls.Add(new ToolCall { Id = (string)tc["id"], Name = name, Input = input });
                }
            }

            string finishReason = (string)choice["finish_reason"];
            string refusal = (string)message["refusal"];
            parsed.Stop =
                !string.IsNullOrEmpty(refusal) || finishReason == "content_filter" ? TurnStop.Refusal :
                finishReason == "length" ? TurnStop.MaxTokens :
                TurnStop.Normal;
            // A refusal comes with null content; show the model's explanation.
            if (parsed.Text.Length == 0 && !string.IsNullOrEmpty(refusal)) parsed.Text = refusal;

            // Every call in the history needs a role=tool reply, whatever the
            // finish reason says.
            parsed.AwaitsTools = parsed.Calls.Count > 0;
            parsed.Usage = ParseUsage(response["usage"] as JObject);
            return parsed;
        }

        static TokenUsage ParseUsage(JObject u)
        {
            if (u == null) return default;
            int prompt = u["prompt_tokens"]?.Value<int>() ?? 0;
            int cached = u["prompt_tokens_details"]?["cached_tokens"]?.Value<int>() ?? 0;
            return new TokenUsage
            {
                InputTokens = Math.Max(0, prompt - cached),
                CacheReadTokens = cached,
                CacheWriteTokens = 0, // OpenAI doesn't surface a separate write count
                OutputTokens = u["completion_tokens"]?.Value<int>() ?? 0,
            };
        }
    }

    public static class GeminiResponse
    {
        public static ParsedResponse Parse(JObject response)
        {
            ParsedResponse parsed = new ParsedResponse
            {
                Usage = ParseUsage(response["usageMetadata"] as JObject),
            };

            // A prompt-level block comes back with no candidates at all, and a
            // candidate can arrive with no content.
            JObject candidate = (response["candidates"] as JArray)?.First as JObject;
            JArray parts = candidate?["content"]?["parts"] as JArray;
            bool empty = parts == null || parts.Count == 0;

            if (candidate == null)
            {
                string blockReason = (string)response["promptFeedback"]?["blockReason"];
                parsed.Stop = string.IsNullOrEmpty(blockReason) ? TurnStop.Failed : TurnStop.Refusal;
                if (parsed.Stop == TurnStop.Failed) parsed.StopDetail = "no candidates";
                return parsed;
            }

            string finishReason = (string)candidate["finishReason"];
            parsed.Stop = ClassifyFinish(finishReason);
            // Finishing normally with nothing in the reply is no answer either.
            if (empty && parsed.Stop == TurnStop.Normal) parsed.Stop = TurnStop.Failed;
            if (parsed.Stop == TurnStop.Failed) parsed.StopDetail = finishReason ?? "no finish reason";
            if (empty) return parsed;

            StringBuilder text = new StringBuilder();
            int callIndex = 0;
            foreach (JToken part in parts)
            {
                if (part["text"] != null)
                {
                    text.Append((string)part["text"]);
                }
                else if (part["functionCall"] is JObject fc)
                {
                    // Gemini sends no call ids, so make one.
                    string name = (string)fc["name"];
                    JObject args = fc["args"] as JObject ?? new JObject();
                    parsed.Calls.Add(new ToolCall
                    {
                        Id = $"gemini-call-{callIndex}-{name}",
                        Name = name,
                        Input = (JObject)args.DeepClone(),
                    });
                    callIndex++;
                }
            }
            parsed.Text = text.ToString();
            // finishReason is STOP even when calls are present.
            parsed.AwaitsTools = parsed.Calls.Count > 0;
            return parsed;
        }

        static TurnStop ClassifyFinish(string finishReason)
        {
            switch (finishReason)
            {
                case null:
                case "STOP":
                    return TurnStop.Normal;
                case "MAX_TOKENS":
                    return TurnStop.MaxTokens;
                case "SAFETY":
                case "RECITATION":
                case "BLOCKLIST":
                case "PROHIBITED_CONTENT":
                case "SPII":
                    return TurnStop.Refusal;
                default:
                    // MALFORMED_FUNCTION_CALL, OTHER and the like: something
                    // went wrong, but nobody declined anything.
                    return TurnStop.Failed;
            }
        }

        static TokenUsage ParseUsage(JObject u)
        {
            if (u == null) return default;
            int prompt = u["promptTokenCount"]?.Value<int>() ?? 0;
            int cached = u["cachedContentTokenCount"]?.Value<int>() ?? 0;
            return new TokenUsage
            {
                InputTokens = Math.Max(0, prompt - cached),
                CacheReadTokens = cached,
                CacheWriteTokens = 0, // explicit context caching is a separate Gemini API; not used here
                // Thinking tokens are billed as output but counted apart from
                // the candidates.
                OutputTokens = (u["candidatesTokenCount"]?.Value<int>() ?? 0)
                    + (u["thoughtsTokenCount"]?.Value<int>() ?? 0),
            };
        }
    }
}
