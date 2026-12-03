using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CityStoryMod.Storyteller;
using FluentAssertions;
using Xunit;

namespace CityStoryMod.Tests
{
    // HttpRetry decides whether a failed LLM request is worth another try. A
    // scripted handler stands in for the network and the delay is captured
    // rather than slept, so these run instantly.
    public class HttpRetryTests
    {
        // ---- helpers ----

        class ScriptedHandler : HttpMessageHandler
        {
            readonly Queue<Func<HttpResponseMessage>> _script = new Queue<Func<HttpResponseMessage>>();
            public int Calls;

            public ScriptedHandler Then(HttpStatusCode status, string body = "", Action<HttpResponseMessage> tweak = null)
            {
                _script.Enqueue(() =>
                {
                    var resp = new HttpResponseMessage(status) { Content = new StringContent(body) };
                    tweak?.Invoke(resp);
                    return resp;
                });
                return this;
            }

            public ScriptedHandler ThenThrow(Exception ex)
            {
                _script.Enqueue(() => throw ex);
                return this;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                Calls++;
                return Task.FromResult(_script.Dequeue()());
            }
        }

        readonly List<TimeSpan> _delays = new List<TimeSpan>();
        readonly List<string> _retryLog = new List<string>();

        Task<HttpResult> Send(ScriptedHandler handler, int maxRetries = HttpRetry.DefaultMaxRetries, CancellationToken ct = default)
        {
            var http = new HttpClient(handler);
            return HttpRetry.SendAsync(
                http,
                () => new HttpRequestMessage(HttpMethod.Post, "http://localhost/test"),
                ct,
                msg => _retryLog.Add(msg),
                maxRetries,
                (wait, _) => { _delays.Add(wait); return Task.CompletedTask; });
        }

        // ---- tests ----

        [Fact]
        public async Task returns_a_success_without_retrying()
        {
            var handler = new ScriptedHandler().Then(HttpStatusCode.OK, "{\"ok\":true}");

            HttpResult result = await Send(handler);

            result.IsSuccess.Should().BeTrue();
            result.Body.Should().Be("{\"ok\":true}");
            handler.Calls.Should().Be(1);
            _delays.Should().BeEmpty();
        }

        [Theory]
        [InlineData(408)]
        [InlineData(409)]
        [InlineData(429)]
        [InlineData(500)]
        [InlineData(503)]
        [InlineData(529)]
        public async Task retries_transient_statuses_then_succeeds(int status)
        {
            var handler = new ScriptedHandler()
                .Then((HttpStatusCode)status, "busy")
                .Then(HttpStatusCode.OK, "done");

            HttpResult result = await Send(handler);

            result.IsSuccess.Should().BeTrue();
            result.Body.Should().Be("done");
            handler.Calls.Should().Be(2);
            _retryLog.Should().ContainSingle().Which.Should().Contain($"HTTP {status}");
        }

        [Theory]
        [InlineData(400)]
        [InlineData(401)]
        [InlineData(403)]
        [InlineData(404)]
        public async Task does_not_retry_client_errors(int status)
        {
            var handler = new ScriptedHandler().Then((HttpStatusCode)status, "nope");

            HttpResult result = await Send(handler);

            result.StatusCode.Should().Be(status);
            result.Body.Should().Be("nope");
            handler.Calls.Should().Be(1);
        }

        [Fact]
        public async Task gives_up_after_max_retries_and_returns_the_last_response()
        {
            var handler = new ScriptedHandler()
                .Then((HttpStatusCode)529, "1")
                .Then((HttpStatusCode)529, "2")
                .Then((HttpStatusCode)529, "3");

            HttpResult result = await Send(handler, maxRetries: 2);

            result.StatusCode.Should().Be(529);
            result.Body.Should().Be("3");
            handler.Calls.Should().Be(3);
            _delays.Should().HaveCount(2);
        }

        [Fact]
        public async Task backoff_grows_between_attempts_and_stays_within_its_jitter_band()
        {
            var handler = new ScriptedHandler()
                .Then(HttpStatusCode.InternalServerError)
                .Then(HttpStatusCode.InternalServerError)
                .Then(HttpStatusCode.InternalServerError)
                .Then(HttpStatusCode.OK);

            await Send(handler);

            // Nominal 1s, 2s, 4s, each reduced by at most 25%.
            _delays.Should().HaveCount(3);
            _delays[0].TotalSeconds.Should().BeInRange(0.75, 1.0);
            _delays[1].TotalSeconds.Should().BeInRange(1.5, 2.0);
            _delays[2].TotalSeconds.Should().BeInRange(3.0, 4.0);
        }

