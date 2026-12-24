using System;
using System.Net;
using System.Net.Http;
using CityStoryMod.Storyteller;
using FluentAssertions;
using Xunit;

namespace CityStoryMod.Tests
{
    public class RunErrorTests
    {
        static string Describe(string message) => RunError.Describe(new Exception(message));

        [Theory]
        [InlineData("Anthropic API 401: {\"type\":\"error\",\"error\":{\"type\":\"authentication_error\",\"message\":\"invalid x-api-key\"}}",
            "Anthropic API 401: invalid x-api-key. Check the API key in Options.")]
        [InlineData("Ollama API 404: {\"error\":\"model 'nope' not found\"}",
            "Ollama API 404: model 'nope' not found. Check the model name in Options.")]
        [InlineData("OpenAI API 429: {\"error\":{\"message\":\"Quota exceeded.\"}}",
            "OpenAI API 429: Quota exceeded. The provider's rate limit or quota is used up. Wait a while, or check your plan.")]
        [InlineData("Gemini API 503: <html>\n  busy\n</html>",
            "Gemini API 503: <html> busy </html>. The provider is having trouble. Try again later.")]
        [InlineData("Anthropic API 400: {\"error\":{\"message\":\"Your credit balance is too low\"}}",
            "Anthropic API 400: Your credit balance is too low.")]
        public void provider_errors_show_the_providers_reason_and_what_to_do(string message, string expected) =>
            Describe(message).Should().Be(expected);

        [Fact]
        public void messages_written_for_the_player_pass_through()
        {
            Describe("API key is empty — paste a key into Options first.")
                .Should().Be("API key is empty — paste a key into Options first.");
            RunError.Describe(new TimeoutException("The request timed out after 10 min without a response."))
                .Should().Be("The request timed out after 10 min without a response.");
        }

        [Fact]
        public void a_connection_error_names_its_root_cause()
        {
            var ex = new HttpRequestException("An error occurred while sending the request.",
                new WebException("The remote name could not be resolved: 'api.example.com'"));

            RunError.Describe(new AggregateException(ex)).Should()
                .StartWith("Could not reach the model provider.")
                .And.Contain("could not be resolved: 'api.example.com'");
        }

        [Fact]
        public void anything_else_is_called_unexpected_and_points_to_the_log()
        {
            Exception thrown = null;
            try { ((string)null).Trim(); }
            catch (Exception ex) { thrown = ex; }

            RunError.Describe(thrown).Should()
                .StartWith("The run stopped on an unexpected error: ")
                .And.EndWith("Details are in CityStoryMod.log.")
                .And.NotContain("   at ");
        }

        [Fact]
        public void long_text_is_cut_to_one_line()
        {
            string text = Describe("Anthropic API 400: " + new string('x', 5000) + "\nmore");
            text.Length.Should().BeLessThan(350);
            text.Should().NotContain("\n").And.EndWith("…");
        }
    }
}
