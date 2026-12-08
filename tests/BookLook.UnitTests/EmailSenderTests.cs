using System.Net;
using System.Text;
using System.Text.Json;
using BookLook.Application.Options;
using BookLook.Infrastructure.Email;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BookLook.UnitTests;

public sealed class EmailSenderTests
{
    [Fact]
    public void EmailTemplateBuilder_BuildsEscapedHtmlAndSubdirectoryLinks()
    {
        var content = EmailTemplateBuilder.BuildPasswordReset(
            "Book Look",
            "https://globalaudience.ca/book-look/",
            "<script>alert(1)</script>",
            "tok_abc+123");

        Assert.Contains("https://globalaudience.ca/book-look/?reset=tok_abc%2B123", content.PlainText, StringComparison.Ordinal);
        Assert.Contains("https://globalaudience.ca/book-look/?reset=tok_abc%2B123", content.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", content.Html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", content.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResendEmailSender_PostsExpectedPayloadWithBearerAuthAndReplyTo()
    {
        string? capturedBody = null;
        string? capturedAuth = null;
        Uri? capturedUri = null;

        using var handler = new StubHttpMessageHandler(async req =>
        {
            capturedUri = req.RequestUri;
            capturedAuth = req.Headers.Authorization?.ToString();
            capturedBody = await req.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"id":"email_123"}""", Encoding.UTF8, "application/json")
            };
        });

        using var httpClient = new HttpClient(handler);
        var opts = Options.Create(new BookLookOptions
        {
            AppName = "Book Look",
            PublicBaseUrl = "https://globalaudience.ca/book-look",
            EmailFrom = "Book Look <noreply@mail.globalaudience.ca>",
            EmailReplyTo = "support@example.test",
            ResendApiKey = "re_test_secret_key",
            ResendApiBaseUrl = "https://api.resend.com"
        });

        var sender = new ResendEmailSender(httpClient, opts, NullLogger<ResendEmailSender>.Instance);
        await sender.SendFamilyInvitationAsync("partner@example.test", "Test Family", "Alex", "inv-token-99");

        Assert.Equal("https://api.resend.com/emails", capturedUri?.ToString());
        Assert.Equal("Bearer re_test_secret_key", capturedAuth);
        Assert.NotNull(capturedBody);

        using var doc = JsonDocument.Parse(capturedBody);
        var root = doc.RootElement;
        Assert.Equal("Book Look <noreply@mail.globalaudience.ca>", root.GetProperty("from").GetString());
        Assert.Equal("partner@example.test", root.GetProperty("to")[0].GetString());
        Assert.Equal("support@example.test", root.GetProperty("reply_to").GetString());
        Assert.Contains("https://globalaudience.ca/book-look/?invite=inv-token-99", root.GetProperty("html").GetString(), StringComparison.Ordinal);
        Assert.Contains("https://globalaudience.ca/book-look/?invite=inv-token-99", root.GetProperty("text").GetString(), StringComparison.Ordinal);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request);
    }
}
