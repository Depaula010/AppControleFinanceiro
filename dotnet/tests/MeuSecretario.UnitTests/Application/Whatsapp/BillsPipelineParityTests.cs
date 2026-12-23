using System.Text.Json;
using System.Text.Json.Nodes;
using MeuSecretario.Domain.Whatsapp;

namespace MeuSecretario.UnitTests.Application.Whatsapp;

/// <summary>
/// Paridade da 012d (contas fixas, vencimentos, contas atrasadas e resposta ao check-in) com o <c>WhatsAppHandler</c> real do Flask:
/// mesma mensagem, mesmo banco simulado e mesmo Redis dão a mesma resposta, a mesma sequência de consultas e o mesmo Redis no fim (AC-012-017).
/// </summary>
public class BillsPipelineParityTests
{
    /// <summary>
    /// Cenários do harness com o comportamento ANTIGO do Flask que o desvio 210 substituiu ("assim" e "ok não" confirmavam tudo).
    /// Ficam no harness como evidência; <see cref="Deviation210_WordMatchingAndDeferWins"/> prova o novo.
    /// </summary>
    internal static readonly IReadOnlySet<string> Deviation210 =
        new HashSet<string>(StringComparer.Ordinal) { "checkin_todas_assim_confirma_tudo", "checkin_ok_ganha_do_nao" };

    /// <summary>Desvio 269: nos cenários com parcelado, o nome na resposta ganha a parcela da vez; o resto do texto é o do Flask.</summary>
    private static readonly Dictionary<string, (string From, string To)[]> Deviation269 = new(StringComparer.Ordinal)
    {
        ["checkin_cartao_e_parcelado"] = [("• Tênis\n", "• Tênis (2/3)\n"), ("• Última parcela\n", "• Última parcela (3/3)\n")],
    };

    /// <summary>
    /// Desvio 288: contas fixas, todas as contas e contas atrasadas ganharam consultas e textos novos. Os cenários antigos ficam no harness
    /// como evidência; o novo é provado em <c>FixedBillsDomainTests</c> e nos testes de integração.
    /// </summary>
    private static readonly HashSet<string> RetiredByDeviation288 = new(StringComparer.Ordinal)
    {
        "fixas_pendentes_misto", "fixas_pendentes_vazio", "fixas_pendentes_todas_executadas", "fixas_pendentes_filtra_executadas",
        "fixas_pendentes_fevereiro", "fixas_pendentes_dezembro", "fixas_pendentes_so_receitas", "fixas_pendentes_erro_no_banco",
        "todas_catalogo", "todas_vazio", "todas_so_receitas", "todas_so_anuais", "todas_erro_no_banco",
        "atrasadas_vazio", "atrasadas_pendentes", "atrasadas_com_atrasadas", "atrasadas_cartao_debita_hoje", "atrasadas_so_cartao_vira_vazio",
        "atrasadas_fatura_hoje", "atrasadas_fatura_vencida", "atrasadas_erro_no_banco", "atrasadas_data_diferente",
    };

    /// <summary>Resolver a fatura do cartão é detalhe do motor de agendamentos (013); o rótulo do Flask não tem equivalente aqui.</summary>
    private static readonly string[] IgnoredCalls = ["finance_service.get_or_create_fatura"];

