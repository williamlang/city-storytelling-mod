using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace CityStoryMod.Storyteller
{
    // Status + body of a completed HTTP exchange. Callers decide what a
    // non-2xx means for their provider; HttpRetry only decides whether to try
    // again.
    public struct HttpResult
    {
        public int StatusCode;
        public string Body;
        public bool IsSuccess => StatusCode >= 200 && StatusCode < 300;
    }

    // Retry-with-backoff for the hosted LLM providers. A storyteller run is
    // dozens of sequential requests, so without this a single 429 or 5xx
    // partway through throws away every hop before it.
    //
    // Retried: 408, 409, 429, any 5xx (includes Anthropic's 529 overloaded),
    // and connection-level failures. A server-sent `x-should-retry` header
    // overrides the status-based decision either way. Everything else (400,
    // 401, 404, ...) returns immediately — retrying a bad request or a bad key
    // only delays the error the player needs to see.
    //
    // Pure C# on purpose (no ILog) so the test project can link it; callers
    // pass a logging callback.
    public static class HttpRetry
    {
        public const int DefaultMaxRetries = 4;

        static readonly TimeSpan BaseDelay = TimeSpan.FromSeconds(1);
        static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);
        // Ceiling on a server-requested wait. Longer than this and the player
        // is better served by a visible failure than a run that looks hung.
        static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(60);

        static readonly Random _jitter = new Random();

        // buildRequest is a factory because an HttpRequestMessage can't be sent
        // twice. `delay` is injectable so tests don't sleep.
        public static async Task<HttpResult> SendAsync(
            HttpClient http,
            Func<HttpRequestMessage> buildRequest,
            CancellationToken ct,
            Action<string> onRetry = null,
            int maxRetries = DefaultMaxRetries,
            Func<TimeSpan, CancellationToken, Task> delay = null)
        {
            if (delay == null) delay = Task.Delay;

            for (int attempt = 0; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();

                TimeSpan wait;
                string why;
                try
                {
                    using (HttpRequestMessage req = buildRequest())
                    using (HttpResponseMessage resp = await http.SendAsync(req, ct).ConfigureAwait(false))
                    {
                        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        int status = (int)resp.StatusCode;
                        if (attempt >= maxRetries || !ShouldRetry(status, resp))
                            return new HttpResult { StatusCode = status, Body = body };

                        wait = RetryAfter(resp) ?? Backoff(attempt);
                        why = $"HTTP {status}";
                    }
                }
                catch (HttpRequestException ex) when (attempt < maxRetries)
                {
                    wait = Backoff(attempt);
                    why = $"connection error ({ex.Message})";
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // HttpClient reports its own timeout as a cancellation.
                    // Left alone, the dispatcher would show this as "Cancelled",
                    // which sends the player looking for a button they didn't
                    // press.
                    throw new TimeoutException(
                        $"The request timed out after {http.Timeout.TotalMinutes:0.#} min without a response.");
                }

                onRetry?.Invoke(
                    $"{why}; retry {attempt + 1}/{maxRetries} in {wait.TotalSeconds:0.#}s");
                await delay(wait, ct).ConfigureAwait(false);
            }
        }

        public static bool IsRetryableStatus(int status)
            => status == 408 || status == 409 || status == 429 || status >= 500;

        static bool ShouldRetry(int status, HttpResponseMessage resp)
        {
            string hint = Header(resp, "x-should-retry");
            if (string.Equals(hint, "true", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(hint, "false", StringComparison.OrdinalIgnoreCase)) return false;
            return IsRetryableStatus(status);
        }

        // Server-requested wait, or null when the response doesn't carry a
        // usable one (absent, unparseable, non-positive, or longer than we're
        // willing to sit on).
        static TimeSpan? RetryAfter(HttpResponseMessage resp)
        {
            TimeSpan? requested = null;

            string ms = Header(resp, "retry-after-ms");
            if (ms != null && double.TryParse(ms, NumberStyles.Float, CultureInfo.InvariantCulture, out double msValue))
            {
                requested = TimeSpan.FromMilliseconds(msValue);
            }
            else if (resp.Headers.RetryAfter != null)
            {
                if (resp.Headers.RetryAfter.Delta.HasValue)
                    requested = resp.Headers.RetryAfter.Delta.Value;
                else if (resp.Headers.RetryAfter.Date.HasValue)
                    requested = resp.Headers.RetryAfter.Date.Value - DateTimeOffset.UtcNow;
            }

            if (!requested.HasValue) return null;
            if (requested.Value <= TimeSpan.Zero || requested.Value > MaxRetryAfter) return null;
            return requested;
        }

        // 1s, 2s, 4s, 8s ... capped, with up to 25% shaved off so several
        // clients that failed together don't all come back together.
        static TimeSpan Backoff(int attempt)
        {
            double seconds = Math.Min(
                MaxBackoff.TotalSeconds,
                BaseDelay.TotalSeconds * Math.Pow(2, attempt));
            double jitter;
            lock (_jitter) jitter = _jitter.NextDouble();
            return TimeSpan.FromSeconds(seconds * (1.0 - 0.25 * jitter));
        }

        static string Header(HttpResponseMessage resp, string name)
        {
            return resp.Headers.TryGetValues(name, out IEnumerable<string> values)
                ? values.FirstOrDefault()
                : null;
        }
    }
}
