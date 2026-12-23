using System.Text.Json;
using MeuSecretario.Application.Abstractions;
using MeuSecretario.Application.Whatsapp;

namespace MeuSecretario.UnitTests.Application.Whatsapp;

/// <summary>Desvio 288: reserva com os itens e categoria dentro de <c>Consulta Período</c>.</summary>
public class Deviation288Tests
{
    private static readonly IntentContext Context = new(new WhatsAppUser(7, "Ana"), "5531999990001", "quanto gastei com comida?", null);

    [Fact]
    [Trait("AC", "012-302")]
    public async Task Reserve_AnswersSummaryAndItemsTogether()
    {
        var config = FinanceScenarios.ByName("reserva_detalhes").GetProperty("config");

        var reply = await new ReserveIntent(new WorldReserve(new FinanceWorld(config, []))).HandleAsync(Context, CancellationToken.None);

        reply.ShouldStartWith("🆘 *Detalhes da Reserva de Emergência*");
        reply.ShouldContain("📊 *Resumo:*");
        reply.ShouldContain("📋 *Contas incluídas:*");
        reply.ShouldNotContain("detalhes da reserva'");
    }

    [Theory]
    [Trait("AC", "012-307")]
    [InlineData("""{"period_type": null, "categoria": "Alimentação"}""")]
    [InlineData("""{"categoria": "Alimentação"}""")]
    [InlineData("""{"period_type": 5, "categoria": "Alimentação"}""")]
    public async Task Period_CategoryWithoutPeriod_IsTheCurrentMonth(string llm)
    {
        var reply = await PeriodAsync(llm);

        reply.ShouldBe("ℹ️ *Consulta de Categoria (Este Mês)*\n\nVocê gastou *R$ 12,50* com 'Alimentação'.");
    }

    [Fact]
    [Trait("AC", "012-307")]
    public async Task Period_CategoryWithPeriod_IsThePeriodText()
    {
        var reply = await PeriodAsync("""{"period_type": "ontem", "categoria": "Alimentação"}""");

        reply.ShouldStartWith("✅ Você não gastou nada com 'Alimentação' ontem (");
    }

    [Fact]
    [Trait("AC", "012-307")]
    public async Task Period_NoPeriodAndNoCategory_StillDefaultsToToday()
    {
        var reply = await PeriodAsync("""{"period_type": null}""");

        reply.ShouldBe("✅ Você não teve gastos hoje! 🎉");
    }

    private static Task<string> PeriodAsync(string llm)
    {
        using var document = JsonDocument.Parse("""{"returns": {"finance_service.get_category_spending": -12.5}}""");
        var world = new FinanceWorld(document.RootElement.Clone(), []);
        return new PeriodIntent(new FixedLlm(llm), new WorldQueryReader(world), new FinanceClock(new DateOnly(2026, 10, 7)))
            .HandleAsync(Context, CancellationToken.None);
    }

    private sealed class FixedLlm(string answer) : ILlmClient
    {
        public Task<string> GenerateTextAsync(LlmRequest request, CancellationToken cancellationToken) => Task.FromResult(answer);
    }
}
