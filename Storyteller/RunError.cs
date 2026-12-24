using System;
using System.Net.Http;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CityStoryMod.Storyteller
{
    // Turns the exception that ended a run into the one line the panel shows.
    // The full exception goes to the log; this says what went wrong and, where
    // there is something to do about it, what to do. Pure .NET, unit-tested.
    public static class RunError
    {
        const int MaxDetail = 300;

        // The form every API provider throws for a non-2xx response.
        static readonly Regex s_ApiError = new Regex(
            @"^(?<name>\w+) API (?<status>\d{3}): (?<body>.*)$",
            RegexOptions.Singleline | RegexOptions.CultureInvariant);

        public static string Describe(Exception ex)
        {
            while (ex is AggregateException && ex.InnerException != null) ex = ex.InnerException;

            // Its own message is only "An error occurred while sending the
            // request"; the reason (DNS, TLS, refused) is at the bottom.
            if (ex is HttpRequestException)
                return $"Could not reach the model provider. Check your internet connection and try again. ({OneLine(ex.GetBaseException().Message)})";

            Match api = s_ApiError.Match(ex.Message ?? "");
            if (api.Success)
            {
                int status = int.Parse(api.Groups["status"].Value);
                string line = $"{api.Groups["name"].Value} API {status}: {OneLine(ApiMessage(api.Groups["body"].Value))}";
                string hint = Hint(status);
                return hint == null ? line : $"{line} {hint}";
            }

            // The mod throws plain exceptions, timeouts and its own types with
            // text written for the player. Anything else is a surprise whose
            // message alone won't mean much.
            if (ex.GetType() == typeof(Exception) || ex is TimeoutException
                || ex.GetType().Assembly == typeof(RunError).Assembly)
                return OneLine(ex.Message);

            return $"The run stopped on an unexpected error: {OneLine(ex.Message)} Details are in CityStoryMod.log.";
        }

        static string Hint(int status)
        {
            if (status == 401 || status == 403) return "Check the API key in Options.";
            if (status == 404) return "Check the model name in Options.";
            if (status == 429) return "The provider's rate limit or quota is used up. Wait a while, or check your plan.";
            if (status >= 500) return "The provider is having trouble. Try again later.";
            return null;
        }

        // Anthropic, OpenAI and Gemini send {"error":{"message":"..."}}, Ollama
        // {"error":"..."}. Anything else is shown as it came.
        static string ApiMessage(string body)
        {
            try
            {
                JToken error = (JToken.Parse(body) as JObject)?["error"];
                JToken message = error is JObject ? error["message"] : error;
                if (message != null && message.Type == JTokenType.String) return (string)message;
            }
            catch (JsonException) { }
            return body;
        }

        static string OneLine(string text)
        {
            string line = Regex.Replace(text ?? "", @"\s+", " ").Trim();
            if (line.Length > MaxDetail) return line.Substring(0, MaxDetail) + "…";
            return line.Length == 0 || ".!?)".IndexOf(line[line.Length - 1]) >= 0 ? line : line + ".";
        }
    }
}
