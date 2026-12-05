using System.Net;
using System.Net.Http.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace Coh3Builds.Site;

/// <summary>One email to one address. <see cref="Kind"/> ("verify", "reset", "password-changed") is what logs say instead
/// of the address; <see cref="Link"/> is the link inside it, shown only by <see cref="LogEmailSender"/> on a local server.
/// <see cref="Template"/> is the alias of the published Resend template with the same text and <see cref="Variables"/> what
/// fills it; <see cref="Text"/>/<see cref="Html"/> are what goes out when templates are off or the template is refused.</summary>
public sealed record EmailMessage(string To, string Kind, string Subject, string Text, string Html, string? Link = null,
    string? Template = null, IReadOnlyDictionary<string, string>? Variables = null);

/// <summary>Sends account emails. False when it could not: the caller tells the visitor only that sending failed.</summary>
public interface IEmailSender
{
    Task<bool> SendAsync(EmailMessage message, CancellationToken cancellationToken);
}

/// <summary>
/// Sends through Resend (POST https://api.resend.com/emails with the API key as a bearer token). Failures are logged with
/// the kind and the HTTP status or exception type only: never the address, the link or the key.
/// With <paramref name="useTemplates"/> (<c>Email:Templates</c>, default on) a message that names a template goes out as
/// that published Resend template (<c>template: {id: alias, variables}</c>; from and subject still sent, so they win over
/// the template's). If Resend refuses it with a 4xx other than 429 (template unpublished, renamed, deleted), the same
/// message goes out once more with the site's own text and HTML, so an edit in the dashboard can never stop the emails.
/// </summary>
public sealed class ResendEmailSender(IHttpClientFactory httpClients, string apiKey, string from, ILogger<ResendEmailSender> logger,
    bool useTemplates = true) : IEmailSender
{
    public const string HttpClientName = "resend";
    private static readonly Uri Endpoint = new("https://api.resend.com/emails");

    public async Task<bool> SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        try
        {
            if (useTemplates && message.Template is { Length: > 0 } template)
            {
                var status = await PostAsync(new
                {
                    from, to = new[] { message.To }, subject = message.Subject,
                    template = new { id = template, variables = message.Variables ?? new Dictionary<string, string>() },
                }, cancellationToken);
                if (status is >= 200 and < 300)
                    return true;
                if (status is < 400 or >= 500 or 429)
                    return Failed(message, status);
                logger.LogWarning("Email ({Kind}): the provider refused the template ({Status}); sending the built-in text.", message.Kind, status);
            }
            var inline = await PostAsync(new { from, to = new[] { message.To }, subject = message.Subject, text = message.Text, html = message.Html },
                cancellationToken);
            return inline is >= 200 and < 300 || Failed(message, inline);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning("Email ({Kind}) not sent: {Error}.", message.Kind, ex.GetType().Name);
            return false;
        }
    }

    private async Task<int> PostAsync(object body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);
        using var response = await httpClients.CreateClient(HttpClientName).SendAsync(request, cancellationToken);
        return (int)response.StatusCode;
    }

    private bool Failed(EmailMessage message, int status)
    {
        logger.LogWarning("Email ({Kind}) not sent: the provider answered {Status}.", message.Kind, status);
        return false;
    }
}

/// <summary>
/// Used when <c>Email:ResendApiKey</c> is not set: nothing is sent. On a development or local (loopback-only) server the
/// log also has the link, so the flows can be tried by hand; never on a public one.
/// </summary>
public sealed class LogEmailSender(ILogger<LogEmailSender> logger, IHostEnvironment environment, IServer? server = null) : IEmailSender
{
    public Task<bool> SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        if (message.Link is not null && ShowLinks())
            logger.LogWarning("Email ({Kind}) not sent: no email provider configured. Link: {Link}", message.Kind, message.Link);
        else
            logger.LogWarning("Email ({Kind}) not sent: no email provider configured.", message.Kind);
        return Task.FromResult(false);
    }

    private bool ShowLinks() =>
        environment.IsDevelopment() || OnlyLoopback(server?.Features.Get<IServerAddressesFeature>()?.Addresses ?? []);

    /// <summary>True when the server listens only on loopback addresses (127.0.0.1, [::1], localhost).</summary>
    public static bool OnlyLoopback(ICollection<string> addresses) =>
        addresses.Count > 0 && addresses.All(address =>
            Uri.TryCreate(address.Replace("://+", "://plus").Replace("://*", "://star"), UriKind.Absolute, out var uri)
            && (uri.IsLoopback || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)));
}

/// <summary>
/// The account emails: short plain text plus the same in simple HTML. No text the account holder wrote (nickname,
/// username) goes in them, so nobody can make the site mail a message of their own to someone else's address. Links
/// are built from <c>Site:PublicUrl</c>, never from the request's Host header.
/// </summary>
public sealed class AccountEmails(string publicUrl)
{
    public string PublicUrl { get; } = publicUrl.TrimEnd('/');

