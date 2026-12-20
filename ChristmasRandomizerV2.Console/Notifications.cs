using System.Net;
using System.Net.Mail;
using System.Text.Json;
using ChristmasRandomizerV2.Core.Persistence;

namespace ChristmasRandomizerV2.ConsoleApp;

public sealed record AssignmentNotification(int Year, Guid RunId, string Person, string Email, string Has);

public interface INotificationSender
{
    void Prepare(IReadOnlyList<AssignmentNotification> notifications);
    void Send(IReadOnlyList<AssignmentNotification> notifications);
}

public sealed class SmtpNotificationSender : INotificationSender
{
    private readonly string configurationFile;
    private readonly Action<SmtpClient, MailMessage> deliver;
    private Settings settings;

    public SmtpNotificationSender(string configurationFile)
        : this(configurationFile, (client, message) => client.Send(message)) { }

    internal SmtpNotificationSender(string configurationFile, Action<SmtpClient, MailMessage> deliver)
    {
        this.configurationFile = configurationFile;
        this.deliver = deliver;
    }

    internal static bool IsValidAddress(string email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Any(char.IsControl))
            return false;
        try
        {
            var address = new MailAddress(email);
            return string.Equals(address.Address, email, StringComparison.OrdinalIgnoreCase) &&
                address.Host.Contains('.') && !address.Host.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase);
        }
        catch (FormatException) { return false; }
    }

    public void Prepare(IReadOnlyList<AssignmentNotification> notifications)
    {
        settings = null;
        EmailConfiguration email;
        try
        {
            var configuration = JsonSerializer.Deserialize<NotificationConfiguration>(
                File.ReadAllText(configurationFile),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            email = configuration?.Email;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            throw new InvalidOperationException(FileDiagnostics.Format(configurationFile, FileDiagnostics.Describe(ex)));
        }
        if (email == null)
            throw InvalidSettings("'email' must be an object containing username, password, smtpServer and port.");
        if (string.IsNullOrWhiteSpace(email.SmtpServer) ||
            Uri.CheckHostName(email.SmtpServer) == UriHostNameType.Unknown)
            throw InvalidSettings("'email.smtpServer' must be a hostname or IP address.");
        if (!IsValidAddress(email.Username))
            throw InvalidSettings("'email.username' must be a valid sender email address.");
        if (string.IsNullOrWhiteSpace(email.Password))
            throw InvalidSettings("'email.password' must be nonblank.");
        if (email.Port < 1 || email.Port > 65535)
            throw InvalidSettings("'email.port' must be an integer from 1 to 65535.");
        if (notifications.Any(n => !IsValidAddress(n.Email)))
            throw new InvalidOperationException("Notification recipient addresses must be valid.");
        settings = new Settings(email.SmtpServer, email.Port, email.Username, email.Password);
    }

    private InvalidOperationException InvalidSettings(string problem) =>
        new(FileDiagnostics.Format(configurationFile, problem));

    public void Send(IReadOnlyList<AssignmentNotification> notifications)
    {
        if (settings == null)
            throw new InvalidOperationException("SMTP configuration has not been prepared.");
        using var client = new SmtpClient(settings.Host, settings.Port)
        {
            EnableSsl = true,
            Credentials = new NetworkCredential(settings.Username, settings.Password)
        };
        foreach (var notification in notifications)
        {
            using var message = new MailMessage(settings.Username, notification.Email)
            {
                Subject = $"Christmas gift assignment {notification.Year} [{notification.RunId}]",
                Body = $"Hello {notification.Person},\n\nYour gift recipient is {notification.Has}.\n"
            };
            deliver(client, message);
        }
    }

    private sealed record Settings(string Host, int Port, string Username, string Password);

    private sealed class NotificationConfiguration
    {
        public EmailConfiguration Email { get; set; }
    }

    private sealed class EmailConfiguration
    {
        public string Username { get; set; }
        public string Password { get; set; }
        public string SmtpServer { get; set; }
        public int Port { get; set; }
    }
}
