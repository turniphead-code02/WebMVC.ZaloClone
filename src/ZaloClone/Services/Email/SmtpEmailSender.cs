#pragma warning disable IDE0130, IDE0290, CA1873
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace ZaloClone.Services;

/// <summary>
/// Phụ trách : Triển khai gửi Email qua Google Apps Script Webhook (ưu tiên số 1 trên cloud/Render),
/// Brevo Transactional Email HTTP API v3 (ưu tiên số 2), hoặc SMTP truyền thống (local / paid host),
/// kèm timeout cứng để tránh treo request. Khi chưa cấu hình kênh gửi nào (Development), ghi log fallback.
/// </summary>
public sealed class SmtpEmailSender : IEmailSender
{
    private const string DefaultFromEmail = "no-reply@chetaschat.local";
    private const string DefaultBrevoApiUrl = "https://api.brevo.com/v3/smtp/email";
    private const int DefaultTimeoutSeconds = 15;

    private readonly IConfiguration _configuration;
    private readonly ILogger<SmtpEmailSender> _logger;
    private readonly IHttpClientFactory? _httpClientFactory;

    public SmtpEmailSender(
        IConfiguration configuration,
        ILogger<SmtpEmailSender> logger,
        IHttpClientFactory? httpClientFactory = null)
    {
        _configuration = configuration;
        _logger = logger;
        _httpClientFactory = httpClientFactory;
    }

    public async Task<bool> SendEmailAsync(
        string toEmail,
        string subject,
        string htmlBody,
        bool containsSensitiveSecret = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(toEmail))
        {
            throw new ArgumentException("Địa chỉ email người nhận không được để trống.", nameof(toEmail));
        }

        var webhookUrl = FirstNonEmpty(
            _configuration["EMAIL_WEBHOOK_URL"],
            _configuration["EmailWebhookUrl"],
            _configuration["Email:WebhookUrl"]);
        var webhookSecret = FirstNonEmpty(
            _configuration["EMAIL_WEBHOOK_SECRET"],
            _configuration["EmailWebhookSecret"],
            _configuration["Email:WebhookSecret"]) ?? string.Empty;

        var brevoApiKey = FirstNonEmpty(
            _configuration["BREVO_API_KEY"],
            _configuration["BrevoApiKey"],
            _configuration["Email:BrevoApiKey"]);
        var brevoApiUrl = FirstNonEmpty(
            _configuration["Email:BrevoApiUrl"],
            DefaultBrevoApiUrl) ?? DefaultBrevoApiUrl;

        var timeoutRaw = FirstNonEmpty(
            _configuration["Email:TimeoutSeconds"],
            _configuration["EMAIL_TIMEOUT_SECONDS"]);
        var timeoutSeconds = int.TryParse(timeoutRaw, out var parsedTimeout)
            ? Math.Clamp(parsedTimeout, 1, 60)
            : DefaultTimeoutSeconds;

        var smtpHost = FirstNonEmpty(_configuration["SmtpHost"], _configuration["Email:SmtpHost"]);
        var smtpPortRaw = FirstNonEmpty(_configuration["SmtpPort"], _configuration["Email:SmtpPort"]);
        var smtpUser = FirstNonEmpty(_configuration["SmtpUser"], _configuration["Email:SmtpUser"]) ?? string.Empty;
        var smtpPassword = FirstNonEmpty(
            _configuration["SmtpPassword"],
            _configuration["Email:SmtpPassword"],
            _configuration["Email:SmtpPass"],
            _configuration["SmtpPass"]) ?? string.Empty;

        var configuredFromEmail = FirstNonEmpty(
            _configuration["BREVO_SENDER_EMAIL"],
            _configuration["Email:BrevoSenderEmail"],
            _configuration["EMAIL_FROM"],
            _configuration["Email:FromEmail"]);
        var fromEmail = !string.IsNullOrWhiteSpace(configuredFromEmail)
            && !string.Equals(configuredFromEmail, DefaultFromEmail, StringComparison.OrdinalIgnoreCase)
                ? configuredFromEmail
                : (!string.IsNullOrWhiteSpace(smtpUser) ? smtpUser : DefaultFromEmail);
        var fromName = FirstNonEmpty(_configuration["Email:FromName"], "ChetasChat") ?? "ChetasChat";
        var enableSsl = !bool.TryParse(_configuration["Email:EnableSsl"], out var ssl) || ssl;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        // Nhánh 1 (Ưu tiên cao nhất): Google Apps Script / HTTP Webhook (HTTPS cổng 443, miễn phí qua Gmail cá nhân)
        if (!string.IsNullOrWhiteSpace(webhookUrl))
        {
            return await SendViaWebhookAsync(
                webhookUrl,
                webhookSecret,
                fromName,
                toEmail,
                subject,
                htmlBody,
                timeoutSeconds,
                cancellationToken,
                timeoutCts.Token);
        }

