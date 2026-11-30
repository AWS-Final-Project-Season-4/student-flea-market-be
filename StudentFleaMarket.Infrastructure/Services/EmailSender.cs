using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StudentFleaMarket.Application.Common.Interfaces;

namespace StudentFleaMarket.Infrastructure.Services;

public class EmailOptions
{
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 25;
    public bool UseSsl { get; set; } = false;
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string FromEmail { get; set; } = "no-reply@studentfleamarket.local";
    public string FromName { get; set; } = "Student Flea Market";

    /// <summary>
    /// true = chỉ ghi log nội dung email ra console (dùng cho môi trường Development
    /// khi chưa cấu hình SMTP thật).
    /// </summary>
    public bool LogOnly { get; set; } = true;

    /// <summary>
    /// Dev safety net: when real SMTP sending fails, still write the message to the log
    /// so OTP codes are not lost. Keep false in production (logs would contain codes).
    /// </summary>
    public bool LogOnFailure { get; set; } = false;
}

public class EmailSender : IEmailSender
{
    private const int SmtpTimeoutMs = 5000;

    private readonly EmailOptions _options;
    private readonly ILogger<EmailSender> _logger;
    private readonly BackgroundEmailQueue? _emailQueue;

    public EmailSender(
        IOptions<EmailOptions> options,
        ILogger<EmailSender> logger,
        BackgroundEmailQueue? emailQueue = null)
    {
        _options = options.Value;
        _logger = logger;
        _emailQueue = emailQueue;
    }

    public void Enqueue(string to, string subject, string body, bool isHtml = true)
    {
        if (string.IsNullOrWhiteSpace(to))
            return;

        if (_emailQueue is not null)
        {
            _emailQueue.Enqueue(new EmailQueueItem(to, subject, body, isHtml));
            return;
        }

        _logger.LogWarning("BackgroundEmailQueue is unavailable; skipping queued email to {To}.", to);
    }

    public async Task SendAsync(string to, string subject, string body, bool isHtml = true, CancellationToken ct = default)
    {
        if (_options.LogOnly)
        {
            _logger.LogInformation(
                "[EMAIL-LOG] To={To} | Subject={Subject} | Body={Body}",
                to, subject, isHtml ? StripHtml(body) : body);
            return;
        }

        using var client = new SmtpClient(_options.Host, _options.Port)
        {
            EnableSsl = _options.UseSsl,
            Timeout = SmtpTimeoutMs,
            Credentials = string.IsNullOrWhiteSpace(_options.Username)
                ? CredentialCache.DefaultNetworkCredentials
                : new NetworkCredential(_options.Username, _options.Password)
        };

        // Gmail (and most SMTP relays) reject a From address that differs from the authenticated account.
        // When FromEmail was left at its placeholder, send as the SMTP user instead.
        var fromEmail = !string.IsNullOrWhiteSpace(_options.Username)
                        && _options.FromEmail.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            ? _options.Username
            : _options.FromEmail;

        using var message = new MailMessage
        {
            From = new MailAddress(fromEmail, _options.FromName),
            Subject = subject,
            Body = body,
            IsBodyHtml = isHtml,
            BodyEncoding = System.Text.Encoding.UTF8
        };
        message.To.Add(new MailAddress(to));

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(SmtpTimeoutMs));

        try
        {
            await client.SendMailAsync(message, timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            if (_options.LogOnFailure)
            {
                _logger.LogWarning(
                    "[EMAIL-LOG fallback] SMTP timed out after {TimeoutMs}ms. To={To} | Subject={Subject} | Body={Body}",
                    SmtpTimeoutMs, to, subject, isHtml ? StripHtml(body) : body);
            }
            else
            {
                throw new TimeoutException($"SMTP timed out after {SmtpTimeoutMs}ms when sending email to {to}.");
            }
        }
        catch (Exception ex) when (_options.LogOnFailure)
        {
            _logger.LogWarning(ex,
                "[EMAIL-LOG fallback] SMTP failed. To={To} | Subject={Subject} | Body={Body}",
                to, subject, isHtml ? StripHtml(body) : body);
        }
    }

    public Task SendOtpAsync(string to, string fullName, string code, CancellationToken ct = default)
    {
        var subject = "Mã xác thực tài khoản Student Flea Market";
        var body = $@"
            <div style='font-family:""Times New Roman"",Times,serif;max-width:520px'>
                <h2 style='color:#16a34a'>Xác thực email</h2>
                <p>Chào <b>{System.Net.WebUtility.HtmlEncode(fullName)}</b>,</p>
                <p>Mã xác thực của bạn là:</p>
                <p style='font-size:28px;font-weight:bold;letter-spacing:6px;color:#111'>{code}</p>
                <p>Mã có hiệu lực trong <b>10 phút</b>. Nếu bạn không yêu cầu mã này, hãy bỏ qua email.</p>
            </div>";

        return SendAsync(to, subject, body, true, ct);
    }

    public Task SendPasswordResetOtpAsync(string to, string fullName, string code, CancellationToken ct = default)
    {
        var subject = "Mã đặt lại mật khẩu Student Flea Market";
        var body = $@"
            <div style='font-family:""Times New Roman"",Times,serif;max-width:520px'>
                <h2 style='color:#d97706'>Đặt lại mật khẩu</h2>
                <p>Chào <b>{System.Net.WebUtility.HtmlEncode(fullName)}</b>,</p>
                <p>Mã OTP để đặt lại mật khẩu của bạn là:</p>
                <p style='font-size:28px;font-weight:bold;letter-spacing:6px;color:#111'>{code}</p>
                <p>Mã có hiệu lực trong <b>10 phút</b>. Nếu bạn không yêu cầu đặt lại mật khẩu, hãy bỏ qua email này.</p>
            </div>";

        return SendAsync(to, subject, body, true, ct);
    }

    private static string StripHtml(string html)
    {
        return System.Text.RegularExpressions.Regex.Replace(html, "<.*?>", string.Empty)
            .Replace("&nbsp;", " ")
            .Trim();
    }
}