    [Fact]
    [Trait("AC", "012-017")]
    public async Task EveryBillsScenario_MatchesTheFlask()
    {
        var scenarios = BillsScenarios.All
            .Where(s => !Deviation210.Contains(s.GetProperty("name").GetString()!))
            .Where(s => !RetiredByDeviation288.Contains(s.GetProperty("name").GetString()!))
            .ToList();
        scenarios.Count.ShouldBeGreaterThan(40);

        var failures = new List<string>();
        foreach (var scenario in scenarios)
        {
            var name = scenario.GetProperty("name").GetString()!;
            try
            {
                await RunAsync(scenario, name, failures);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures.Add($"{name}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        failures.ShouldBeEmpty(string.Join("\n", failures));
    }

    [Theory]
    [Trait("AC", "012-404")]
    [InlineData("checkin_todas_assim_confirma_tudo", false)]
    [InlineData("checkin_ok_ganha_do_nao", true)]
    public async Task Deviation210_WordMatchingAndDeferWins(string scenarioName, bool deferred)
    {
        var scenario = BillsScenarios.All.Single(s => s.GetProperty("name").GetString() == scenarioName);
        scenario.GetProperty("deviation").GetString().ShouldBe("210");
        var config = scenario.GetProperty("config");
        var rig = new BillsRig(config);
        foreach (var entry in config.GetProperty("redis").EnumerateObject())
        {
            await rig.SeedAsync(entry.Name, JsonNode.Parse(entry.Value.GetRawText()));
        }

        var body = scenario.GetProperty("body");
        var reply = await rig.SendAsync(body.GetProperty("texto").GetString()!, body.GetProperty("numero_remetente").GetString()!);

        // Nenhuma conta é paga e a sessão some, seja por adiamento ou por texto sem relação com o check-in.
        reply.ShouldBe(deferred ? CheckinReplyTexts.Deferred : CheckinReplyParser.Unrecognized);
        rig.Calls.ShouldNotContain("FixedBillsService.settle_fixed_bill");
        (await rig.Cache.KeysByPatternAsync("nightly_checkin*")).ShouldBeEmpty();
    }

    private static async Task RunAsync(JsonElement scenario, string name, List<string> failures)
    {
        var config = scenario.GetProperty("config");
        var result = scenario.GetProperty("result");
        var rig = new BillsRig(config);

        if (config.TryGetProperty("redis", out var redis))
        {
            foreach (var entry in redis.EnumerateObject())
            {
                await rig.SeedAsync(entry.Name, JsonNode.Parse(entry.Value.GetRawText()));
            }
        }

        var body = scenario.GetProperty("body");
        var reply = await rig.SendAsync(body.GetProperty("texto").GetString()!, body.GetProperty("numero_remetente").GetString()!);

        result.GetProperty("status").GetInt32().ShouldBe(200, name);
        var expectedReply = Deviation288Menu.Expected(result.GetProperty("body").GetProperty("resposta").GetString());

        // Desvio 008: o Flask escreve str(e) depois dos dois-pontos; aqui a mensagem termina no ponto.
        if (scenario.GetProperty("deviation").GetString() == "008" && expectedReply!.StartsWith("❌ Erro ao salvar transações: ", StringComparison.Ordinal))
        {
            expectedReply = CheckinReplyTexts.SaveFailed;
        }

        // Desvio 269: a resposta do check-in nomeia o parcelado com a parcela paga ("Tênis (2/3)").
        if (Deviation269.TryGetValue(name, out var replacements))
        {
            foreach (var (from, to) in replacements)
            {
                expectedReply = expectedReply!.Replace(from, to, StringComparison.Ordinal);
            }
        }

        if (reply != expectedReply)
        {
            failures.Add($"{name}: resposta\n  esperada: {expectedReply}\n  obtida:   {reply}");
        }

        var expectedCalls = result.GetProperty("calls").EnumerateArray()
            .Select(c => c.GetString()!)
            .Where(c => !c.StartsWith("route_intent:", StringComparison.Ordinal) && !c.StartsWith("registry:", StringComparison.Ordinal))
            .Where(c => !IgnoredCalls.Contains(c))
            .ToList();
        if (!rig.Calls.SequenceEqual(expectedCalls))
        {
            failures.Add($"{name}: chamadas\n  esperadas: {string.Join(", ", expectedCalls)}\n  obtidas:   {string.Join(", ", rig.Calls)}");
        }

        var keys = (await rig.Cache.KeysByPatternAsync("*")).Order(StringComparer.Ordinal).ToList();
        var expectedKeys = result.GetProperty("redis").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToList();
        if (!keys.SequenceEqual(expectedKeys))
        {
            failures.Add($"{name}: chaves do Redis\n  esperadas: {string.Join(", ", expectedKeys)}\n  obtidas:   {string.Join(", ", keys)}");
        }
    }
}
