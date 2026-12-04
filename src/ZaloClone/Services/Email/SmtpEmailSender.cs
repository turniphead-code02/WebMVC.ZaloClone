#pragma warning disable IDE0130, IDE0290, CA1873
using System;
using System.Net;
using System.Net.Mail;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace ZaloClone.Services;

/// <summary>
/// Phụ trách : Triển khai gửi Email qua SMTP, đọc cấu hình từ User Secrets / IConfiguration
/// (hỗ trợ cả khóa SmtpHost/SmtpPort/SmtpUser/SmtpPassword và section Email:* trong appsettings.json).
/// Khi SmtpHost trống (Development), ghi log thay vì ném ngoại lệ.
/// </summary>
public sealed class SmtpEmailSender : IEmailSender
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<SmtpEmailSender> _logger;

    public SmtpEmailSender(IConfiguration configuration, ILogger<SmtpEmailSender> logger)
    {
        _configuration = configuration;
        _logger = logger;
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

        var smtpHost = FirstNonEmpty(_configuration["SmtpHost"], _configuration["Email:SmtpHost"]);
        var smtpPortRaw = FirstNonEmpty(_configuration["SmtpPort"], _configuration["Email:SmtpPort"]);
        var smtpUser = FirstNonEmpty(_configuration["SmtpUser"], _configuration["Email:SmtpUser"]) ?? string.Empty;
        var smtpPassword = FirstNonEmpty(
            _configuration["SmtpPassword"],
            _configuration["Email:SmtpPassword"],
            _configuration["Email:SmtpPass"],
            _configuration["SmtpPass"]) ?? string.Empty;
        var fromEmail = FirstNonEmpty(_configuration["Email:FromEmail"], smtpUser) ?? "no-reply@chetaschat.local";
        var fromName = FirstNonEmpty(_configuration["Email:FromName"], "ChetasChat") ?? "ChetasChat";
        var enableSsl = !bool.TryParse(_configuration["Email:EnableSsl"], out var ssl) || ssl;

        // Khi SmtpHost trống (môi trường Development): ghi log thay vì throw exception
        if (string.IsNullOrWhiteSpace(smtpHost))
        {
            if (containsSensitiveSecret)
            {
                _logger.LogInformation(
                    "[Email Dev Fallback] SmtpHost chưa được cấu hình. To: {ToEmail} | Subject: {Subject} | Body: [REDACTED - chứa thông tin nhạy cảm]",
                    toEmail,
                    subject);
            }
            else
            {
                _logger.LogInformation(
                    "[Email Dev Fallback] SmtpHost chưa được cấu hình. To: {ToEmail} | Subject: {Subject} | Body: {Body}",
                    toEmail,
                    subject,
                    htmlBody);
            }

            return false;
        }

        var smtpPort = int.TryParse(smtpPortRaw, out var parsedPort) && parsedPort > 0 ? parsedPort : 587;

        using var client = new SmtpClient(smtpHost, smtpPort)
        {
            EnableSsl = enableSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            UseDefaultCredentials = false,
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
            await client.SendMailAsync(mail, cancellationToken);
            _logger.LogInformation("Đã gửi email SMTP tới {ToEmail} | Subject: {Subject}", toEmail, subject);
            return true;
        }
        catch (Exception ex)
        {
            // Tuyệt đối không ghi SmtpPassword hoặc nội dung mật khẩu vào log
            _logger.LogError(ex, "Gửi email SMTP tới {ToEmail} thất bại (Host: {SmtpHost}:{SmtpPort}).", toEmail, smtpHost, smtpPort);
            throw;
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
