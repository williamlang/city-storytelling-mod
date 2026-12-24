using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Colossal.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CityStoryMod.Storyteller
{
    // Conversation implementation for OpenAI's Chat Completions API. Talks to
    // /v1/chat/completions with Bearer auth.
    //
    // Wire differences vs. Anthropic worth flagging:
    //   * System lives as a role=system message inside the messages array,
    //     not as a separate top-level field.
    //   * Tools are wrapped { type: "function", function: { ... } } and the
    //     JSON Schema sits under `function.parameters` (not `input_schema`).
    //   * The model returns tool calls in choices[0].message.tool_calls, and
    //     each tool call's `arguments` field is a JSON-encoded STRING (not a
    //     JObject). We JObject.Parse it back into structured input for the
    //     provider-agnostic ToolCall.
    //   * Tool results come back as N separate role=tool messages (one per
    //     result), unlike Anthropic's single user message with N blocks.
    //   * Caching is automatic on the server side — no cache_control markers.
    //     Hit info surfaces as usage.prompt_tokens_details.cached_tokens. To
    //     keep TokenUsage semantics consistent with Anthropic (InputTokens =
    //     fresh tokens, CacheReadTokens = served-from-cache), we subtract
    //     cached from prompt_tokens; CacheWriteTokens stays 0 since OpenAI
    //     doesn't surface a separate write count.
    public class OpenAiConversation : Conversation
    {
        const string Endpoint = "https://api.openai.com/v1/chat/completions";
        // No output cap is sent. Reasoning tokens count against one, and a
        // value above a model's own maximum is rejected, so each model's limit
        // applies. The timeout leaves room for a long non-streaming reply.
        static readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };

        readonly string _apiKey;
        readonly string _model;
        readonly ILog _log;

        readonly JArray _messages = new JArray();
        JArray _toolsArray;

        public OpenAiConversation(string apiKey, string model, ILog log)
        {
            _apiKey = apiKey;
            _model = model;
            _log = log;
        }

        public override async Task<AssistantTurn> SendInitial(
            string system,
            string userPrompt,
            IReadOnlyList<ToolSchema> tools,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(_apiKey))
                throw new Exception("API key is empty — paste a key into Options first.");
            if (string.IsNullOrWhiteSpace(_model))
                throw new Exception("Model id is empty — paste one into Options first.");

            _toolsArray = SerializeTools(tools);
            _messages.Add(new JObject { ["role"] = "system", ["content"] = system });
            _messages.Add(new JObject { ["role"] = "user", ["content"] = userPrompt });

            return await PostAndCapture(ct);
        }

        public override async Task<AssistantTurn> SendToolResults(
            IReadOnlyList<ToolResult> results,
            CancellationToken ct)
        {
            foreach (ToolResult r in results)
            {
                _messages.Add(new JObject {
                    ["role"] = "tool",
                    ["tool_call_id"] = r.ToolUseId,
                    ["content"] = r.Content,
                });
            }
            return await PostAndCapture(ct);
        }

        public override async Task<AssistantTurn> SendUserMessage(string userPrompt, CancellationToken ct)
        {
            _messages.Add(new JObject { ["role"] = "user", ["content"] = userPrompt });
            return await PostAndCapture(ct);
        }

        async Task<AssistantTurn> PostAndCapture(CancellationToken ct)
        {
            JObject response = await Post(ct);
            JObject choice = (JObject)((JArray)response["choices"])[0];

            // Echo the full assistant message back into our history so subsequent
            // requests carry the tool_calls intact (OpenAI requires this).
            _messages.Add(choice["message"].DeepClone());

            ParsedResponse parsed = OpenAiResponse.Parse(response, msg => _log.Warn(msg));
            return BuildTurn(parsed.Text, parsed.Calls, parsed.AwaitsTools, parsed.Usage, parsed.Stop);
        }

        async Task<JObject> Post(CancellationToken ct)
        {
            JObject body = new JObject
            {
                ["model"] = _model,
                ["messages"] = _messages,
                ["tools"] = _toolsArray,
            };

            string json = body.ToString(Formatting.None);
            HttpResult result = await HttpRetry.SendAsync(
                _http,
                () =>
                {
                    HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, Endpoint)
                    {
                        Content = new StringContent(json, Encoding.UTF8, "application/json"),
                    };
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
                    return req;
                },
                ct,
                msg => _log.Warn($"OpenAI API: {msg}"));

            if (!result.IsSuccess)
                throw new Exception($"OpenAI API {result.StatusCode}: {result.Body}");
            return JObject.Parse(result.Body);
        }

        static JArray SerializeTools(IReadOnlyList<ToolSchema> tools)
        {
            JArray result = new JArray();
            foreach (ToolSchema t in tools)
            {
                result.Add(new JObject
                {
                    ["type"] = "function",
                    ["function"] = new JObject
                    {
                        ["name"] = t.Name,
                        ["description"] = t.Description,
                        ["parameters"] = t.InputSchema.DeepClone(),
                    },
                });
            }
            return result;
        }
    }
}
