namespace Coh3Builds.Site;

/// <summary>What the contact form sends. <paramref name="Website"/> is a hidden field people never fill (bots do).</summary>
public sealed record ContactInput(string? Kind, string? Message, string? Contact, string? Website = null);

/// <summary>A message from the contact form, kept in the build store for the site owner to read.</summary>
/// <param name="Contact">Whatever the visitor chose to leave to be answered (email, Discord name...), or null.</param>
public sealed record ContactMessage(string Id, string Kind, string Message, string? Contact, DateTimeOffset CreatedAt);

/// <summary>
/// The contact form's rules: a kind from a fixed list, a message of <see cref="MinMessage"/>–<see cref="MaxMessage"/>
/// characters and an optional contact of at most <see cref="MaxContact"/>. No control characters but line breaks and tabs.
/// Nothing about the visitor is kept beyond what they typed (no address, no visitor id).
/// </summary>
public static class ContactValidator
{
    public static readonly string[] Kinds = ["suggestion", "problem", "other"];
    public const int MinMessage = 10;
    public const int MaxMessage = 2000;
    public const int MaxContact = 120;

    /// <summary>The hidden field was filled: answer as if it worked, keep nothing.</summary>
    public static bool IsBot(ContactInput input) => !string.IsNullOrEmpty(input.Website);

    public static (List<string> Errors, ContactMessage? Message) Validate(ContactInput input, DateTimeOffset now)
    {
        var errors = new List<string>();
        var kind = input.Kind?.Trim() ?? "";
        if (!Kinds.Contains(kind))
            errors.Add("Choose what the message is about.");
        var message = input.Message?.Trim() ?? "";
        if (message.Length is < MinMessage or > MaxMessage)
            errors.Add($"The message has {MinMessage} to {MaxMessage} characters.");
        else if (HasControlCharacters(message, allowLineBreaks: true))
            errors.Add("The message has characters that are not allowed.");
        var contact = string.IsNullOrWhiteSpace(input.Contact) ? null : input.Contact.Trim();
        if (contact is { Length: > MaxContact })
            errors.Add($"The contact has at most {MaxContact} characters.");
        else if (contact is not null && HasControlCharacters(contact, allowLineBreaks: false))
            errors.Add("The contact has characters that are not allowed.");
        return errors.Count > 0 ? (errors, null) : (errors, new ContactMessage(StoreKeys.NewId(), kind, message, contact, now));
    }

    private static bool HasControlCharacters(string text, bool allowLineBreaks) =>
        text.Any(c => char.IsControl(c) && !(allowLineBreaks && c is '\n' or '\r' or '\t'));
}
