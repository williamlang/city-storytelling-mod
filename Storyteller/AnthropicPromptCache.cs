using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace CityStoryMod.Storyteller
{
    // The cache_control wire detail for the Anthropic system prompt, kept out
    // of AnthropicConversation so it has no logging dependency and the test
    // project can assert on the JSON.
    //
    // Why one hour: the system prompt is the city's CLAUDE.md (~94 KB) and
    // every run sends it, but runs are rarely less than five minutes apart —
    // /story-driven fires every ActiveEventsIntervalMinutes (default 10),
    // /events-resolve after each export (default every 5), and a player
    // typing in the chat panel pauses for as long as they like. On the
    // default 5-minute TTL each of those runs re-writes the whole prompt at
    // 1.25x input price. A 1-hour entry costs 2x to write once and is then
    // read at the cache-read rate (and its timer refreshed) by every run
    // that starts within the hour. The extra 0.75x on a cold write is repaid
    // by the first later run that would otherwise have missed.
    public static class AnthropicPromptCache
    {
        // The `system` array for a request: one text block carrying the cache
        // breakpoint. Tools render before system, so this one breakpoint
        // covers the tool list as well.
        //
        // The breakpoints AnthropicConversation floats over tool results stay
        // on the 5-minute default — hops within a run are seconds apart. That
        // mix is allowed because the longer TTL comes first in the prompt;
        // the reverse order is rejected by the API.
        public static JArray SystemBlocks(string system, bool oneHour = true)
        {
            JObject cacheControl = new JObject { ["type"] = "ephemeral" };
            if (oneHour) cacheControl["ttl"] = "1h";
            return new JArray {
                new JObject {
                    ["type"] = "text",
                    ["text"] = system,
                    ["cache_control"] = cacheControl,
                },
            };
        }

        // True when a 400 names the ttl field — a model or gateway that
        // doesn't take the 1-hour TTL. Matched as a whole word so an
        // unrelated message ("throttled") doesn't trip it.
        public static bool IsTtlRejection(int statusCode, string body)
        {
            if (statusCode != 400 || string.IsNullOrEmpty(body)) return false;
            return s_ttlWord.IsMatch(body);
        }

        static readonly Regex s_ttlWord = new Regex(
            "(?<![a-z])ttl(?![a-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // Strips the ttl from every system block, leaving the 5-minute
        // default. Returns false when there was nothing to strip, so a caller
        // retrying on IsTtlRejection can't loop.
        public static bool DropTtl(JArray systemBlocks)
        {
            if (systemBlocks == null) return false;
            bool dropped = false;
            foreach (JToken block in systemBlocks)
            {
                JObject cacheControl = block["cache_control"] as JObject;
                if (cacheControl != null && cacheControl.Remove("ttl")) dropped = true;
            }
            return dropped;
        }
    }
}
