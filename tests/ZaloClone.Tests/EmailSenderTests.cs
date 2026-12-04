using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using ZaloClone.Services;

namespace ZaloClone.Tests;

public class EmailSenderTests
{
    [Fact(DisplayName = "MAIL-01 Brevo API gửi đúng JSON payload, header api-key và ưu tiên SmtpUser thay cho địa chỉ placeholder")]
    public async Task BrevoApi_Configured_SendsExpectedRequestAndPrefersSmtpUserOverPlaceholder()
    {
        string? capturedMethod = null;
        string? capturedUri = null;
        string? capturedApiKey = null;
        string? capturedBody = null;

        using var handler = new StubHttpMessageHandler(async (req, ct) =>
        {
            capturedMethod = req.Method.Method;
            capturedUri = req.RequestUri?.ToString();
            capturedApiKey = req.Headers.TryGetValues("api-key", out var values) ? values.FirstOrDefault() : null;
            capturedBody = req.Content != null ? await req.Content.ReadAsStringAsync(ct) : null;

            return new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content = new StringContent("{\"messageId\":\"<test@brevo>\"}", Encoding.UTF8, "application/json")
            };
        });
        using var factory = new StubHttpClientFactory(handler);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["BREVO_API_KEY"] = "xkeysib-secret-test-key",
                ["Email:FromEmail"] = "no-reply@chetaschat.local",
                ["Email:SmtpUser"] = "real@gmail.com",
                ["Email:FromName"] = "ChetasChat"
            })
            .Build();

        var sender = new SmtpEmailSender(config, NullLogger<SmtpEmailSender>.Instance, factory);

        var sent = await sender.SendEmailAsync(
            "recipient@example.com",
            "[ChetasChat] OTP",
            "<p>123456</p>",
            containsSensitiveSecret: true);

        Assert.True(sent);
        Assert.Equal("POST", capturedMethod);
        Assert.Equal("https://api.brevo.com/v3/smtp/email", capturedUri);
        Assert.Equal("xkeysib-secret-test-key", capturedApiKey);
        Assert.NotNull(capturedBody);

        using var doc = JsonDocument.Parse(capturedBody);
        var root = doc.RootElement;
        Assert.Equal("real@gmail.com", root.GetProperty("sender").GetProperty("email").GetString());
        Assert.Equal("ChetasChat", root.GetProperty("sender").GetProperty("name").GetString());
        Assert.Equal("recipient@example.com", root.GetProperty("to")[0].GetProperty("email").GetString());
        Assert.Equal("[ChetasChat] OTP", root.GetProperty("subject").GetString());
        Assert.Equal("<p>123456</p>", root.GetProperty("htmlContent").GetString());
    }

    [Fact(DisplayName = "MAIL-02 Brevo API trả về lỗi HTTP thì ném InvalidOperationException và không làm lộ API key")]
    public async Task BrevoApi_HttpError_ThrowsWithoutLeakingApiKey()
    {
        const string secretKey = "xkeysib-super-secret-value";
        using var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("{\"code\":\"unauthorized\",\"message\":\"Key not found\"}", Encoding.UTF8, "application/json")
            }));
        using var factory = new StubHttpClientFactory(handler);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Email:BrevoApiKey"] = secretKey,
                ["BREVO_SENDER_EMAIL"] = "verified@example.com"
            })
            .Build();

        var sender = new SmtpEmailSender(config, NullLogger<SmtpEmailSender>.Instance, factory);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sender.SendEmailAsync("user@example.com", "Test", "<p>Hi</p>"));

        Assert.Contains("401", ex.Message);
        Assert.DoesNotContain(secretKey, ex.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "MAIL-03 Brevo API bị treo kết nối thì ngắt theo TimeoutSeconds và ném TimeoutException nhanh chóng")]
    public async Task BrevoApi_StalledEndpoint_ThrowsTimeoutExceptionPromptly()
    {
        using var handler = new StubHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return new HttpResponseMessage(HttpStatusCode.Created);
        });
        using var factory = new StubHttpClientFactory(handler);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["BREVO_API_KEY"] = "xkeysib-timeout-key",
                ["Email:TimeoutSeconds"] = "1"
            })
            .Build();

        var sender = new SmtpEmailSender(config, NullLogger<SmtpEmailSender>.Instance, factory);
        var sw = Stopwatch.StartNew();

        await Assert.ThrowsAsync<TimeoutException>(() =>
            sender.SendEmailAsync("user@example.com", "Test", "<p>Hi</p>"));

        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"Expected fast timeout < 5s, actual {sw.Elapsed.TotalSeconds:F2}s");
    }

    [Fact(DisplayName = "MAIL-04 Không cấu hình cả Brevo và SMTP thì fallback ghi log và trả về false")]
    public async Task NoBrevoAndNoSmtp_ReturnsFalseDevFallback()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>())
            .Build();

        var sender = new SmtpEmailSender(config, NullLogger<SmtpEmailSender>.Instance);

        var sent = await sender.SendEmailAsync("dev@example.com", "OTP", "<p>999999</p>", containsSensitiveSecret: true);

        Assert.False(sent);
    }

    [Fact(DisplayName = "MAIL-05 Email Webhook gửi đúng JSON payload và trả về true khi nhận {ok:true}")]
    public async Task Webhook_Configured_SendsExpectedJsonAndReturnsTrueOnOk()
    {
        string? capturedMethod = null;
        string? capturedUri = null;
        string? capturedBody = null;

        using var handler = new StubHttpMessageHandler(async (req, ct) =>
        {
            capturedMethod = req.Method.Method;
            capturedUri = req.RequestUri?.ToString();
            capturedBody = req.Content != null ? await req.Content.ReadAsStringAsync(ct) : null;

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"ok\":true}", Encoding.UTF8, "application/json")
            };
        });
        using var factory = new StubHttpClientFactory(handler);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["EMAIL_WEBHOOK_URL"] = "https://script.google.com/macros/s/test-deploy-id/exec",
                ["EMAIL_WEBHOOK_SECRET"] = "my-webhook-secret",
                ["Email:FromName"] = "ChetasChat"
            })
            .Build();

        var sender = new SmtpEmailSender(config, NullLogger<SmtpEmailSender>.Instance, factory);

        var sent = await sender.SendEmailAsync(
            "student@gmail.com",
            "[ChetasChat] OTP",
            "<p>654321</p>",
            containsSensitiveSecret: true);

        Assert.True(sent);
        Assert.Equal("POST", capturedMethod);
        Assert.Equal("https://script.google.com/macros/s/test-deploy-id/exec", capturedUri);
        Assert.NotNull(capturedBody);

        using var doc = JsonDocument.Parse(capturedBody);
        var root = doc.RootElement;
        Assert.Equal("my-webhook-secret", root.GetProperty("secret").GetString());
        Assert.Equal("student@gmail.com", root.GetProperty("to").GetString());
        Assert.Equal("[ChetasChat] OTP", root.GetProperty("subject").GetString());
        Assert.Equal("<p>654321</p>", root.GetProperty("htmlBody").GetString());
        Assert.Equal("ChetasChat", root.GetProperty("fromName").GetString());
    }

    [Theory(DisplayName = "MAIL-06 Email Webhook trả ok=false hoặc HTML đăng nhập Google thì ném InvalidOperationException và không lộ secret")]
    [InlineData("{\"ok\":false,\"error\":\"Unauthorized\"}", "application/json")]
    [InlineData("<html><body>Sign in - Google Accounts</body></html>", "text/html")]
    public async Task Webhook_OkFalseOrHtmlResponse_ThrowsWithoutLeakingSecret(string responseBody, string mediaType)
    {
        const string webhookSecret = "super-secret-webhook-token";
        using var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, mediaType)
            }));
        using var factory = new StubHttpClientFactory(handler);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["EMAIL_WEBHOOK_URL"] = "https://script.google.com/macros/s/test-deploy-id/exec",
                ["EMAIL_WEBHOOK_SECRET"] = webhookSecret
            })
            .Build();

        var sender = new SmtpEmailSender(config, NullLogger<SmtpEmailSender>.Instance, factory);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sender.SendEmailAsync("user@example.com", "OTP", "<p>123456</p>"));

        Assert.DoesNotContain(webhookSecret, ex.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "MAIL-07 Email Webhook bị treo thì ngắt theo TimeoutSeconds và ném TimeoutException nhanh chóng")]
    public async Task Webhook_StalledEndpoint_ThrowsTimeoutExceptionPromptly()
    {
        using var handler = new StubHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var factory = new StubHttpClientFactory(handler);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["EMAIL_WEBHOOK_URL"] = "https://script.google.com/macros/s/test-deploy-id/exec",
                ["Email:TimeoutSeconds"] = "1"
            })
            .Build();

        var sender = new SmtpEmailSender(config, NullLogger<SmtpEmailSender>.Instance, factory);
        var sw = Stopwatch.StartNew();

        await Assert.ThrowsAsync<TimeoutException>(() =>
            sender.SendEmailAsync("user@example.com", "OTP", "<p>123456</p>"));

        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"Expected fast timeout < 5s, actual {sw.Elapsed.TotalSeconds:F2}s");
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => handler(request, cancellationToken);
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory, IDisposable
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);

        public void Dispose()
        {
        }
    }
}
