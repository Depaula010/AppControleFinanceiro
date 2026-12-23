using MeuSecretario.Domain.Whatsapp;

namespace MeuSecretario.UnitTests.Application.Whatsapp;

/// <summary>
/// Desvio 288: os cenários do Flask que respondem com o menu de ajuda passam a esperar o menu atual (conferido byte a byte por
/// <c>HelpMenu_IsTheSameAsTheFlask</c>, pela fixture <c>help_menu</c>).
/// </summary>
internal static class Deviation288Menu
{
    public static string? Expected(string? flaskReply) =>
        flaskReply is not null && flaskReply.StartsWith("📚 *MENU DE FUNCIONALIDADES*", StringComparison.Ordinal)
            ? WhatsAppPrompts.HelpMenuText()
            : flaskReply;
}
