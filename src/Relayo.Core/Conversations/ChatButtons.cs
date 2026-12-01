using System.Text.RegularExpressions;

namespace Relayo.Core.Conversations;

/// <summary>
/// Кнопка под сообщением: нажатие отправляет <paramref name="Text"/> как сообщение клиента (меню бота),
/// а кнопка со ссылкой <paramref name="Url"/> открывает ссылку.
/// </summary>
public sealed record MessageButton(string Text, string? Url = null);

/// <summary>
/// Кнопки в тексте ответа правила — как в Usedesk: <c>{{button:Текст;ссылка;цель}}</c>, ссылка и цель необязательны
/// (<c>{{button:Главное меню;;blank}}</c>, <c>{{button:Главное меню}}</c>). Разметка вырезается из текста,
/// кнопки уходят отдельно: в виджет — кнопками, в Telegram — клавиатурой, в WhatsApp — списком в тексте.
/// </summary>
public static partial class ChatButtons
{
    public const int MaxButtons = 20;
    public const int TextMaxLength = 255;

    public static (string Text, IReadOnlyList<MessageButton> Buttons) Extract(string text)
    {
        var buttons = new List<MessageButton>();
        if (!text.Contains("{{button:", StringComparison.OrdinalIgnoreCase))
            return (text, buttons);
        var rest = Markup().Replace(text, m =>
        {
            var parts = m.Groups[1].Value.Split(';');
            var caption = string.Join(' ', parts[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            var url = parts.Length > 1 && Uri.TryCreate(parts[1].Trim(), UriKind.Absolute, out var u)
                                       && u.Scheme is "http" or "https" ? u.ToString() : null;
            if (caption.Length > 0 && buttons.Count < MaxButtons
                && !buttons.Any(b => string.Equals(b.Text, caption, StringComparison.OrdinalIgnoreCase) && b.Url == url))
                buttons.Add(new MessageButton(caption.Length <= TextMaxLength ? caption : caption[..TextMaxLength], url));
            return string.Empty;
        });
        // Кнопки обычно стоят отдельными строками в конце: пустые строки после них не нужны.
        var lines = rest.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd());
        return (BlankLines().Replace(string.Join("\n", lines), "\n\n").Trim(), buttons);
    }

    /// <summary>Для каналов без кнопок (WhatsApp): кнопки списком под текстом.</summary>
    public static string AsText(string text, IReadOnlyList<MessageButton>? buttons)
    {
        if (buttons is not { Count: > 0 })
            return text;
        var list = string.Join("\n", buttons.Select(b => b.Url is null ? $"• {b.Text}" : $"• {b.Text}: {b.Url}"));
        return text.Length == 0 ? list : $"{text}\n\n{list}";
    }

    [GeneratedRegex(@"\{\{button:([^}]*)\}\}", RegexOptions.IgnoreCase)]
    private static partial Regex Markup();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();
}