        // Nhánh 2: Brevo HTTP API (cổng 443 HTTPS)
        if (!string.IsNullOrWhiteSpace(brevoApiKey))
        {
            return await SendViaBrevoAsync(
                brevoApiUrl,
                brevoApiKey,
                fromEmail,
                fromName,
                toEmail,
                subject,
                htmlBody,
                timeoutSeconds,
                cancellationToken,
                timeoutCts.Token);
        }

        // Nhánh 3: Khi chưa cấu hình Webhook, BrevoApiKey và SmtpHost (Development): ghi log thay vì throw exception
        if (string.IsNullOrWhiteSpace(smtpHost))
        {
            if (containsSensitiveSecret)
            {
                _logger.LogInformation(
                    "[Email Dev Fallback] Chưa cấu hình Email Webhook, BrevoApiKey hoặc SmtpHost. To: {ToEmail} | Subject: {Subject} | Body: [REDACTED - chứa thông tin nhạy cảm]",
                    toEmail,
                    subject);
            }
            else
            {
                _logger.LogInformation(
                    "[Email Dev Fallback] Chưa cấu hình Email Webhook, BrevoApiKey hoặc SmtpHost. To: {ToEmail} | Subject: {Subject} | Body: {Body}",
                    toEmail,
                    subject,
                    htmlBody);
            }

            return false;
        }

        // Nhánh 4: SMTP truyền thống (kèm timeout cứng)
        var smtpPort = int.TryParse(smtpPortRaw, out var parsedPort) && parsedPort > 0 ? parsedPort : 587;
        if (smtpPort == 465)
        {
            _logger.LogWarning(
                "SmtpPort đang cấu hình là 465; System.Net.Mail.SmtpClient chỉ hỗ trợ STARTTLS (cổng 587) và có thể bị treo khi kết nối cổng 465.");
        }

        using var client = new SmtpClient(smtpHost, smtpPort)
        {
            EnableSsl = enableSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            UseDefaultCredentials = false,
            Timeout = timeoutSeconds * 1000,
            Credentials = string.IsNullOrWhiteSpace(smtpUser)
                ? CredentialCache.DefaultNetworkCredentials
                : new NetworkCredential(smtpUser, smtpPassword)
        };

        using var mail = new MailMessage
        {
            From = new MailAddress(fromEmail, fromName),
            Subject = subject,
            Body = htmlBody,
            IsBodyHtml = true
        };
        mail.To.Add(toEmail);