    /// <summary><c>Site:PublicUrl</c> when it is an absolute http(s) address, else the public site.</summary>
    public static AccountEmails FromConfig(string? configured) =>
        new(Uri.TryCreate(configured, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" ? configured! : "https://coh3builds.com");

    public string Link(string page, string token) => $"{PublicUrl}/#/{page}?token={Uri.EscapeDataString(token)}";

    public EmailMessage Verify(string to, string token)
    {
        var link = Link("verify", token);
        return Message(to, AccountTokens.Verify, "Confirm your email for coh3builds", link,
            "Someone (hopefully you) gave this email for an account on coh3builds.com.",
            "Open this link to confirm it (it works for 48 hours):",
            "If it was not you, ignore this email: nothing happens without the link.") with
        { Template = "confirm-email", Variables = new Dictionary<string, string> { ["CONFIRM_URL"] = link } };
    }

    public EmailMessage Reset(string to, string token)
    {
        var link = Link("reset", token);
        return Message(to, AccountTokens.Reset, "Reset your coh3builds password", link,
            "Someone (hopefully you) asked to reset the password of your coh3builds.com account.",
            "Open this link to choose a new password (it works for 1 hour, once):",
            "If it was not you, ignore this email: your password stays the same.") with
        { Template = "reset-password", Variables = new Dictionary<string, string> { ["RESET_URL"] = link } };
    }

    public EmailMessage PasswordChanged(string to) =>
        Message(to, "password-changed", "Your coh3builds password was changed", null,
            "The password of your coh3builds.com account was just changed.",
            null,
            $"If it was not you, reset it now from the login page ({PublicUrl}/#/forgot) and use the contact form to tell us.") with
        { Template = "password-changed", Variables = new Dictionary<string, string> { ["FORGOT_URL"] = $"{PublicUrl}/#/forgot" } };

    private static EmailMessage Message(string to, string kind, string subject, string? link, string intro, string? action, string outro)
    {
        var text = string.Join("\n\n", new[] { "Hi,", intro, action is null ? null : $"{action}\n{link}", outro, "— coh3builds" }.Where(p => p is not null));
        Func<string, string> enc = WebUtility.HtmlEncode;
        var actionHtml = action is null ? "" : $"<p>{enc(action)}<br><a href=\"{enc(link!)}\">{enc(link!)}</a></p>";
        var html = $"""
            <div style="font-family:system-ui,sans-serif;font-size:15px;line-height:1.5;color:#222;max-width:520px">
            <p>Hi,</p>
            <p>{enc(intro)}</p>
            {actionHtml}
            <p>{enc(outro)}</p>
            <p style="color:#777">— coh3builds</p>
            </div>
            """;
        return new EmailMessage(to, kind, subject, text, html, link);
    }
}

/// <summary>
/// One-time links sent by email: a random token whose SHA-256 alone is stored, with its kind, account and expiry.
/// Using one deletes it and every other token of the same kind for that account.
/// </summary>
public static class AccountTokens
{
    public const string Verify = "verify";
    public const string Reset = "reset";
    public static readonly TimeSpan VerifyLifetime = TimeSpan.FromHours(48);
    public static readonly TimeSpan ResetLifetime = TimeSpan.FromHours(1);

    /// <summary>Makes and stores a token; the plain token goes only into the email.</summary>
    public static string Issue(IBuildStore store, string accountId, string kind, string? subject, DateTimeOffset now)
    {
        var token = StoreKeys.NewToken();
        store.CreateToken(StoreKeys.Hash(token), new AccountToken(accountId, kind, subject, now + (kind == Reset ? ResetLifetime : VerifyLifetime)), now);
        return token;
    }

    /// <summary>What a confirmation token is tied to: the email it was sent to (only its hash), so changing the email
    /// afterwards makes the old link useless.</summary>
    public static string EmailSubject(string email) => StoreKeys.Hash(email);

    /// <summary>The hash a token from a link is looked up by; null for anything that is not one of our tokens.</summary>
    public static string? HashOf(string? token) => token is { Length: > 20 and < 100 } ? StoreKeys.Hash(token) : null;
}

/// <summary>
/// How many emails of one purpose go out per hour, per network and per account. In memory (a deploy resets it), like
/// the other limits.
/// </summary>
public sealed class MailLimiter(int perHour = 3)
{
    private readonly PartitionedRateLimiter<string> _networks = Create(perHour);
    private readonly PartitionedRateLimiter<string> _accounts = Create(perHour);

    private static PartitionedRateLimiter<string> Create(int perHour) => PartitionedRateLimiter.Create<string, string>(key =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions { PermitLimit = perHour, Window = TimeSpan.FromHours(1) }));

    public bool TryNetwork(string network) => Try(_networks, network);

    public bool TryAccount(string accountId) => Try(_accounts, accountId);

    private static bool Try(PartitionedRateLimiter<string> limiter, string key)
    {
        using var lease = limiter.AttemptAcquire(key);
        return lease.IsAcquired;
    }
}