        [Fact]
        public async Task honors_retry_after_seconds()
        {
            var handler = new ScriptedHandler()
                .Then((HttpStatusCode)429, "", r => r.Headers.TryAddWithoutValidation("retry-after", "7"))
                .Then(HttpStatusCode.OK);

            await Send(handler);

            _delays.Should().Equal(TimeSpan.FromSeconds(7));
        }

        [Fact]
        public async Task prefers_retry_after_ms_over_retry_after()
        {
            var handler = new ScriptedHandler()
                .Then((HttpStatusCode)429, "", r =>
                {
                    r.Headers.TryAddWithoutValidation("retry-after", "7");
                    r.Headers.TryAddWithoutValidation("retry-after-ms", "1500");
                })
                .Then(HttpStatusCode.OK);

            await Send(handler);

            _delays.Should().Equal(TimeSpan.FromMilliseconds(1500));
        }

        [Fact]
        public async Task ignores_an_unreasonably_long_retry_after_and_backs_off_instead()
        {
            var handler = new ScriptedHandler()
                .Then((HttpStatusCode)429, "", r => r.Headers.TryAddWithoutValidation("retry-after", "3600"))
                .Then(HttpStatusCode.OK);

            await Send(handler);

            _delays.Should().ContainSingle().Which.TotalSeconds.Should().BeInRange(0.75, 1.0);
        }

        [Fact]
        public async Task x_should_retry_false_stops_a_normally_retryable_status()
        {
            var handler = new ScriptedHandler()
                .Then((HttpStatusCode)429, "quota exhausted", r => r.Headers.TryAddWithoutValidation("x-should-retry", "false"));

            HttpResult result = await Send(handler);

            result.StatusCode.Should().Be(429);
            handler.Calls.Should().Be(1);
        }

        [Fact]
        public async Task x_should_retry_true_retries_a_normally_final_status()
        {
            var handler = new ScriptedHandler()
                .Then(HttpStatusCode.BadRequest, "", r => r.Headers.TryAddWithoutValidation("x-should-retry", "true"))
                .Then(HttpStatusCode.OK);

            HttpResult result = await Send(handler);

            result.IsSuccess.Should().BeTrue();
            handler.Calls.Should().Be(2);
        }

        [Fact]
        public async Task retries_connection_errors()
        {
            var handler = new ScriptedHandler()
                .ThenThrow(new HttpRequestException("connection reset"))
                .Then(HttpStatusCode.OK, "done");

            HttpResult result = await Send(handler);

            result.Body.Should().Be("done");
            _retryLog.Should().ContainSingle().Which.Should().Contain("connection reset");
        }

        [Fact]
        public async Task rethrows_a_connection_error_once_retries_are_spent()
        {
            var handler = new ScriptedHandler()
                .ThenThrow(new HttpRequestException("down"))
                .ThenThrow(new HttpRequestException("still down"));

            Func<Task> act = () => Send(handler, maxRetries: 1);

            (await act.Should().ThrowAsync<HttpRequestException>()).WithMessage("still down");
            handler.Calls.Should().Be(2);
        }

        [Fact]
        public async Task reports_an_http_timeout_as_a_timeout_not_a_cancellation()
        {
            // HttpClient surfaces its own timeout as TaskCanceledException
            // while the caller's token is still live.
            var handler = new ScriptedHandler().ThenThrow(new TaskCanceledException());

            Func<Task> act = () => Send(handler);

            await act.Should().ThrowAsync<TimeoutException>();
            handler.Calls.Should().Be(1);
        }

        [Fact]
        public async Task a_cancelled_token_stops_before_sending()
        {
            var handler = new ScriptedHandler().Then(HttpStatusCode.OK);
            var cts = new CancellationTokenSource();
            cts.Cancel();

            Func<Task> act = () => Send(handler, ct: cts.Token);

            await act.Should().ThrowAsync<OperationCanceledException>();
            handler.Calls.Should().Be(0);
        }

        [Fact]
        public async Task builds_a_new_request_for_every_attempt()
        {
            var handler = new ScriptedHandler()
                .Then(HttpStatusCode.InternalServerError)
                .Then(HttpStatusCode.OK);
            int built = 0;

            await HttpRetry.SendAsync(
                new HttpClient(handler),
                () => { built++; return new HttpRequestMessage(HttpMethod.Post, "http://localhost/test"); },
                CancellationToken.None,
                delay: (_, __) => Task.CompletedTask);

            built.Should().Be(2);
        }
    }
}