        try
        {
            await client.SendMailAsync(mail, timeoutCts.Token);
            _logger.LogInformation("Đã gửi email SMTP tới {ToEmail} | Subject: {Subject}", toEmail, subject);
            return true;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(
                ex,
                "Hết thời gian chờ kết nối SMTP ({SmtpHost}:{SmtpPort}) sau {TimeoutSeconds} giây khi gửi tới {ToEmail}.",
                smtpHost,
                smtpPort,
                timeoutSeconds,
                toEmail);
            throw new TimeoutException($"Hết thời gian chờ kết nối SMTP ({smtpHost}:{smtpPort}) sau {timeoutSeconds} giây.", ex);
        }
        catch (Exception ex)
        {
            // Tuyệt đối không ghi SmtpPassword hoặc nội dung mật khẩu vào log
            _logger.LogError(ex, "Gửi email SMTP tới {ToEmail} thất bại (Host: {SmtpHost}:{SmtpPort}).", toEmail, smtpHost, smtpPort);
            throw;
        }
    }

    private async Task<bool> SendViaWebhookAsync(
        string webhookUrl,
        string webhookSecret,
        string fromName,
        string toEmail,
        string subject,
        string htmlBody,
        int timeoutSeconds,
        CancellationToken callerCancellationToken,
        CancellationToken timeoutToken)
    {
        if (!Uri.TryCreate(webhookUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            throw new InvalidOperationException("EMAIL_WEBHOOK_URL không hợp lệ.");
        }

        var payload = new
        {
            secret = webhookSecret,
            to = toEmail,
            subject,
            htmlBody,
            fromName
        };
        var json = JsonSerializer.Serialize(payload);

        using var request = new HttpRequestMessage(HttpMethod.Post, uri);
        request.Headers.Add("Accept", "application/json");
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");

        HttpClient? fallbackClient = null;
        var httpClient = _httpClientFactory?.CreateClient("EmailHttp");
        if (httpClient == null)
        {
            fallbackClient = new HttpClient();
            httpClient = fallbackClient;
        }

        try
        {
            using var response = await httpClient.SendAsync(request, timeoutToken);
            var responseBody = await response.Content.ReadAsStringAsync(timeoutToken);
            var truncatedBody = responseBody.Length > 300 ? responseBody[..300] : responseBody;

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError(
                    "Email Webhook trả về lỗi HTTP {StatusCode} khi gửi tới {ToEmail}. Chi tiết: {ResponseBody}",
                    (int)response.StatusCode,
                    toEmail,
                    truncatedBody);
                throw new InvalidOperationException($"Email Webhook trả về lỗi HTTP {(int)response.StatusCode}.");
            }

            try
            {
                using var doc = JsonDocument.Parse(responseBody);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("ok", out var okProp)
                    && okProp.ValueKind == JsonValueKind.True)
                {
                    _logger.LogInformation("Đã gửi email qua Email Webhook tới {ToEmail} | Subject: {Subject}", toEmail, subject);
                    return true;
                }

                var errorText = root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("error", out var errorProp)
                    && errorProp.ValueKind == JsonValueKind.String
                        ? errorProp.GetString()
                        : null;

                _logger.LogError(
                    "Email Webhook từ chối yêu cầu gửi thư tới {ToEmail}. Lý do: {WebhookError}",
                    toEmail,
                    errorText ?? "Phản hồi JSON không có ok=true.");
                throw new InvalidOperationException("Email Webhook từ chối yêu cầu gửi thư.");
            }
            catch (JsonException ex)
            {
                _logger.LogError(
                    ex,
                    "Email Webhook trả về phản hồi không phải JSON hợp lệ khi gửi tới {ToEmail} (hãy kiểm tra quyền truy cập Web App là Anyone). Đoạn đầu: {ResponseBody}",
                    toEmail,
                    truncatedBody);
                throw new InvalidOperationException("Email Webhook trả về phản hồi không hợp lệ (hãy kiểm tra quyền truy cập Web App là Anyone).", ex);
            }
        }
        catch (OperationCanceledException ex) when (!callerCancellationToken.IsCancellationRequested)
        {
            _logger.LogError(
                ex,
                "Hết thời gian chờ gửi email qua Email Webhook sau {TimeoutSeconds} giây khi gửi tới {ToEmail}.",
                timeoutSeconds,
                toEmail);
            throw new TimeoutException($"Hết thời gian chờ gửi email qua Email Webhook sau {timeoutSeconds} giây.", ex);
        }
        finally
        {
            fallbackClient?.Dispose();
        }
    }

    private async Task<bool> SendViaBrevoAsync(
        string brevoApiUrl,
        string brevoApiKey,
        string fromEmail,
        string fromName,
        string toEmail,
        string subject,
        string htmlBody,
        int timeoutSeconds,
        CancellationToken callerCancellationToken,
        CancellationToken timeoutToken)
    {
        var payload = new
        {
            sender = new { name = fromName, email = fromEmail },
            to = new[] { new { email = toEmail } },
            subject,
            htmlContent = htmlBody
        };
        var json = JsonSerializer.Serialize(payload);

        using var request = new HttpRequestMessage(HttpMethod.Post, brevoApiUrl);
        request.Headers.Add("Accept", "application/json");
        request.Headers.Add("api-key", brevoApiKey);
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");

        HttpClient? fallbackClient = null;
        var httpClient = _httpClientFactory?.CreateClient("EmailHttp");
        if (httpClient == null)
        {
            fallbackClient = new HttpClient();
            httpClient = fallbackClient;
        }

        try
        {
            using var response = await httpClient.SendAsync(request, timeoutToken);
            if (response.IsSuccessStatusCode)
            {
                _logger.LogInformation("Đã gửi email qua Brevo API tới {ToEmail} | Subject: {Subject}", toEmail, subject);
                return true;
            }

            var responseBody = await response.Content.ReadAsStringAsync(timeoutToken);
            if (responseBody.Length > 500)
            {
                responseBody = responseBody[..500];
            }

            _logger.LogError(
                "Brevo API trả về lỗi HTTP {StatusCode} khi gửi tới {ToEmail}. Chi tiết: {ResponseBody}",
                (int)response.StatusCode,
                toEmail,
                responseBody);
            throw new InvalidOperationException($"Brevo API trả về lỗi HTTP {(int)response.StatusCode}.");
        }
        catch (OperationCanceledException ex) when (!callerCancellationToken.IsCancellationRequested)
        {
            _logger.LogError(
                ex,
                "Hết thời gian chờ gửi email qua Brevo API sau {TimeoutSeconds} giây khi gửi tới {ToEmail}.",
                timeoutSeconds,
                toEmail);
            throw new TimeoutException($"Hết thời gian chờ gửi email qua Brevo API sau {timeoutSeconds} giây.", ex);
        }
        finally
        {
            fallbackClient?.Dispose();
        }
    }

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (var v in values)
        {
            if (!string.IsNullOrWhiteSpace(v))
            {
                return v.Trim();
            }
        }

        return null;
    }
}
