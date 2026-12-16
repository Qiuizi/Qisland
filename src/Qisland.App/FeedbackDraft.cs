namespace Qisland.App;

/// <summary>Only the note that the user typed becomes mail body text. No diagnostic fields.</summary>
internal sealed class FeedbackDraft
{
    // Only a validated, single-recipient draft may reach the shell. Avoid a
    // record here: its generated ToString would disclose the whole message.
    private FeedbackDraft(string value) => UriText = value;
    internal string UriText { get; }

    internal const int MaxCharacters = 160;
    internal const int MaxUriLength = 1760;
    internal const string Address = "mailto:" + SettingsWindow.ContactEmail;
    internal const string Start = Address + "?subject=";
    private static readonly string Prefix = Start + Uri.EscapeDataString("Qisland 反馈") + "&body=";

    internal static FeedbackDraft? Create(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxCharacters) return null;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsControl(c) && c is not ('\r' or '\n' or '\t')) return null;
            if (char.IsHighSurrogate(c))
            {
                if (++i >= text.Length || !char.IsLowSurrogate(text[i])) return null;
            }
            else if (char.IsLowSurrogate(c)) return null;
        }

        // RFC 6068: encode a UTF-8 body and use CRLF for line breaks. In
        // particular &, %, ? and # must stay data, never extra headers.
        string draft = Prefix + Uri.EscapeDataString(text.Trim().ReplaceLineEndings("\r\n"));
        return draft.Length <= MaxUriLength ? new FeedbackDraft(draft) : null;
    }
}
