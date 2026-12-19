using System.Net;
using System.Net.Mail;

namespace ChristmasRandomizerV2.ConsoleApp;

public sealed record AssignmentNotification(int Year, Guid RunId, string Person, string Email, string Has);

public interface INotificationSender
{
    void Prepare(IReadOnlyList<AssignmentNotification> notifications);
    void Send(IReadOnlyList<AssignmentNotification> notifications);
}

public sealed class SmtpNotificationSender : INotificationSender
{
    private Settings settings;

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
        // Resolve secrets only during explicitly requested delivery.
        string host = Environment.GetEnvironmentVariable("CHRISTMAS_SMTP_HOST");
        string username = Environment.GetEnvironmentVariable("CHRISTMAS_SMTP_USERNAME");
        string password = Environment.GetEnvironmentVariable("CHRISTMAS_SMTP_PASSWORD");
        string from = Environment.GetEnvironmentVariable("CHRISTMAS_SMTP_FROM") ?? username;
        string portText = Environment.GetEnvironmentVariable("CHRISTMAS_SMTP_PORT") ?? "587";
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(username) ||
            string.IsNullOrEmpty(password) || !IsValidAddress(from) ||
            !int.TryParse(portText, out int port) || port < 1 || port > 65535 ||
            notifications.Any(n => !IsValidAddress(n.Email)))
            throw new InvalidOperationException("SMTP configuration is invalid.");
        settings = new Settings(host, port, username, password, from);
    }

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
            using var message = new MailMessage(settings.From, notification.Email)
            {
                Subject = $"Christmas gift assignment {notification.Year} [{notification.RunId}]",
                Body = $"Hello {notification.Person},\n\nYour gift recipient is {notification.Has}.\n"
            };
            client.Send(message);
        }
    }

    private sealed record Settings(string Host, int Port, string Username, string Password, string From);
}
